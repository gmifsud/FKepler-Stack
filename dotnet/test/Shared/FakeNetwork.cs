using System.Buffers;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Kepler.Messages;
using Kepler.Transport;

namespace Kepler.Testing;

/// <summary>Connections within the process, to providers that a test controls.</summary>
public sealed class FakeNetwork : IChannelFactory
{
    private readonly ConcurrentDictionary<(string Host, int Port), FakeProvider> _providers = new();

    public ConcurrentQueue<(string Host, DateTime At)> Attempts { get; } = new();

    public int MaxPayload { get; set; } = 1024 * 1024;

    public FakeProvider Listen(string host, FakeProvider provider, int port = 9876) => _providers[(host, port)] = provider;

    /// <summary>Connecting to these throws the exception, whatever it is.</summary>
    public ConcurrentDictionary<string, Exception> Broken { get; } = new();

    /// <summary>How long it takes until a connection is refused.</summary>
    public TimeSpan RefusalTime { get; set; }

    /// <summary>Connecting to these takes for ever.</summary>
    public ConcurrentDictionary<string, bool> Silent { get; } = new();

    public void Refuse(string host, int port = 9876) => _providers.TryRemove((host, port), out _);

    public async Task<IChannel> ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        Attempts.Enqueue((host, DateTime.UtcNow));
        if (Broken.TryGetValue(host, out var failure))
        {
            throw failure;
        }

        if (Silent.ContainsKey(host))
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (_providers.TryGetValue((host, port), out var provider))
        {
            return provider.Accept(host, MaxPayload);
        }

        await Task.Delay(RefusalTime, cancellationToken);
        throw new ConnectionClosedException($"{host}:{port} refused the connection");
    }
}

/// <summary>Answers requests with what the test decides.</summary>
/// <param name="codecs">The format for a serial.</param>
/// <param name="answer">Gets each request and its payload. Returns the reply, or null for none.</param>
public sealed class FakeProvider(Func<byte, IPayloadCodec> codecs, Func<IPayloadCodec, ScannedRequest, ReadOnlyMemory<byte>, Task<FakeReply?>> answer)
{
    private readonly ConcurrentDictionary<FakeChannel, bool> _channels = new();
    private int _brokenSends;
    private volatile bool _blocked;

    public ConcurrentQueue<ScannedRequest> Requests { get; } = new();

    public int Connections => _channels.Count;

    /// <summary>Makes senders wait until the connection ends, as when the peer does not read.</summary>
    public void Block() => _blocked = true;

    /// <summary>Whether each connection ends as soon as it is accepted.</summary>
    public bool HangsUp { get; set; }

    /// <summary>Makes the next sends fail before anything is taken over.</summary>
    public void BreakSends(int count) => _brokenSends = count;

    public void Break()
    {
        foreach (var channel in _channels.Keys)
        {
            channel.End();
        }
    }

    internal IChannel Accept(string host, int maxPayload)
    {
        var channel = new FakeChannel(this, host, maxPayload);
        _channels.TryAdd(channel, true);
        if (HangsUp)
        {
            channel.End();
        }

        return channel;
    }

    /// <summary>Sends a frame that nobody asked for.</summary>
    public void Push(Frame frame)
    {
        foreach (var channel in _channels.Keys)
        {
            channel.Deliver(frame);
        }
    }

    private async Task HandleAsync(FakeChannel channel, Frame frame)
    {
        var codec = codecs(frame.Serial);
        var request = codec.ScanRequest(frame.Payload);
        Requests.Enqueue(request);
        if (await answer(codec, request, frame.Payload) is { } reply)
        {
            var output = new ArrayBufferWriter<byte>();
            reply.Write(codec, output, request.Head.Correlation);
            channel.Deliver(new Frame(codec.SerialId, output.WrittenMemory));
        }
    }

    private sealed class FakeChannel(FakeProvider provider, string host, int maxPayload) : IChannel
    {
        private readonly Channel<Frame> _inbound = Channel.CreateUnbounded<Frame>();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _ended;

        public string Peer => host;

        public int MaxPayload => maxPayload;

        public async ValueTask SendAsync(Frame frame, CancellationToken cancellationToken = default)
        {
            if (provider._blocked)
            {
                await _closed.Task.WaitAsync(cancellationToken);
            }

            if (_ended || Interlocked.Decrement(ref provider._brokenSends) >= 0)
            {
                throw new ConnectionClosedException("closed");
            }

            _ = Task.Run(() => provider.HandleAsync(this, frame), CancellationToken.None);
        }

        public async ValueTask<Frame?> ReceiveAsync(CancellationToken cancellationToken = default) =>
            await _inbound.Reader.WaitToReadAsync(cancellationToken) ? await _inbound.Reader.ReadAsync(cancellationToken) : null;

        public ValueTask DisposeAsync()
        {
            End();
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public void Deliver(Frame frame) => _inbound.Writer.TryWrite(frame);

        public void End()
        {
            _ended = true;
            provider._channels.TryRemove(this, out _);
            _inbound.Writer.TryComplete();
        }
    }
}

public sealed record FakeReply(Action<IPayloadCodec, IBufferWriter<byte>, ReadOnlyMemory<byte>> Write)
{
    public static FakeReply Result(Contracts.TypeShape? shape, object? value) => new((codec, output, correlation) => codec.WriteResult(output, correlation, shape, value));

    public static FakeReply Failure(RemoteFailure failure) => new((codec, output, correlation) => codec.WriteFailure(output, correlation, failure));
}
