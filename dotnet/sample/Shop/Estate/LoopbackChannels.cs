using Kepler.Sockets;
using Kepler.Transport;

namespace Kepler.Shop.Estate;

/// <summary>
/// Connects to this machine, whatever address an instance has published. All of them listen on 127.0.0.1 only, but the loopback interface of
/// WSL2 has a second address, and an instance publishes that one.
/// </summary>
internal sealed class LoopbackChannels : IChannelFactory
{
    private readonly SocketChannelFactory _channels = new(new SocketOptions());

    public Task<IChannel> ConnectAsync(string host, int port, CancellationToken cancellationToken = default) => _channels.ConnectAsync("127.0.0.1", port, cancellationToken);
}
