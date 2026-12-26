using System.Diagnostics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Messages;
using Kepler.Routing;
using Kepler.Telemetry;
using Kepler.Validation;

namespace Kepler.Serving;

/// <summary>
/// Keeps calls to the node's own services within the process. They have the same deadline, context and failures as remote ones.
/// Caller and service share the arguments and the result, though, as in Java: neither is copied.
/// </summary>
/// <param name="remote">For everything else: also for a call that wants a certain instance, or a tag which this node does not have.</param>
public sealed class LocalInvoker(RuledInvoker remote, ServiceExports exports, CallRulesOfServices rules, Admission admission, IServerObserver observer, TimeProvider time, NodeTelemetry telemetry) : RuledInvoker(rules)
{
    private readonly CallRulesOfServices _rules = rules;
    private readonly GuardedObserver _observer = new(observer);

    internal override Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        var operation = invocation.Operation;
        var settings = rules.Settings;
        if (invocation.Context.Instance is not null
            || rules.Branch?.Target is not null
            || exports.Find(operation.Service) is not { } export
            || !export.Has(operation)
            || export.RulesFor(settings) is var provided && !Router.IsFirstChoice(provided.Tag, rules.Policy.TagOf(invocation.Context)))
        {
            return remote.InvokeAsync(invocation, rules, cancellationToken);
        }

        // Tried again later, or elsewhere, as if it came from another node
        var place = export.Limit?.TryJoin();
        if (export.Limit is not null && place is null && settings.Get(KeplerKeys.Import, _rules.ProfileOf(operation.Service)))
        {
            return remote.InvokeAsync(invocation, rules, cancellationToken);
        }

        // Its caller does not wait for it, so the node must do so when it stops
        if (operation.IsOneWay && admission.Enter(admission.Own, 0) is not null)
        {
            place?.Dispose();
            admission.LeaveRefused();
            return remote.InvokeAsync(invocation, rules, cancellationToken);
        }

        // A remote one would not be sent then
        var refused = !operation.IsOneWay ? null
            : cancellationToken.IsCancellationRequested ? Task.FromCanceled<object?>(cancellationToken)
            : invocation.Context.Deadline?.Left == TimeSpan.Zero ? Task.FromException<object?>(CallDeadline.TooLate(invocation))
            : null;
        var hasBegun = false;
        var call = telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Internal, time, _ => StartAsync()) : StartAsync();
        if (!hasBegun)
        {
            place?.Dispose();
        }

        if (!operation.IsOneWay)
        {
            return call;
        }

        _ = LeaveAfterAsync(call);
        return refused ?? Task.FromResult<object?>(null);

        Task<object?> StartAsync()
        {
            var context = CallContext.Received(rules.Policy.HeadersOf(invocation.Context, time), provided.Access.Withholds);
            return !operation.IsOneWay ? CallDeadline.RunAsync(invocation, rules.Policy, time, (deadline, either) => RunAsync(context with { Deadline = provided.FollowsBudgets ? deadline : null }, either).WaitAsync(either), rules.Branch, cancellationToken)
                : refused ?? RunAsync(context, admission.Abandoned);
        }

        async Task LeaveAfterAsync(Task oneWay)
        {
            await oneWay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            admission.Leave(admission.Own, 0);
        }

        // A method of its own, because a lambda in the caller would cost every call something
        Task ValidateAsync(RequestValidation validation, CancellationToken either, CancellationToken cancelled) =>
            Task.Run(() => Validate(validation, either, cancelled), CancellationToken.None);

        void Validate(RequestValidation validation, CancellationToken either, CancellationToken cancelled)
        {
            string? violations;
            try
            {
                violations = validation.Check(operation, invocation.Arguments, cancelled);
                // It can have taken long
                either.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (either.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A caller learns no more than one from elsewhere
            catch (Exception failure)
#pragma warning restore CA1031
            {
                throw Failed(failure);
            }

            if (violations is not null)
            {
                throw new KeplerException(FailureCode.InvalidArgument, violations) { RemoteType = RemoteFailure.KeplerValidateException };
            }
        }

        static KeplerException Failed(Exception thrown) => new(FailureCode.Internal, RequestDispatcher.ServiceFailed) { RemoteType = RemoteFailure.KeplerRemoteException, Withheld = thrown };

        // Elsewhere, so that a service that blocks its thread does not keep its caller from the deadline
        async Task<object?> RunAsync(CallContext context, CancellationToken either)
        {
            // Before anything is awaited, so that the caller of this method can rely on it
            hasBegun = true;
            // Not left when the caller gives up, but when the service has finished
            using var held = place;
            // Still usable after the caller has given up, unlike the other one
            using var ended = new IsolatedCancellation(_observer, either);
            var cancelled = ended.Token;
            try
            {
                if (export.Limit is not null)
                {
                    // Without a place there is nowhere to go: this node looks for no others
                    await (place ?? throw new KeplerException(FailureCode.ResourceExhausted, RequestDispatcher.QueueIsFull)).TurnAsync(either).ConfigureAwait(false);
                    // The turn can come from a call that heard of the end before this one
                    if (!operation.IsOneWay)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }

                if (export.Validation is { } validation)
                {
                    await ValidateAsync(validation, either, cancelled).ConfigureAwait(false);
                    // The timer that ends the call needs a free thread, too, so it can be late
                    if (!operation.IsOneWay && context.Deadline?.Left == TimeSpan.Zero)
                    {
                        throw new KeplerException(FailureCode.DeadlineExceeded, RequestDispatcher.TimeIsUp);
                    }
                }
            }
            catch (Exception refusal) when (operation.IsOneWay || refusal is KeplerException { Withheld: not null })
            {
                // Its caller does not wait to hear of it, or is not told
                _observer.OperationFailed(operation, (refusal as KeplerException)?.Withheld ?? refusal);
                throw;
            }

            if (rules.Branch is { } branch)
            {
                // In this order: whoever gives up the call then either sees that this may have run, or keeps it from running
                branch.Sent();
                either.ThrowIfCancellationRequested();
            }

            var run = Task.Run(
                async () =>
                {
                    using (context.Replace())
                    {
                        return await export.RunAsync(operation, invocation.Arguments, cancelled).ConfigureAwait(false);
                    }
                },
                CancellationToken.None);
            await ((Task)run).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (run.IsCompletedSuccessfully)
            {
                return await run.ConfigureAwait(false);
            }

            // Null if it was cancelled
            var failure = run.Exception?.InnerException;
            var isDeclared = operation.Faults.Any(fault => fault.Type.IsInstanceOfType(failure));
            var thrown = failure ?? new OperationCanceledException();
            var didAsTold = failure is null && cancelled.IsCancellationRequested && !operation.IsOneWay;
            var isTooLate = RequestDispatcher.RanOutOfTime(failure, context.Deadline, cancelled);
            if (!isDeclared && !didAsTold && !isTooLate)
            {
                _observer.OperationFailed(operation, thrown);
            }

            // Nobody waits for the rest, except that a one-way call is measured
            if (!operation.IsOneWay)
            {
                cancelled.ThrowIfCancellationRequested();
            }

            if (isTooLate)
            {
                throw new KeplerException(FailureCode.DeadlineExceeded, RequestDispatcher.TimeIsUp);
            }

            return isDeclared
                ? await run.ConfigureAwait(false)
                : throw Failed(thrown);
        }
    }
}
