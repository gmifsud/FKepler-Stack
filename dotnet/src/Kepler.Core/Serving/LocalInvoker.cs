using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Messages;
using Kepler.Routing;
using Kepler.Telemetry;

namespace Kepler.Serving;

/// <summary>
/// Keeps calls to the node's own services within the process. They have the same deadline, context and failures as remote ones.
/// Caller and service share the arguments and the result, though, as in Java: neither is copied.
/// </summary>
/// <param name="remote">For everything else: also for a call that wants a certain instance, or a tag which this node does not have.</param>
public sealed class LocalInvoker(ICallInvoker remote, ServiceExports exports, Settings settings, Func<ServiceKey, string?> profileOf, Admission admission, IServerObserver observer, TimeProvider time, NodeTelemetry telemetry) : ICallInvoker
{
    private readonly ConcurrentDictionary<ServiceKey, CallPolicy> _policies = new();
    private readonly GuardedObserver _observer = new(observer);

    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var operation = invocation.Operation;
        var policy = _policies.GetOrAdd(operation.Service, service => CallPolicy.From(settings, profileOf(service)));
        if (invocation.Context.Instance is not null
            || exports.Find(operation.Service) is not { } export
            || !export.Has(operation)
            || !Router.IsFirstChoice(settings.Get(KeplerKeys.HostTag, export.Profile), policy.TagOf(invocation.Context)))
        {
            return remote.InvokeAsync(invocation, cancellationToken);
        }

        // Its caller does not wait for it, so the node must do so when it stops
        if (operation.IsOneWay && admission.Enter(0) is not null)
        {
            admission.Leave(0);
            return remote.InvokeAsync(invocation, cancellationToken);
        }

        // A remote one would not be sent then
        var refused = !operation.IsOneWay ? null
            : cancellationToken.IsCancellationRequested ? Task.FromCanceled<object?>(cancellationToken)
            : invocation.Context.Deadline?.Left == TimeSpan.Zero ? Task.FromException<object?>(CallDeadline.TooLate(invocation))
            : null;
        var call = telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Internal, time, _ => StartAsync()) : StartAsync();
        if (!operation.IsOneWay)
        {
            return call;
        }

        _ = LeaveAfterAsync(call);
        return refused ?? Task.FromResult<object?>(null);

        Task<object?> StartAsync()
        {
            var context = CallContext.Received(policy.HeadersOf(invocation.Context, time), export.Access.Withholds);
            return !operation.IsOneWay ? CallDeadline.RunAsync(invocation, policy, time, (deadline, either) => RunAsync(context with { Deadline = export.FollowsBudgets ? deadline : null }, either).WaitAsync(either), cancellationToken)
                : refused ?? RunAsync(context, admission.Abandoned);
        }

        async Task LeaveAfterAsync(Task oneWay)
        {
            await oneWay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            admission.Leave(0);
        }

        // Elsewhere, so that a service that blocks its thread does not keep its caller from the deadline
        async Task<object?> RunAsync(CallContext context, CancellationToken either)
        {
            using var ended = new IsolatedCancellation(_observer, either);
            var cancelled = ended.Token;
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
                : throw new KeplerException(FailureCode.Internal, RequestDispatcher.ServiceFailed) { RemoteType = RemoteFailure.KeplerRemoteException, Withheld = thrown };
        }
    }
}
