using System.Net.Sockets;
using Kepler.Transport;

namespace Kepler.Sockets;

/// <summary>Opens TCP connections.</summary>
public sealed class SocketChannelFactory(SocketOptions options) : IChannelFactory
{
    public async Task<IChannel> ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        Socket? socket = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.ConnectTimeout);
        try
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            return new SocketChannel(socket, options);
        }
        catch (Exception failure)
        {
            socket?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw failure is OperationCanceledException
                ? new ConnectionClosedException($"{host}:{port} did not answer within {options.ConnectTimeout}", failure)
                : new ConnectionClosedException($"No connection to {host}:{port}: {failure.Message}", failure);
        }
    }
}
