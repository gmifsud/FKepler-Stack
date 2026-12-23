using System.Net;
using System.Net.Sockets;
using Kepler.Sockets;
using Kepler.Transport;

namespace Kepler.Contract.Tests;

public sealed class MemoryTransportTests : ChannelContract
{
    private readonly MemoryTransport _transport = new() { MaxPayload = MaxPayload };

    protected override IChannelFactory Factory => _transport;

    protected override string Host => "h1";

    protected override IChannelListener Listen() => _transport.Listen(Host);
}

public sealed class SocketListenerTests : ChannelContract
{
    private static readonly SocketOptions Connections = new() { MaxFrame = MaxPayload + 1 };

    protected override IChannelFactory Factory { get; } = new SocketChannelFactory(Connections);

    protected override string Host => "127.0.0.1";

    protected override IChannelListener Listen() => Listen(0);

    [Fact, Parity("KP-SRV-06")]
    public async Task A_port_that_is_taken_is_left_for_the_next_one()
    {
        await using var first = Listen(0);

        await using var second = Listen(first.Port, attempts: 20);

        Assert.InRange(second.Port, first.Port + 1, first.Port + 19);
    }

    [Theory, Parity("KP-SRV-06")]
    [InlineData(1)]
    [InlineData(0)]
    public async Task A_port_that_is_taken_is_an_error_if_there_is_no_other(int attempts)
    {
        await using var first = Listen(0);

        var failure = Assert.Throws<IOException>(() => Listen(first.Port, attempts));

        Assert.Contains($"port {first.Port}:", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_of_another_machine_is_an_error_at_once()
    {
        await using var other = Listen(0);
        var elsewhere = new SocketListenerFactory(new SocketListenerOptions { Address = IPAddress.Parse("192.0.2.1"), Port = other.Port, Attempts = 100 });

        Assert.Contains($"192.0.2.1, port {other.Port}:", Assert.Throws<IOException>(elsewhere.Listen).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_peer_that_is_gone_before_it_is_accepted_does_not_stop_the_listener()
    {
        await using var listener = Listen(0);
        using (var hasty = new Socket(SocketType.Stream, ProtocolType.Tcp))
        {
            await hasty.ConnectAsync(IPAddress.Loopback, listener.Port, TestContext.Current.CancellationToken);
            hasty.LingerState = new LingerOption(true, 0);
        }

        var client = await Factory.ConnectAsync(Host, listener.Port, TestContext.Current.CancellationToken);
        await using var one = client;
        await client.SendAsync(new Frame(0, new byte[] { 7 }), TestContext.Current.CancellationToken);
        for (var accepted = 0; accepted < 2; accepted++)
        {
            await using var channel = await listener.AcceptAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            try
            {
                if (await channel!.ReceiveAsync(TestContext.Current.CancellationToken) is { } frame)
                {
                    Assert.Equal([7], frame.Payload.ToArray());
                    return;
                }
            }
            catch (ConnectionClosedException)
            {
                // The hasty one
            }
        }

        Assert.Fail("The second client was not accepted");
    }

    /// <summary>Otherwise peers that never finish a frame could take up all the memory.</summary>
    [Fact, Parity("KP-SRV-05")]
    public async Task Incomplete_frames_share_a_limit_and_give_back_what_they_took()
    {
        await using var listener = Assert.IsType<SocketListener>(new SocketListenerFactory(new SocketListenerOptions { Address = IPAddress.Loopback, Port = 0, Connections = Connections, MaxBuffered = 100_000 }).Listen());
        var (one, first) = await HalfAFrameAsync(listener, 60_000);
        await UntilAsync(() => listener.Budget.Used == 60_000);

        var (two, second) = await HalfAFrameAsync(listener, 60_000);

        Assert.Contains("100000", (await Assert.ThrowsAsync<ConnectionClosedException>(() => second)).Message, StringComparison.Ordinal);
        Assert.Equal(60_000, listener.Budget.Used);
        // The whole frame is 5 bytes longer than its payload
        await one.SendAsync(new byte[80_005 - 60_000], Cancel);
        Assert.Equal(80_000, (await first)!.Value.Payload.Length);
        Assert.Equal(0, listener.Budget.Used);
        one.Dispose();
        two.Dispose();
    }

    [Fact, Parity("KP-SRV-05")]
    public async Task A_peer_that_leaves_inside_a_frame_gives_back_what_it_took()
    {
        await using var listener = Assert.IsType<SocketListener>(Listen(0));
        var (peer, receiving) = await HalfAFrameAsync(listener, 60_000);
        await UntilAsync(() => listener.Budget.Used == 60_000);

        peer.Dispose();

        await Assert.ThrowsAsync<ConnectionClosedException>(() => receiving);
        Assert.Equal(0, listener.Budget.Used);
    }

    [Fact, Parity("KP-SRV-05")]
    public async Task A_peer_that_does_not_finish_its_frame_in_time_loses_its_connection()
    {
        await using var listener = Assert.IsType<SocketListener>(new SocketListenerFactory(new SocketListenerOptions
        {
            Address = IPAddress.Loopback, Port = 0, Connections = Connections, FrameTimeout = TimeSpan.FromMilliseconds(100),
        }).Listen());
        // Being silent between frames is no offence
        using var silent = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await silent.ConnectAsync(IPAddress.Loopback, listener.Port, Cancel);
        var waiting = ReceiveAsync((await listener.AcceptAsync(Cancel))!);

        var (peer, receiving) = await HalfAFrameAsync(listener, 60_000);

        Assert.Contains("did not finish", (await Assert.ThrowsAsync<ConnectionClosedException>(() => receiving)).Message, StringComparison.Ordinal);
        Assert.Equal(0, listener.Budget.Used);
        Assert.False(waiting.IsCompleted);
        peer.Dispose();
        silent.Dispose();
        Assert.Null(await waiting);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A peer that announces 80,000 bytes and sends fewer.</summary>
    private static async Task<(Socket Peer, Task<Frame?> Receiving)> HalfAFrameAsync(SocketListener listener, int bytes)
    {
        var peer = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await peer.ConnectAsync(IPAddress.Loopback, listener.Port, Cancel);
        var part = new byte[bytes];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(part, 80_001);
        await peer.SendAsync(part, Cancel);
        var channel = await listener.AcceptAsync(Cancel);
        return (peer, ReceiveAsync(channel!));
    }

    private static async Task<Frame?> ReceiveAsync(IChannel channel)
    {
        await using (channel)
        {
            return await channel.ReceiveAsync(Cancel);
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var left = 1000; !condition(); left--)
        {
            Assert.NotEqual(0, left);
            await Task.Delay(5, Cancel);
        }
    }

    private static IChannelListener Listen(int port, int attempts = 1) =>
        new SocketListenerFactory(new SocketListenerOptions { Address = IPAddress.Loopback, Port = port, Attempts = attempts, Connections = Connections }).Listen();
}
