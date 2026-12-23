namespace Kepler.Calls;

/// <summary>Limits the time that a call takes.</summary>
internal static class CallDeadline
{
    /// <summary>
    /// Tells the deadline and the caller's own cancellation apart. A call that a service makes also ends with the request that the
    /// service works on.
    /// </summary>
    public static async Task<object?> RunAsync(Invocation invocation, CallPolicy policy, TimeProvider time, Func<Deadline?, CancellationToken, Task<object?>> call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timeout = invocation.Context.Timeout ?? policy.Timeout;
        var deadline = Deadline.Earlier(timeout > TimeSpan.Zero ? new Deadline(timeout, time) : null, invocation.Context.Deadline);
        var left = deadline?.Left ?? Timeout.InfiniteTimeSpan;
        if (left == TimeSpan.Zero)
        {
            throw TooLate(invocation);
        }

        using var ending = new CancellationTokenSource(left, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ending.Token);
        try
        {
            return await call(deadline, either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw deadline == invocation.Context.Deadline ? TooLate(invocation) : new KeplerException(FailureCode.DeadlineExceeded, $"{invocation.Operation} did not finish within {timeout}");
        }
    }

    /// <summary>For a call whose caller has no time left itself.</summary>
    public static KeplerException TooLate(Invocation invocation) =>
        new(FailureCode.DeadlineExceeded, $"{invocation.Operation} did not finish before the deadline of the request that it was called for");
}
