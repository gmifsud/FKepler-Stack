using org.apache.zookeeper;
using Client = org.apache.zookeeper.ZooKeeper;

namespace Kepler.ZooKeeper;

/// <summary>
/// One ZooKeeper session. ZooKeeper's client reconnects it by itself, and sets its watches again. Once it has expired it is
/// useless, and so is every node it created.
/// </summary>
internal sealed class Session : Watcher
{
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(5);

    private readonly Action<WatchedEvent> _changed;
    private volatile bool _lost;

    // The client's default is to write log files to the working directory
    static Session() => Client.LogToFile = false;

    public Session(ZooKeeperOptions options, Action<WatchedEvent> changed)
    {
        _changed = changed;
        Client = new Client(options.Hosts, (int)options.SessionTimeout.TotalMilliseconds, this);
        if (options.Credential is { } credential)
        {
            Client.addAuthInfo(options.Scheme, System.Text.Encoding.UTF8.GetBytes(credential));
        }
    }

    public Client Client { get; }

    /// <summary>Whether a new session is needed.</summary>
    public bool Lost
    {
        get => _lost;
        set => _lost = value;
    }

    /// <summary>Whether ZooKeeper has carried out any request.</summary>
    public bool WasUseful { get; set; }

    public override Task process(WatchedEvent change)
    {
        if (change.getState() is Event.KeeperState.Expired or Event.KeeperState.AuthFailed)
        {
            _lost = true;
        }

        _changed(change);
        return Task.CompletedTask;
    }

    /// <summary>Ends the session, which removes the nodes it created. Gives up if ZooKeeper does not answer.</summary>
    public async Task CloseAsync()
    {
        try
        {
            await Client.closeAsync().WaitAsync(CloseLimit).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is KeeperException or TimeoutException)
        {
            // The session then expires on the server
        }
    }
}
