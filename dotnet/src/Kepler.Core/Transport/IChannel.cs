namespace Kepler.Transport;

/// <summary>One message in either direction.</summary>
/// <param name="Serial">Identifies the format of the payload.</param>
public readonly record struct Frame(byte Serial, ReadOnlyMemory<byte> Payload);

/// <summary>Port: a connection that carries whole frames in both directions.</summary>
public interface IChannel : IAsyncDisposable
{
    /// <summary>The other side, for logs and address rules.</summary>
    string Peer { get; }

    /// <summary>The largest payload that either direction carries, in bytes.</summary>
    int MaxPayload { get; }

    /// <summary>
    /// Hands a frame over to be written. Waits while too much is waiting to be written, but not once the channel is disposed.
    /// Can be called concurrently.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait. A frame that has been taken over is still written, because a partial one would ruin the connection.</param>
    /// <exception cref="ConnectionClosedException">The frame was not taken over, so the peer has seen nothing of it.</exception>
    ValueTask SendAsync(Frame frame, CancellationToken cancellationToken = default);

    /// <summary>The next frame, or null once the connection has ended. Not to be called concurrently.</summary>
    /// <exception cref="ConnectionClosedException">The connection broke, or the peer broke its rules.</exception>
    ValueTask<Frame?> ReceiveAsync(CancellationToken cancellationToken = default);
}

/// <summary>Port: opens channels.</summary>
public interface IChannelFactory
{
    /// <exception cref="ConnectionClosedException">There is no connection.</exception>
    Task<IChannel> ConnectAsync(string host, int port, CancellationToken cancellationToken = default);
}

/// <summary>A channel cannot do what was asked, because it is closed, broken or was never open.</summary>
public sealed class ConnectionClosedException(string message, Exception? inner = null) : Exception(message, inner);
