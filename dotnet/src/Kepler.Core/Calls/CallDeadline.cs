namespace Kepler.Calls;

/// <summary>Limits the time that a call takes.</summary>
internal static class CallDeadline
{
    /// <summary>Tells the deadline and the caller's own cancellation apart.</summary>
    public static async Task<object?> RunAsync(Invocation invocation, CallPolicy policy, TimeProvider time, Func<CancellationToken, Task<object?>> call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timeout = invocation.Context.Timeout ?? policy.Timeout;
        using var deadline = new CancellationTokenSource(timeout > TimeSpan.Zero ? timeout : Timeout.InfiniteTimeSpan, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await call(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new KeplerException(FailureCode.DeadlineExceeded, $"{invocation.Operation} did not finish within {timeout}");
        }
    }
}
