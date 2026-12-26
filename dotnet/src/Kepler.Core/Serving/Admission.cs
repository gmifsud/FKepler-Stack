using Kepler.Calls;
using Kepler.Telemetry;

namespace Kepler.Serving;

/// <summary>
/// What a node takes on at most (NET-001). One caller gets less than all of it, except of the connections: see <see cref="Callers"/>.
/// </summary>
public sealed record ServerLimits
{
    public int Connections { get; init; } = 10_000;

    /// <summary>Requests that have arrived and are not answered yet, over all connections.</summary>
    public int Requests { get; init; } = 10_000;

    /// <summary>The bytes of those requests.</summary>
    public long RequestBytes { get; init; } = 256 * 1024 * 1024;

    /// <summary>
    /// The bytes of results that wait for their peers to take them. Small results do not count: there are never more of them
    /// than requests.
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

    internal const string Stopping = "The provider is stopping";
    private const int SmallReply = 4 * 1024;

    private readonly GuardedObserver _observer = new(observer);
    private readonly CancellationTokenSource _abandoning = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Callers _callers = new(limits);
    private int _requests;
    private volatile bool _closed;

    public ServerLimits Limits => limits;

    /// <summary>Requests that are not finished yet.</summary>
    public int Requests => Volatile.Read(ref _requests);

    public long RequestBytes => _callers.RequestBytes;

    /// <summary>The bytes of results that wait to be sent.</summary>
    public long ReplyBytes => _callers.ReplyBytes;

    /// <summary>The addresses that are connected or have unfinished requests.</summary>
    internal int CallersCount => _callers.Count;

    /// <summary>This node, for calls that stay in it.</summary>
    internal Callers.Caller Own { get; } = new("");

    /// <summary>Cancelled when the node does not wait for its calls any longer.</summary>
    internal CancellationToken Abandoned => _abandoning.Token;

    /// <summary>A connection has begun. It must <see cref="Disconnect"/> when it has ended.</summary>
    /// <param name="peer">As <c>address:port</c>.</param>
    internal Callers.Caller Connect(string peer) => _callers.Join(peer);

    internal void Disconnect(Callers.Caller caller) => _callers.Leave(caller);

    /// <summary>Counts a request.</summary>
    /// <returns>
    /// Null if it may go on. It must <see cref="Leave"/> then. Otherwise why it is refused, and it must <see cref="LeaveRefused"/>.
    /// </returns>
    internal (FailureCode Code, string Reason)? Enter(Callers.Caller caller, int bytes)
    {
        Interlocked.Increment(ref _requests);
        // Checked after counting, so that a drain either sees this request or refuses it
        return _closed ? (FailureCode.Unavailable, Stopping)
            : _callers.TryTakeRequest(caller, bytes) ? null
            : (FailureCode.ResourceExhausted, "The provider has too many requests, or too many from this address");
    }

    internal void Leave(Callers.Caller caller, int bytes)
    {
        _callers.GiveBackRequest(caller, bytes);
        LeaveRefused();
    }

    internal void LeaveRefused()
    {
        if (Interlocked.Decrement(ref _requests) == 0 && _closed)
        {
            _drained.TrySetResult();
        }
    }

    /// <summary>Room for the reply to a request that has not left yet.</summary>
    /// <param name="held">What to <see cref="ReleaseReply"/> before the request leaves.</param>
    /// <returns>False if there is none.</returns>
    internal bool TryHoldReply(Callers.Caller caller, int bytes, out int held)
    {
        held = bytes > SmallReply && _callers.TryTakeReply(caller, bytes) ? bytes : 0;
        return held > 0 || bytes <= SmallReply;
    }

    internal void ReleaseReply(Callers.Caller caller, int held) => _callers.GiveBackReply(caller, held);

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
