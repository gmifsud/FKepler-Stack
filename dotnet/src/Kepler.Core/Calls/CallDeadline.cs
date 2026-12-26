namespace Kepler.Calls;

/// <summary>Limits the time that a call takes.</summary>
internal static class CallDeadline
{
    /// <summary>
    /// Tells the deadline and the caller's own cancellation apart. A call that a service makes also ends with the request that the
    /// service works on.
    /// </summary>
    /// <param name="branch">What the call is a part of, whose time is its own. Null for a call by itself.</param>
    public static Task<object?> RunAsync(Invocation invocation, CallPolicy policy, TimeProvider time, Func<Deadline?, CancellationToken, Task<object?>> call, Branch? branch, CancellationToken cancellationToken) =>
        RunAsync(invocation, policy, time, call, branch is null ? Of(invocation, policy, time) : branch.Ends, cancellationToken);

    /// <summary>When a call that begins now must have ended. Null for never.</summary>
    public static Deadline? Of(Invocation invocation, CallPolicy policy, TimeProvider time) =>
        Deadline.Earlier(TimeoutOf(invocation, policy) is { Ticks: > 0 } timeout ? new Deadline(timeout, time) : null, invocation.Context.Deadline);

    /// <summary>For a call whose caller has no time left itself.</summary>
    public static KeplerException TooLate(Invocation invocation) =>
        new(FailureCode.DeadlineExceeded, $"{invocation.Operation} did not finish before the deadline of the request that it was called for");

    // Whatever an async method gets or captures, it keeps for every call. So this one gets no more than it needs, and captures nothing
    private static async Task<object?> RunAsync(Invocation invocation, CallPolicy policy, TimeProvider time, Func<Deadline?, CancellationToken, Task<object?>> call, Deadline? deadline, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var left = deadline?.Left ?? Timeout.InfiniteTimeSpan;
        if (left == TimeSpan.Zero)
        {
            throw Exceeded(invocation, policy, deadline);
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
            throw Exceeded(invocation, policy, deadline);
        }

        static KeplerException Exceeded(Invocation invocation, CallPolicy policy, Deadline? deadline) => deadline == invocation.Context.Deadline
            ? TooLate(invocation)
            : new KeplerException(FailureCode.DeadlineExceeded, $"{invocation.Operation} did not finish within {TimeoutOf(invocation, policy)}");
    }

    private static TimeSpan TimeoutOf(Invocation invocation, CallPolicy policy) => invocation.Context.Timeout ?? policy.Timeout;
}
