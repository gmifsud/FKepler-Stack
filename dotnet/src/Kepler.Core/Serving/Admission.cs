using Kepler.Calls;
using Kepler.Telemetry;

namespace Kepler.Serving;

/// <summary>What a node takes on at most (NET-001).</summary>
public sealed record ServerLimits
{
    public int Connections { get; init; } = 10_000;

    /// <summary>Requests that have arrived and are not answered yet, over all connections.</summary>
    public int Requests { get; init; } = 10_000;

    /// <summary>The bytes of those requests.</summary>
    public long RequestBytes { get; init; } = 256 * 1024 * 1024;

    /// <summary>
    /// The bytes of results that wait for their peers to take them. One connection gets an eighth of it, or a single result
    /// that is larger. Small results do not count: there are never more of them than requests.
    /// </summary>
    public long ReplyBytes { get; init; } = 256 * 1024 * 1024;

    /// <summary>How long a peer may leave a reply unread before it loses its connection.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>Counts the work of a node, wherever it comes from: that is what a node must finish before it stops.</summary>
#pragma warning disable CA1001 // The token source has no timer, and calls that outlive the node may still look at its token
public sealed class Admission(ServerLimits limits, IServerObserver observer, NodeTelemetry telemetry)
#pragma warning restore CA1001
{
    /// <summary>For calls that have been cancelled to answer.</summary>
    private static readonly TimeSpan LastReplies = TimeSpan.FromSeconds(2);

    private readonly GuardedObserver _observer = new(observer);
    private readonly CancellationTokenSource _abandoning = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _requestBytes;
    private long _replyBytes;
    private int _requests;
    private volatile bool _closed;

    public ServerLimits Limits => limits;

    /// <summary>Requests that are not finished yet.</summary>
    public int Requests => Volatile.Read(ref _requests);

    public long RequestBytes => Volatile.Read(ref _requestBytes);

    /// <summary>The bytes of results that wait to be sent.</summary>
    public long ReplyBytes => Volatile.Read(ref _replyBytes);

    /// <summary>Cancelled when the node does not wait for its calls any longer.</summary>
    internal CancellationToken Abandoned => _abandoning.Token;

    /// <summary>Counts a request. Every one must <see cref="Leave"/>, also if it was refused.</summary>
    /// <returns>Why it is refused. Null if it may go on.</returns>
    internal (FailureCode Code, string Reason)? Enter(int bytes)
    {
        var requests = Interlocked.Increment(ref _requests);
        var all = Interlocked.Add(ref _requestBytes, bytes);
        // Checked after counting, so that a drain either sees this request or refuses it
        return _closed ? (FailureCode.Unavailable, "The provider is stopping")
            : requests > limits.Requests || all > limits.RequestBytes ? (FailureCode.ResourceExhausted, "The provider has too many requests")
            : null;
    }

    internal void Leave(int bytes)
    {
        Interlocked.Add(ref _requestBytes, -bytes);
        if (Interlocked.Decrement(ref _requests) == 0 && _closed)
        {
            _drained.TrySetResult();
        }
    }

    /// <returns>False if there is no room for a result. Otherwise it must be released.</returns>
    internal bool TryHoldReply(int bytes) => TryAdd(ref _replyBytes, bytes, limits.ReplyBytes);

    internal void ReleaseReply(int bytes) => Interlocked.Add(ref _replyBytes, -bytes);

    /// <summary>Never exceeds the limit, not even for a moment: that would refuse somebody else.</summary>
    internal static bool TryAdd(ref long total, int bytes, long limit)
    {
        for (var seen = Volatile.Read(ref total); seen + bytes <= limit;)
        {
            var before = Interlocked.CompareExchange(ref total, seen + bytes, seen);
            if (before == seen)
            {
                return true;
            }

            seen = before;
        }

        return false;
    }

    /// <summary>
    /// Refuses new requests, and waits for those that run. After <paramref name="patience"/> they are cancelled.
    /// </summary>
    /// <param name="cancellationToken">Ends the patience early.</param>
    public async Task DrainAsync(TimeSpan patience, CancellationToken cancellationToken = default)
    {
        _closed = true;
        // Without it, the count could be read before the flag can be seen, and a request slip in between
        Interlocked.MemoryBarrier();
        if (Requests == 0)
        {
            return;
        }

        try
        {
            await _drained.Task.WaitAsync(patience, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception impatience) when (impatience is TimeoutException or OperationCanceledException)
        {
            var left = Requests;
            telemetry.Abandoned(left);
            _observer.CallsAbandoned(left);
            await AbandonAsync().ConfigureAwait(false);
            await Task.WhenAny(_drained.Task, Task.Delay(LastReplies, CancellationToken.None)).ConfigureAwait(false);
        }
    }

    /// <summary>Takes nothing on any more, and cancels what runs.</summary>
    internal Task AbandonAsync()
    {
        _closed = true;
        // Only isolated tokens hang on it, so this does not wait for services
        return _abandoning.CancelAsync();
    }
}
