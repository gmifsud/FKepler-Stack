using System.Runtime.ExceptionServices;

namespace Kepler.Calls;

/// <summary>
/// Sends one call to several instances, and takes the first answer. A failure is no answer: it counts only if all have failed.
/// </summary>
public sealed class CompetingInvoker(CallInvoker next, CallRulesOfServices rules, TimeProvider time) : RuledInvoker(rules)
{
    internal override Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        // The caller has said who may get the call
        if (invocation.Operation.CompeteSpan is not { } span || !rules.Branching.Competes || invocation.Context.Instance is not null)
        {
            return next.InvokeAsync(invocation, rules, cancellationToken);
        }

        var count = Math.Min(rules.Branching.Span ?? span, next.CountFor(invocation, rules));
        // If there is nobody, one waits for the first instance, as any call does
        return count < 2 ? next.InvokeAsync(invocation, rules, cancellationToken) : CompeteAsync(invocation, rules, count, cancellationToken);
    }

    private async Task<object?> CompeteAsync(Invocation invocation, CallRules rules, int count, CancellationToken cancellationToken)
    {
        var ends = CallDeadline.Of(invocation, rules.Policy, time);
        var claims = new Claims(count);
        var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var calls = new List<Task<object?>>(count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                calls.Add(RunAsync(invocation, rules, new Branch(ends) { Claims = claims }, over.Token));
            }

            Exception? failure = null;
            await foreach (var ended in Task.WhenEach(calls).ConfigureAwait(false))
            {
                if (ended.IsCompletedSuccessfully)
                {
                    return await ended.ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                var each = ended.Exception?.InnerException ?? new OperationCanceledException();
                if (invocation.Operation.Faults.Any(fault => fault.Type.IsInstanceOfType(each)))
                {
                    ExceptionDispatchInfo.Throw(each);
                }

                if (failure is null || Weight(each) > Weight(failure))
                {
                    failure = each;
                }
            }

            ExceptionDispatchInfo.Throw(failure!);
            return null;
        }
        finally
        {
            // The caller does not wait for the others
            _ = EndAsync(over, calls);
        }
    }

    private async Task<object?> RunAsync(Invocation invocation, CallRules rules, Branch branch, CancellationToken cancellationToken)
    {
        try
        {
            return await next.InvokeAsync(invocation, rules with { Branch = branch }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            branch.Claims!.End(branch);
        }
    }

    /// <summary>
    /// Which failure stands for all. One that says that nothing has run speaks only for its own instance. Of those, <see cref="FailureCode.Unavailable"/>
    /// lets a fallback answer, whatever the order was, as with a broadcast.
    /// </summary>
    private static int Weight(Exception failure) => failure is not KeplerException { Code: var code } || !code.ProvesNothingRan() ? 2 : code == FailureCode.Unavailable ? 1 : 0;

    private static async Task EndAsync(CancellationTokenSource over, List<Task<object?>> calls)
    {
        await over.CancelAsync().ConfigureAwait(false);
        await ((Task)Task.WhenAll(calls)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        over.Dispose();
    }
}
