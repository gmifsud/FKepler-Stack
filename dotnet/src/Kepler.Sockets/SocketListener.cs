using System.Net;
using System.Net.Sockets;
using Kepler.Transport;

namespace Kepler.Sockets;

/// <summary>Where a node serves.</summary>
public sealed record SocketListenerOptions
{
    /// <summary>The local address to listen on. Every one by default.</summary>
    public IPAddress Address { get; init; } = IPAddress.Any;

    /// <summary>Zero for any that is free.</summary>
    public int Port { get; init; } = 9876;

    /// <summary>How many ports to try, starting with <see cref="Port"/>.</summary>
    public int Attempts { get; init; } = 1;

    public SocketOptions Connections { get; init; } = new();

    /// <summary>The bytes that the incomplete frames of all connections together may take up.</summary>
    public long MaxBuffered { get; init; } = 256 * 1024 * 1024;

    /// <summary>How long a frame may take to arrive, once it has begun.</summary>
    public TimeSpan FrameTimeout { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>Takes a TCP port. Taking it is the only test of whether it is free, so that no other process can get in between.</summary>
public sealed class SocketListenerFactory(SocketListenerOptions options) : IChannelListenerFactory
{
    public IChannelListener Listen()
    {
        for (var port = options.Port; ; port++)
        {
            var socket = new Socket(options.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(options.Address, port));
                socket.Listen();
                return new SocketListener(socket, options.Connections, new ReceiveBudget(options.MaxBuffered, options.FrameTimeout));
            }
            catch (SocketException failure)
            {
                socket.Dispose();
                var isLast = port >= options.Port + options.Attempts - 1 || port == IPEndPoint.MaxPort;
                if (failure.SocketErrorCode != SocketError.AddressAlreadyInUse || isLast)
                {
                    throw new IOException($"Cannot listen on {options.Address}, port {options.Port}{(port > options.Port ? $" to {port}" : "")}: {failure.Message}", failure);
                }
            }
        }
    }
}

internal sealed class SocketListener(Socket socket, SocketOptions connections, ReceiveBudget budget) : IChannelListener
{
    private volatile bool _disposed;

    internal ReceiveBudget Budget => budget;

    public int Port { get; } = ((IPEndPoint)socket.LocalEndPoint!).Port;

    public async ValueTask<IChannel?> AcceptAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Socket? accepted = null;
            try
            {
                accepted = await socket.AcceptAsync(cancellationToken).ConfigureAwait(false);
                return new SocketChannel(accepted, connections, budget);
            }
            catch (Exception failure) when (failure is SocketException or ObjectDisposedException)
            {
                accepted?.Dispose();
                if (_disposed)
                {
                    return null;
                }

                // The peer can be gone before its connection is accepted. That says nothing about the next one
                if (accepted is null && failure is not SocketException { SocketErrorCode: SocketError.ConnectionAborted or SocketError.ConnectionReset })
                {
                    throw new IOException($"Cannot accept connections on port {Port}: {failure.Message}", failure);
                }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
