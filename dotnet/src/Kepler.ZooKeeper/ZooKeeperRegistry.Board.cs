using Kepler.Configuration;
using Kepler.Messages;
using Kepler.Registry;
using org.apache.zookeeper;
using org.apache.zookeeper.data;

namespace Kepler.ZooKeeper;

// The node's own two entries, which are siblings of the services
public sealed partial class ZooKeeperRegistry
{
    /// <summary>ZooKeeper ends the connection if a request is larger than a megabyte, and with it everything else that this node does there.</summary>
    internal const int MaxEntry = 512 * 1024;

    // Guarded by the lock
    private IReadOnlyList<BoardEntry> _entries = [];

    /// <inheritdoc/>
    public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(onPush);
        if (_options.Credential is null && !_options.OpenAcl)
        {
            // A node that provides nothing needs no credential, and does not get one for this
            LogNothingShown(_logger, KeplerKeys.ZooKeeperCredential.Name);
            return;
        }

        lock (_gate)
        {
            _entries = [new BoardEntry(_options.StatusPath, status.Sid, BoardEntry.Write(status)), new BoardEntry(_options.ConfigPath, status.Sid, BoardEntry.Write(settings), onPush)];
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
            var problem = await EnsureAsync(session, entry).ConfigureAwait(false);
            if (problem == BoardEntry.Problem.None && entry.OnPush is not null)
            {
                problem = await AnswerAsync(session, entry).ConfigureAwait(false);
            }

            Report(entry, problem, null);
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
        ThrowIfTooLarge(entry);
        if (entry.Sid.Contains('/', StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"'{entry.Sid}' cannot be part of a path");
        }

        var found = await Call(session.Client.existsAsync(entry.Path)).ConfigureAwait(false);
        if (found is null)
        {
            await CreateParentsAsync(session, entry.Parent).ConfigureAwait(false);
            // Before the request, because its reply can get lost, and a push can be there before the next pass
            (entry.Version, entry.IsUnconfirmed, entry.IsWritten) = (0, false, true);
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
                LogPublished(_logger, entry.Path);
                return BoardEntry.Problem.None;
            }
        }

        if (ProblemOf(session, found) is not BoardEntry.Problem.None and var problem)
        {
            return problem;
        }

        if (!entry.IsWritten)
        {
            entry.Version = (await Call(session.Client.setDataAsync(entry.Path, entry.Content)).ConfigureAwait(false)).getVersion();
            entry.IsWritten = true;
        }

        return BoardEntry.Problem.None;
    }

    private static BoardEntry.Problem ProblemOf(Session session, Stat found) => found.getEphemeralOwner() switch
    {
        0 => BoardEntry.Problem.Permanent,
        var owner => owner == session.Client.getSessionId() ? BoardEntry.Problem.None : BoardEntry.Problem.Taken,
    };

    /// <summary>
    /// Takes what somebody has written to the entry, and writes there what is in force then. In place, and only if nothing has been
    /// written since: Java deletes its entry and creates it again, and loses what arrives in between.
    /// </summary>
    private async Task<BoardEntry.Problem> AnswerAsync(Session session, BoardEntry entry)
    {
        // Without a credential, anyone could keep this node busy, so it looks only as often as it refreshes everything
        var read = await Call(_options.Credential is null ? session.Client.getDataAsync(entry.Path) : session.Client.getDataAsync(entry.Path, session)).ConfigureAwait(false);
        if (ProblemOf(session, read.Stat) is not BoardEntry.Problem.None and var problem)
        {
            return problem;
        }

        var version = read.Stat.getVersion();
        var isShown = read.Data.AsSpan().SequenceEqual(entry.Content);
        var written = version - entry.Version;
        // The last word is this node's own, even if the reply to that was lost
        if (isShown && written == (entry.IsUnconfirmed ? 1 : 0))
        {
            (entry.Version, entry.IsUnconfirmed) = (version, false);
            return BoardEntry.Problem.None;
        }

        if (_options.Credential is not null)
        {
            ReportOverwritten(entry, written);
        }

        if (!isShown && written > 0)
        {
            entry.Content = Take(entry, read.Data);
        }

        // An earlier answer can still reach this server
        var isUnconfirmed = entry.IsUnconfirmed && written == 0;
        // Even if it is there already. Otherwise a sender could not tell this node's answer from its own words
        (entry.Version, entry.IsUnconfirmed) = (version, false);
        try
        {
            entry.IsUnconfirmed = true;
            entry.Version = (await Call(session.Client.setDataAsync(entry.Path, entry.Content, version)).ConfigureAwait(false)).getVersion();
            entry.IsUnconfirmed = false;
        }
        catch (KeeperException.BadVersionException)
        {
            // The next push is there already, and the watch has said so. Or it was that earlier answer
            entry.IsUnconfirmed = isUnconfirmed;
        }

        return BoardEntry.Problem.None;
    }

    /// <param name="written">How often the entry has been written since this node knew what is in it. Only the last of that can be read.</param>
    private void ReportOverwritten(BoardEntry entry, int written)
    {
        var overwritten = written - (entry.IsUnconfirmed ? 2 : 1);
        if (overwritten > 0)
        {
            LogOverwritten(_logger, overwritten, entry.Path);
        }

        if (entry.IsUnconfirmed && written > 1)
        {
            LogPerhapsOverwritten(_logger, entry.Path);
        }
    }

    /// <returns>What the entry should contain now.</returns>
    private byte[] Take(BoardEntry entry, byte[] written)
    {
        if (_options.Credential is null)
        {
            LogOpenToAll(_logger, entry.Path, KeplerKeys.ZooKeeperCredential.Name);
            return entry.Content;
        }

        // The result is not larger than both. ZooKeeper has room for the few letters that need more bytes in lower case
        if (written.Length + entry.Content.Length > MaxEntry)
        {
            LogPushTooLarge(_logger, written.Length, entry.Path);
            return entry.Content;
        }

        try
        {
            return BoardEntry.Write(entry.OnPush!(BoardEntry.Read(written)));
        }
        catch (PayloadException failure)
        {
            LogUnreadable(_logger, failure, entry.Path);
        }
#pragma warning disable CA1031 // A mistake in here must not keep the registry from its work
        catch (Exception failure)
#pragma warning restore CA1031
        {
            LogPushFailed(_logger, failure, entry.Path);
        }

        return entry.Content;
    }

    private static void ThrowIfTooLarge(BoardEntry entry)
    {
        if (entry.Content.Length > MaxEntry)
        {
            throw new InvalidOperationException($"ZooKeeper cannot take {entry.Content.Length} bytes as '{entry.Sid}'");
        }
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
