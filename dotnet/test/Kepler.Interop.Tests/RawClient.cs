using org.apache.zookeeper;
using Client = org.apache.zookeeper.ZooKeeper;

namespace Kepler.Interop.Tests;

/// <summary>A peer without a credential, such as a Java node.</summary>
internal sealed class RawClient : Watcher, IAsyncDisposable
{
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private RawClient(string hosts, Client? session) => Client = session is null
        ? new Client(hosts, 10_000, this)
        : new Client(hosts, 10_000, this, session.getSessionId(), session.getSessionPasswd());

    public Client Client { get; }

    /// <param name="session">One to take over.</param>
    public static async Task<RawClient> StartAsync(string hosts, Client? session = null)
    {
        var client = new RawClient(hosts, session);
        await client._connected.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        return client;
    }

    public override Task process(WatchedEvent change)
    {
        if (change.getState() == Event.KeeperState.SyncConnected)
        {
            _connected.TrySetResult();
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await Client.closeAsync();
}
