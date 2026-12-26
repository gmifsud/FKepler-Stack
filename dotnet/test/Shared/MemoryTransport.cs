using System.Collections.Concurrent;
using System.Threading.Channels;
using Kepler.Transport;

namespace Kepler.Testing;

/// <summary>Connects clients and servers within the process. An address is a host name, or a port alone.</summary>
public sealed class MemoryTransport : IChannelFactory, IChannelListenerFactory
{
    private readonly ConcurrentDictionary<string, Listener> _listeners = new();
    private int _ports = 9876;

    public int MaxPayload { get; set; } = 1024 * 1024;

    /// <summary>What a server sees of the next clients.</summary>
    public string Client { get; set; } = "client:1";

    /// <summary>How many frames a side can hand over before the other must read.</summary>
    public int Room { get; set; } = 1024;

    public IChannelListener Listen(string host) => _listeners[host] = new Listener(9876);

    /// <summary>Takes the next port, for every host name.</summary>
    public IChannelListener Listen()
    {
        var port = Interlocked.Increment(ref _ports);
        return _listeners[$"{port}"] = new Listener(port);
    }

    public Task<IChannel> ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var (toServer, toClient) = (Channel.CreateBounded<Frame>(Room), Channel.CreateBounded<Frame>(Room));
        return (_listeners.TryGetValue(host, out var listener) || _listeners.TryGetValue($"{port}", out listener)) && listener.Offer(new End(Client, toServer.Reader, toClient.Writer, MaxPayload))
            ? Task.FromResult<IChannel>(new End($"{host}:{port}", toClient.Reader, toServer.Writer, MaxPayload))
            : Task.FromException<IChannel>(new ConnectionClosedException($"{host}:{port} refused the connection"));
    }

    private sealed class Listener(int port) : IChannelListener
    {
        private readonly Channel<IChannel> _waiting = Channel.CreateUnbounded<IChannel>();

        public int Port => port;

        public bool Offer(IChannel channel) => _waiting.Writer.TryWrite(channel);

        public async ValueTask<IChannel?> AcceptAsync(CancellationToken cancellationToken = default) =>
            await _waiting.Reader.WaitToReadAsync(cancellationToken) ? await _waiting.Reader.ReadAsync(cancellationToken) : null;

        public ValueTask DisposeAsync()
        {
            _waiting.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class End(string peer, ChannelReader<Frame> inbound, ChannelWriter<Frame> outbound, int maxPayload) : IChannel
    {
        private readonly CancellationTokenSource _closed = new();

        public string Peer => peer;

        public int MaxPayload => maxPayload;

        public async ValueTask SendAsync(Frame frame, CancellationToken cancellationToken = default)
        {
            try
            {
                using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
                await outbound.WriteAsync(frame, either.Token);
            }
            catch (Exception failure) when (failure is ChannelClosedException || _closed.IsCancellationRequested)
            {
                throw new ConnectionClosedException("closed", failure);
            }
        }

        public async ValueTask<Frame?> ReceiveAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
                return await inbound.WaitToReadAsync(either.Token) ? await inbound.ReadAsync(either.Token) : null;
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
                throw new ConnectionClosedException("closed");
            }
        }

        /// <summary>The other side gets what was sent, and then the end.</summary>
        public async ValueTask DisposeAsync()
        {
            outbound.TryComplete();
            await _closed.CancelAsync();
        }
    }
}
