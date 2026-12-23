using Kepler.Transport;

namespace Kepler.Testing;

/// <summary>
/// What every <see cref="IChannel"/>, <see cref="IChannelFactory"/> and <see cref="IChannelListener"/> does.
/// Runs in memory and over TCP, so tests that use the fake can trust it.
/// </summary>
public abstract class ChannelContract
{
    protected const int MaxPayload = 100_000;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    protected abstract IChannelFactory Factory { get; }

    protected abstract IChannelListener Listen();

    /// <summary>The host that reaches what <see cref="Listen"/> returned.</summary>
    protected abstract string Host { get; }

    [Fact]
    public async Task Frames_arrive_in_order_in_both_directions()
    {
        await using var listener = Listen();
        var (client, server) = await ConnectAsync(listener);
        await using var one = client;
        await using var two = server;

        for (byte number = 0; number < 10; number++)
        {
            await client.SendAsync(new Frame(1, new byte[] { number }), Cancel);
            await server.SendAsync(new Frame(0, new byte[] { number, number }), Cancel);
        }

        for (byte number = 0; number < 10; number++)
        {
            var (request, reply) = ((await server.ReceiveAsync(Cancel))!.Value, (await client.ReceiveAsync(Cancel))!.Value);
            Assert.Equal((1, 0), (request.Serial, reply.Serial));
            Assert.Equal([number], request.Payload.ToArray());
            Assert.Equal([number, number], reply.Payload.ToArray());
        }
    }

    [Fact]
    public async Task The_largest_payload_arrives()
    {
        await using var listener = Listen();
        var (client, server) = await ConnectAsync(listener);
        await using var one = client;
        await using var two = server;
        Assert.Equal((MaxPayload, MaxPayload), (client.MaxPayload, server.MaxPayload));

        await client.SendAsync(new Frame(0, new byte[MaxPayload]), Cancel);

        Assert.Equal(MaxPayload, (await server.ReceiveAsync(Cancel))!.Value.Payload.Length);
    }

    [Fact]
    public async Task What_was_sent_before_closing_still_arrives()
    {
        await using var listener = Listen();
        var (client, server) = await ConnectAsync(listener);
        await using var one = client;

        await server.SendAsync(new Frame(0, new byte[] { 1 }), Cancel);
        await server.DisposeAsync();

        Assert.NotNull(await client.ReceiveAsync(Cancel));
        Assert.Null(await client.ReceiveAsync(Cancel));
    }

    [Fact]
    public async Task A_closed_channel_neither_sends_nor_waits()
    {
        await using var listener = Listen();
        var (client, server) = await ConnectAsync(listener);
        await using var two = server;
        var receiving = client.ReceiveAsync(Cancel).AsTask();

        await client.DisposeAsync();
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ConnectionClosedException>(() => client.SendAsync(new Frame(0, new byte[1]), Cancel).AsTask());
        await Assert.ThrowsAsync<ConnectionClosedException>(() => receiving);
    }

    [Fact]
    public async Task A_wait_for_a_frame_can_be_cancelled()
    {
        await using var listener = Listen();
        var (client, server) = await ConnectAsync(listener);
        await using var one = client;
        await using var two = server;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReceiveAsync(cancel.Token).AsTask());
    }

    [Fact]
    public async Task A_listener_that_is_closed_ends_the_wait_and_refuses_connections_but_keeps_those_it_has()
    {
        var listener = Listen();
        var port = listener.Port;
        var (client, server) = await ConnectAsync(listener);
        await using var one = client;
        await using var two = server;
        var accepting = listener.AcceptAsync(Cancel).AsTask();

        await listener.DisposeAsync();

        Assert.Null(await accepting.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        await Assert.ThrowsAsync<ConnectionClosedException>(() => Factory.ConnectAsync(Host, port, Cancel));
        await client.SendAsync(new Frame(0, new byte[1]), Cancel);
        Assert.NotNull(await server.ReceiveAsync(Cancel));
    }

    protected async Task<(IChannel Client, IChannel Server)> ConnectAsync(IChannelListener listener)
    {
        var client = await Factory.ConnectAsync(Host, listener.Port, Cancel);
        return (client, Assert.IsAssignableFrom<IChannel>(await listener.AcceptAsync(Cancel)));
    }
}
