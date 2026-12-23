namespace Kepler.Sockets;

/// <summary>What the incomplete frames of all connections together may take up (NET-001).</summary>
/// <param name="limit">In bytes.</param>
/// <param name="frameTimeout">How long one frame may take to arrive. Otherwise peers that never finish one could keep it all.</param>
internal sealed class ReceiveBudget(long limit, TimeSpan frameTimeout)
{
    private long _used;

    public long Limit => limit;

    public TimeSpan FrameTimeout => frameTimeout;

    public long Used => Volatile.Read(ref _used);

    /// <returns>Whether the limit still holds.</returns>
    public bool Change(long bytes) => Interlocked.Add(ref _used, bytes) <= limit;
}
