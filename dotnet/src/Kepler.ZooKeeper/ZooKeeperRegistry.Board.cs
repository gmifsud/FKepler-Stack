using Kepler.Configuration;
using Kepler.Registry;
using org.apache.zookeeper;

namespace Kepler.ZooKeeper;

// The node's own two entries, which are siblings of the services
public sealed partial class ZooKeeperRegistry
{
    /// <summary>ZooKeeper ends the connection if a request is larger than a megabyte, and with it everything else that this node does there.</summary>
    private const int MaxEntry = 512 * 1024;

    // Guarded by the lock
    private IReadOnlyList<BoardEntry> _entries = [];

    /// <inheritdoc/>
    public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(settings);
        if (_options.Credential is null && !_options.OpenAcl)
        {
            // A node that provides nothing needs no credential, and does not get one for this
            LogNothingShown(_logger, KeplerKeys.ZooKeeperCredential.Name);
            return;
        }

        lock (_gate)
        {
            _entries = [new BoardEntry(_options.StatusPath, status.Sid, BoardEntry.Write(status)), new BoardEntry(_options.ConfigPath, status.Sid, BoardEntry.Write(settings))];
        }

        Wake();
    }

    /// <summary>
    /// Only a failure that passes by itself leaves this method. Anything else is logged once and tried again with the next
    /// refresh, so it does not make the loop repeat what it does for services.
    /// </summary>
    private async Task WriteAsync(Session session, BoardEntry entry, bool verify)
    {
        if (!verify && !entry.IsUnfinished)
        {
            return;
        }

        entry.IsUnfinished = false;
        try
        {
            Report(entry, await EnsureAsync(session, entry).ConfigureAwait(false), null);
        }
        // A session that ZooKeeper does not accept is replaced
        catch (Exception failure) when (!IsTransient(failure) && failure is not KeeperException.AuthFailedException)
        {
            Report(entry, BoardEntry.Problem.Refused, failure);
        }
        catch
        {
            entry.IsUnfinished = true;
            throw;
        }
    }

    /// <returns>What keeps the entry from being ours.</returns>
    private async Task<BoardEntry.Problem> EnsureAsync(Session session, BoardEntry entry)
    {
        if (entry.Sid.Contains('/', StringComparison.Ordinal) || entry.Content.Length > MaxEntry)
        {
            throw new InvalidOperationException($"ZooKeeper cannot take {entry.Content.Length} bytes as '{entry.Sid}'");
        }

        var found = await Call(session.Client.existsAsync(entry.Path)).ConfigureAwait(false);
        if (found is null)
        {
            await CreateParentsAsync(session, entry.Parent).ConfigureAwait(false);
            try
            {
                await Call(session.Client.createAsync(entry.Path, entry.Content, _ownAcl, CreateMode.EPHEMERAL)).ConfigureAwait(false);
            }
            catch (KeeperException.NodeExistsException)
            {
                // Another node with the same sid was faster. Or it is ours, from a request whose reply was lost, and this server lagged behind
                await Call(session.Client.sync(entry.Path)).ConfigureAwait(false);
                found = await Call(session.Client.existsAsync(entry.Path)).ConfigureAwait(false) ?? throw new KeeperException.NoNodeException(entry.Path);
            }

            if (found is null)
            {
                entry.IsWritten = true;
                LogPublished(_logger, entry.Path);
                return BoardEntry.Problem.None;
            }
        }

        var owner = found.getEphemeralOwner();
        if (owner != session.Client.getSessionId())
        {
            return owner == 0 ? BoardEntry.Problem.Permanent : BoardEntry.Problem.Taken;
        }

        if (!entry.IsWritten)
        {
            await Call(session.Client.setDataAsync(entry.Path, entry.Content)).ConfigureAwait(false);
            entry.IsWritten = true;
        }

        return BoardEntry.Problem.None;
    }

    /// <summary>Says once what is wrong, until something else is.</summary>
    private void Report(BoardEntry entry, BoardEntry.Problem problem, Exception? failure)
    {
        if (entry.Known == problem)
        {
            return;
        }

        entry.Known = problem;
        switch (problem)
        {
            case BoardEntry.Problem.Taken:
                LogTaken(_logger, entry.Path);
                break;
            case BoardEntry.Problem.Permanent:
                LogPermanent(_logger, entry.Path);
                break;
            case BoardEntry.Problem.Refused:
                LogNotShown(_logger, failure!, entry.Path);
                break;
        }
    }
}
