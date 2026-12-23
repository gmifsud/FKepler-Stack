namespace Kepler.Sockets;

/// <summary>Limits for connections.</summary>
public sealed record SocketOptions
{
    /// <summary>The largest length that a frame may state, in both directions.</summary>
    public int MaxFrame { get; init; } = 16 * 1024 * 1024;

    /// <summary>Senders wait while more bytes than this are waiting to be written.</summary>
    public int MaxUnsent { get; init; } = 1024 * 1024;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long closing waits for frames that are still to be written.</summary>
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(5);
}
