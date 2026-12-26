using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kepler.Sockets;
using Kepler.Transport;

namespace Kepler.Contract.Tests;

public sealed class SocketChannelTests : IDisposable
{
    private const int MaxFrame = 100_000;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public SocketChannelTests() => _listener.Start();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose() => _listener.Dispose();

    [Fact, Parity("KP-WIRE-01")]
    public async Task A_frame_is_its_length_its_serial_and_its_payload()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;

        await channel.SendAsync(new Frame(1, new byte[] { 7, 8, 9 }), Cancel);
        await peer.WriteAsync(new byte[] { 0, 0, 0, 3, 0, 5, 6 }, Cancel);

        Assert.Equal([0, 0, 0, 4, 1, 7, 8, 9], await ReadAsync(peer, 8));
        var received = Assert.NotNull(await channel.ReceiveAsync(Cancel));
        Assert.Equal(0, received.Serial);
        Assert.Equal([5, 6], received.Payload.ToArray());
    }

    [Fact, Parity("KP-WIRE-01")]
    public async Task Frames_arrive_whole_however_they_are_cut()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;
        var random = new Random(3);
        int[] sizes = [0, 1, 4095, 4096, 70_000, MaxFrame - 1, 5];
        byte[] stream = [.. sizes.SelectMany(size => Framed((byte)(size % 2), Bytes(size)))];
        var sending = Task.Run(async () =>
        {
            for (var sent = 0; sent < stream.Length;)
            {
                var part = Math.Min(sent < 20 ? 1 : random.Next(1, 9000), stream.Length - sent);
                await peer.WriteAsync(stream.AsMemory(sent, part), Cancel);
                sent += part;
            }
        }, Cancel);

        foreach (var size in sizes)
        {
            var frame = Assert.NotNull(await channel.ReceiveAsync(Cancel));
            Assert.Equal(size % 2, frame.Serial);
            Assert.True(frame.Payload.Span.SequenceEqual(Bytes(size)));
        }

        await sending;
    }

    [Fact, Parity("KP-WIRE-01")]
    public async Task Frames_sent_at_once_do_not_mix()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;
        var sizes = Enumerable.Range(0, 200).Select(number => number * 400).ToList();

        var sending = Task.WhenAll(sizes.Select(size => Task.Run(() => channel.SendAsync(new Frame(0, Bytes(size)), Cancel).AsTask(), Cancel)));
        var received = new List<int>();
        for (var count = 0; count < sizes.Count; count++)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(await ReadAsync(peer, 4));
            var body = await ReadAsync(peer, length);
            Assert.True(body.AsSpan(1).SequenceEqual(Bytes(length - 1)));
            received.Add(length - 1);
        }

        await sending;
        Assert.Equal(sizes, received.Order());
    }

    [Theory, Parity("KP-WIRE-13")]
    [InlineData(MaxFrame + 1)]
    [InlineData(int.MaxValue)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_length_outside_the_limits_ends_the_connection_before_anything_is_stored(int length)
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;
        var head = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(head, length);
        await peer.WriteAsync(head, Cancel);

        var failure = await Assert.ThrowsAsync<ConnectionClosedException>(() => channel.ReceiveAsync(Cancel).AsTask());

        Assert.Contains($"{length}", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_end_of_the_stream_is_the_end_only_between_frames()
    {
        var (whole, first) = await ConnectAsync();
        var (cut, second) = await ConnectAsync();
        await first.WriteAsync(Framed(0, [1]), Cancel);
        await second.WriteAsync(Framed(0, [1, 2, 3]).AsMemory(0, 6), Cancel);
        await first.DisposeAsync();
        await second.DisposeAsync();

        Assert.NotNull(await whole.ReceiveAsync(Cancel));
        Assert.Null(await whole.ReceiveAsync(Cancel));
        await Assert.ThrowsAsync<ConnectionClosedException>(() => cut.ReceiveAsync(Cancel).AsTask());
        await whole.DisposeAsync();
        await cut.DisposeAsync();
    }

    [Fact]
    public async Task A_peer_that_does_not_read_makes_senders_wait_and_a_cancelled_wait_does_no_harm()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;
        var sent = 0;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        // Kernel buffers take several megabytes, and the channel's own one more
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while (sent < 5000)
            {
                patience.CancelAfter(TimeSpan.FromSeconds(1));
                await channel.SendAsync(new Frame(0, Bytes(50_000)), patience.Token);
                sent++;
            }
        });

        // One frame was taken over although its sender stopped waiting
        for (var frame = 0; frame <= sent; frame++)
        {
            Assert.Equal(Framed(0, Bytes(50_000)), await ReadAsync(peer, 50_005));
        }

        await channel.SendAsync(new Frame(1, new byte[] { 9 }), Cancel);
        Assert.Equal([0, 0, 0, 2, 1, 9], await ReadAsync(peer, 6));
    }

    [Fact]
    public async Task Closing_writes_what_is_waiting_and_refuses_the_rest()
    {
        var (channel, peer) = await ConnectAsync();
        for (var count = 0; count < 20; count++)
        {
            await channel.SendAsync(new Frame(0, Bytes(40_000)), Cancel);
        }

        var closing = channel.DisposeAsync();
        await ReadAsync(peer, 20 * 40_005);

        Assert.Equal(0, await peer.ReadAsync(new byte[1], Cancel));
        await closing;
        await Assert.ThrowsAsync<ConnectionClosedException>(() => channel.SendAsync(new Frame(0, new byte[1]), Cancel).AsTask());
    }

    [Fact]
    public async Task Closing_does_not_wait_for_ever_for_a_peer_that_does_not_read()
    {
        var (channel, peer) = await ConnectAsync(new SocketOptions { MaxFrame = 100_000_000, CloseTimeout = TimeSpan.FromSeconds(1) });
        var stuck = channel.SendAsync(new Frame(0, new byte[50_000_000]), Cancel).AsTask();
        var started = Stopwatch.StartNew();

        await channel.DisposeAsync();

        // One limit for everything
        Assert.InRange(started.ElapsedMilliseconds, 0, 1800);
        await stuck.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        // Not before: a peer that is collected closes its socket
        await peer.DisposeAsync();
    }

    [Fact]
    public async Task A_frame_that_nobody_waits_for_any_more_is_not_sent()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.SendAsync(new Frame(0, new byte[] { 1 }), new CancellationToken(true)).AsTask());
        await channel.SendAsync(new Frame(0, new byte[] { 2 }), Cancel);

        Assert.Equal([0, 0, 0, 2, 0, 2], await ReadAsync(peer, 6));
    }

    /// <summary>A server keeps this low, because what is not sent yet is in no other limit.</summary>
    [Fact, Parity("KP-SRV-05")]
    public async Task How_much_may_wait_to_be_sent_can_be_set()
    {
        // More than the system takes for a peer that does not read
        const int Size = 50_000_000;
        foreach (var (maxUnsent, waits) in new[] { (2 * Size, false), (Size / 2, true) })
        {
            var (channel, peer) = await ConnectAsync(new SocketOptions { MaxFrame = 2 * Size, MaxUnsent = maxUnsent, CloseTimeout = TimeSpan.FromMilliseconds(100) });

            var sending = channel.SendAsync(new Frame(0, new byte[Size]), Cancel).AsTask();

            Assert.Equal(waits, !sending.IsCompleted);
            await channel.DisposeAsync();
            await sending;
            await peer.DisposeAsync();
        }
    }

    /// <summary>A sender that blocks its thread must not keep the connection from closing.</summary>
    [Fact, Parity("KP-RES-12")]
    public async Task What_a_sender_does_next_does_not_hold_up_closing()
    {
        var (channel, peer) = await ConnectAsync(new SocketOptions { MaxFrame = 100_000_000, CloseTimeout = TimeSpan.FromMilliseconds(100) });
        using var release = new ManualResetEventSlim();
        // Returns as soon as the frame is taken over and there is no room for another
        var sender = SendAndBlockAsync();
        Assert.False(sender.IsCompleted);

        var closing = channel.DisposeAsync().AsTask();
        var first = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(5), Cancel));
        release.Set();

        Assert.Same(closing, first);
        await sender;
        await peer.DisposeAsync();

        async Task SendAndBlockAsync()
        {
            await channel.SendAsync(new Frame(0, new byte[50_000_000]), Cancel).ConfigureAwait(false);
            release.Wait(Cancel);
        }
    }

    /// <summary>What it says decides whether a call may be repeated.</summary>
    [Fact, Parity("KP-RES-12")]
    public async Task Closing_tells_each_sender_at_once_whether_its_frame_was_taken_over()
    {
        var (channel, peer) = await ConnectAsync(new SocketOptions { MaxFrame = 100_000_000, CloseTimeout = TimeSpan.FromSeconds(3) });
        var taken = channel.SendAsync(new Frame(0, new byte[50_000_000]), Cancel).AsTask();
        var queued = channel.SendAsync(new Frame(0, new byte[1]), Cancel).AsTask();
        Assert.False(taken.IsCompleted || queued.IsCompleted);
        var started = Stopwatch.StartNew();

        var closing = channel.DisposeAsync().AsTask();
        await taken;
        await Assert.ThrowsAsync<ConnectionClosedException>(() => queued);

        Assert.InRange(started.ElapsedMilliseconds, 0, 1500);
        await closing;
        await peer.DisposeAsync();
    }

    [Fact]
    public async Task A_reset_connection_is_reported_as_such()
    {
        var (channel, peer) = await ConnectAsync();
        await using var _ = channel;
        peer.Socket.LingerState = new LingerOption(true, 0);
        // The stream would shut the socket down first, and that is an orderly end
        peer.Socket.Dispose();

        await Assert.ThrowsAsync<ConnectionClosedException>(() => channel.ReceiveAsync(Cancel).AsTask());
    }

    [Fact]
    public async Task A_refused_connection_names_the_address()
    {
        var port = Port;
        _listener.Stop();

        var failure = await Assert.ThrowsAsync<ConnectionClosedException>(() => new SocketChannelFactory(new SocketOptions()).ConnectAsync("127.0.0.1", port, Cancel));

        Assert.Contains($"127.0.0.1:{port}", failure.Message, StringComparison.Ordinal);
    }

    [Fact, Parity("KP-RES-12")]
    public async Task The_operating_system_looks_for_peers_that_have_vanished()
    {
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, Port, Cancel);
        await using var channel = new SocketChannel(socket, new SocketOptions());

        Assert.Equal(1, socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
        Assert.InRange((int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime)!, 1, 60);
        if (OperatingSystem.IsLinux())
        {
            // Linux sends no probes while data is unacknowledged. Then this one counts: TCP_USER_TIMEOUT
            var limit = new byte[4];
            socket.GetRawSocketOption(6, 18, limit);
            Assert.InRange(BitConverter.ToInt32(limit), 1000, 60_000);
        }
    }

    private async Task<(IChannel Channel, NetworkStream Peer)> ConnectAsync(SocketOptions? options = null)
    {
        var accepting = _listener.AcceptSocketAsync(Cancel);
        var channel = await new SocketChannelFactory(options ?? new SocketOptions { MaxFrame = MaxFrame }).ConnectAsync("127.0.0.1", Port, Cancel);
        return (channel, new NetworkStream(await accepting, ownsSocket: true));
    }

    private static byte[] Framed(byte serial, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, 1 + payload.Length);
        frame[4] = serial;
        payload.CopyTo(frame, 5);
        return frame;
    }

    /// <summary>Different for each size, so that a mix-up shows.</summary>
    private static byte[] Bytes(int size) => [.. Enumerable.Range(size, size).Select(value => (byte)(value * 31))];

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
    {
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes, Cancel);
        return bytes;
    }
}
