using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Kepler.Interop.Tests;

/// <summary>Stands between a client and ZooKeeper, and breaks the connection at the worst moment.</summary>
internal sealed class BreakableProxy : IAsyncDisposable
{
    private const int CreateRequest = 1;
    private const int UpdateRequest = 5;
    private const int ListRequest = 8;
    private const int ListWithStateRequest = 12;
    private const int Ephemeral = 1;
    private const int EphemeralSequential = 3;
    private const int WatchEvent = -1;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly int _port;
    private readonly Task _loop;
    private Func<byte[], bool>? _lose;
    private Func<byte[], bool>? _drop;

    public BreakableProxy(string server)
    {
        _port = int.Parse(server.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        _listener.Start();
        _loop = AcceptAsync();
    }

    public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    /// <summary>Whether to swallow the notifications of watches.</summary>
    public bool LoseEvents { get; set; }

    /// <summary>Whether to hang up on everyone who connects.</summary>
    public bool Down { get; set; }

    public int Connections { get; private set; }

    public int LostReplies { get; private set; }

    public int LostEvents { get; private set; }

    /// <summary>Breaks the connection after ZooKeeper has created the next ephemeral node, and before the client learns of it.</summary>
    public void LoseNextCreation() => _lose = request => Int32(request, 4) == CreateRequest && Int32(request, request.Length - 4) == EphemeralSequential;

    /// <summary>Breaks the connection for good after ZooKeeper has created the next entry of a node, which is not numbered, and before the client learns of it.</summary>
    /// <param name="tree">What the path contains.</param>
    public void LoseNextEntry(string tree) => _lose = request =>
        Int32(request, 4) == CreateRequest && Int32(request, request.Length - 4) == Ephemeral && request.AsSpan().IndexOf(Encoding.UTF8.GetBytes(tree)) >= 0 && (Down = true);

    /// <summary>Breaks the connection for good after ZooKeeper has changed a node, and before the client learns of it.</summary>
    public void LoseNextUpdate() => _lose = request => Int32(request, 4) == UpdateRequest && (Down = true);

    /// <summary>Breaks the connection for good before ZooKeeper learns that the client wants to change a node.</summary>
    public void DropNextUpdate() => _drop = request => Int32(request, 4) == UpdateRequest && (Down = true);

    /// <summary>Breaks the connection when the client next asks for the children of a node.</summary>
    public void LoseNextListing() => _lose = request => Int32(request, 4) is ListRequest or ListWithStateRequest;

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        await _loop;
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        var connections = new List<Task>();
        try
        {
            while (true)
            {
                connections.Add(RelayAsync(await _listener.AcceptTcpClientAsync(_stopping.Token)));
            }
        }
        catch (Exception stopped) when (stopped is OperationCanceledException or SocketException)
        {
            await Task.WhenAll(connections);
        }
    }

    private async Task RelayAsync(TcpClient client)
    {
        using var server = new TcpClient();
        using var broken = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        using (client)
        {
            Connections++;
            if (Down)
            {
                return;
            }

            try
            {
                await server.ConnectAsync(IPAddress.Loopback, _port, broken.Token);
                int? lost = null;
                var up = CopyAsync(client.GetStream(), server.GetStream(), frame =>
                {
                    // A request is its number, its type and its content. The last content of a creation is the kind of node
                    if (frame.Length > 8 && _drop is { } drop && drop(frame))
                    {
                        _drop = null;
                        broken.Cancel();
                        return false;
                    }

                    if (frame.Length > 8 && _lose is { } lose && lose(frame))
                    {
                        _lose = null;
                        lost = Int32(frame, 0);
                    }

                    return true;
                }, broken.Token);
                var down = CopyAsync(server.GetStream(), client.GetStream(), frame =>
                {
                    if (lost is not null && Int32(frame, 0) == lost)
                    {
                        LostReplies++;
                        broken.Cancel();
                        return false;
                    }

                    if (LoseEvents && Int32(frame, 0) == WatchEvent)
                    {
                        LostEvents++;
                        return false;
                    }

                    return true;
                }, broken.Token);
                await Task.WhenAny(up, down);
                await broken.CancelAsync();
                await Task.WhenAll(up, down);
            }
            catch (Exception ended) when (ended is IOException or SocketException or OperationCanceledException)
            {
                // Either side has gone
            }
        }
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, Func<byte[], bool> pass, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        while (true)
        {
            await from.ReadExactlyAsync(length, cancellationToken);
            var frame = new byte[Int32(length, 0)];
            await from.ReadExactlyAsync(frame, cancellationToken);
            if (pass(frame))
            {
                await to.WriteAsync((byte[])[.. length, .. frame], cancellationToken);
            }
        }
    }

    private static int Int32(byte[] bytes, int at) => BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at));
}
