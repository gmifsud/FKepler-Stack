using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Kepler.Configuration;
using Kepler.Messages;
using org.apache.zookeeper;
using org.apache.zookeeper.data;

namespace Kepler.ZooKeeper;

/// <summary>What became of a push.</summary>
public enum PushResult
{
    /// <summary>
    /// The node has not answered in time. It can still do so. Or there is no such node, or no ZooKeeper, or somebody has replaced the
    /// node's entry.
    /// </summary>
    NotConfirmed,

    /// <summary>The node shows the settings as it was asked to. A Java node does so whatever it makes of them.</summary>
    Applied,

    /// <summary>The node has kept its settings, all of them. Its log says why.</summary>
    Refused,
}

/// <summary>
/// Changes settings of a node while it runs, and says what became of it. See docs/dotnet-port/wire-contract.md § 8 for how nodes
/// answer. Several senders can change one node at the same time: each waits until the push before its own is answered. Whoever writes
/// to the entry in another way can overwrite a push. It is then sent again, but what they have written can pass for the node's answer.
/// </summary>
/// <param name="options">Where the node is registered. The credential must be the node's own.</param>
public sealed class SettingsSender(ZooKeeperOptions options)
{
    /// <summary>Longer than a node needs that finds the push only when it next refreshes everything.</summary>
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// For the node to answer what somebody else has written over the push. Until then, that looks as if the node had refused.
    /// </summary>
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long nothing must have happened before a sender writes again. Longer than <see cref="Settling"/>, or two senders whose
    /// pushes are refused would keep each other from ever seeing that.
    /// </summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);

    /// <summary>For a node that has been told of a push.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <param name="sid">Whose settings.</param>
    /// <param name="changes">By name, with or without a profile. All others stay as they are.</param>
    /// <param name="isOpen">
    /// Whether to accept a node whose entry anyone can write, which is every Java node. Then anyone can also have written the answer.
    /// </param>
    /// <param name="timeout">15 s if null. If ZooKeeper does not answer, it takes up to 5 s more to give up the session.</param>
    /// <exception cref="ArgumentException">There is a secret among the changes, which everyone could read, or they are too large. Or that cannot be a sid.</exception>
    /// <exception cref="InvalidOperationException">
    /// Only without <paramref name="isOpen"/>: there is no credential of the kind <c>digest</c>, or it is not the only one that can write
    /// the entry.
    /// </exception>
    /// <exception cref="KeeperException">ZooKeeper does not allow it. With <paramref name="isOpen"/>, that also means another credential.</exception>
    /// <exception cref="OperationCanceledException">By the caller. The push may have been sent.</exception>
    public async Task<PushResult> PushAsync(string sid, IReadOnlyDictionary<string, string> changes, bool isOpen = false, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(sid);
        ArgumentNullException.ThrowIfNull(changes);
        if (!isOpen && (options.Credential is null || options.Scheme != ZooKeeperOptions.DigestScheme))
        {
            throw new InvalidOperationException($"Only the credential of a node can change it, and only for '{ZooKeeperOptions.DigestScheme}' can this node see whose an entry is. Set '{KeplerKeys.ZooKeeperCredential.Name}'");
        }

        if (sid.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("It cannot be part of a path", nameof(sid));
        }

        var wanted = Prepare(changes);
        var push = BoardEntry.WritePush(wanted);
        // What is there already counts as well, and then the node refuses
        if (push.Length > ZooKeeperRegistry.MaxEntry)
        {
            throw new ArgumentException($"{push.Length} bytes, and no node takes more than {ZooKeeperRegistry.MaxEntry}", nameof(changes));
        }

        using var ends = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ends.CancelAfter(timeout ?? DefaultTimeout);
        var session = new Session(options, _ => { });
        try
        {
            return await SendAsync(session.Client, $"{options.ConfigPath}/{sid}", wanted, push, isOpen, ends.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PushResult.NotConfirmed;
        }
        finally
        {
            await session.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>As every node reads them, so that the answer can be compared.</summary>
    private static Dictionary<string, string> Prepare(IReadOnlyDictionary<string, string> changes)
    {
        var wanted = new Dictionary<string, string>();
        foreach (var (name, value) in changes)
        {
            var (plain, text) = Settings.Plain(name, value);
            if (KeplerKeys.All.Any(key => key.IsSecret && (plain == key.Name || plain.EndsWith($".{key.Name}", StringComparison.Ordinal))))
            {
                throw new ArgumentException($"'{plain}' is a secret, and everyone can read what is pushed", nameof(changes));
            }

            wanted[plain] = text;
        }

        return wanted;
    }

    private async Task<PushResult> SendAsync(org.apache.zookeeper.ZooKeeper client, string path, Dictionary<string, string> wanted, byte[] push, bool isOpen, CancellationToken cancellationToken)
    {
        // The entry after our push. Null if we have not sent it, or cannot know whether it has arrived. Sending it twice does no harm
        Stat? sent = null;
        var hasSent = false;
        // Whether that was together with another push, which can be the reason for a refusal
        var isJoined = false;
        // How long the entry has been as it is
        (long Entry, int Version) last = (0, 0);
        var since = 0L;
        while (true)
        {
            try
            {
                var found = await client.getDataAsync(path).WaitAsync(cancellationToken).ConfigureAwait(false);
                var now = (Entry: found.Stat.getCzxid(), Version: found.Stat.getVersion());
                if (now != last)
                {
                    (last, since) = (now, Stopwatch.GetTimestamp());
                }

                var next = hasSent && Stopwatch.GetElapsedTime(since) <= Quiet ? null : push;
                var joins = false;
                if (found.Stat.getEphemeralOwner() == 0)
                {
                    // From no node
                    next = null;
                }
                else if (BoardEntry.IsPush(found.Data))
                {
                    // Ours or another one. Only Java can miss it, because it begins to watch its entry after it has created it. The next one wakes it
                    var isMissed = isOpen && Stopwatch.GetElapsedTime(since) > Patience;
                    var isOurs = sent?.getCzxid() == now.Entry && sent.getVersion() == now.Version;
                    next = !isMissed ? null : isOurs ? found.Data : Joined(found.Data, wanted);
                    joins = isJoined || !isOurs;
                }
                else
                {
                    // Only who may write the entry can answer in place. Anyone can delete it and put another one there
                    var isAnswer = sent?.getCzxid() == now.Entry;
                    if ((isAnswer || (isOpen && hasSent)) && Holds(BoardEntry.Read(found.Data), wanted))
                    {
                        return PushResult.Applied;
                    }

                    // Any later version could be the answer to somebody who has changed the same setting since
                    if (isAnswer && !isJoined && now.Version == sent!.getVersion() + 1)
                    {
                        if (Stopwatch.GetElapsedTime(since) > Settling)
                        {
                            return PushResult.Refused;
                        }

                        next = null;
                    }
                }

                if (next is not null)
                {
                    sent = null;
                    if (isOpen || await IsOwnAsync(client, path, found.Stat, isExpected: !hasSent, cancellationToken).ConfigureAwait(false))
                    {
                        var changed = await client.setDataAsync(path, next, now.Version).WaitAsync(cancellationToken).ConfigureAwait(false);
                        (hasSent, sent) = (true, changed.getCzxid() == now.Entry ? changed : null);
                        isJoined = joins;
                    }
                }
            }
            catch (Exception failure) when (failure is KeeperException.BadVersionException or PayloadException || (ZooKeeperRegistry.IsTransient(failure) && failure is not OperationCanceledException))
            {
                // Somebody was faster, the node is replacing its entry, or the connection was lost
            }
            catch (KeeperException.NoAuthException) when (hasSent)
            {
                // Somebody has replaced the entry
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Another push with ours, so that neither is lost.</summary>
    private static byte[] Joined(byte[] other, Dictionary<string, string> wanted)
    {
        var both = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in BoardEntry.Read(other).Concat(wanted))
        {
            both[name] = value;
        }

        return BoardEntry.WritePush(both);
    }

    private static bool Holds(IReadOnlyDictionary<string, string> shown, Dictionary<string, string> wanted) =>
        wanted.All(setting => shown.Any(entry => string.Equals(entry.Key, setting.Key, StringComparison.OrdinalIgnoreCase) && entry.Value == setting.Value));

    /// <param name="isExpected">Whether the caller can still do something about it. After the push has been sent, somebody has replaced the entry.</param>
    /// <returns>False if it is another entry by now.</returns>
    private async Task<bool> IsOwnAsync(org.apache.zookeeper.ZooKeeper client, string path, Stat found, bool isExpected, CancellationToken cancellationToken)
    {
        var rights = await client.getACLAsync(path).WaitAsync(cancellationToken).ConfigureAwait(false);
        if (rights.Stat.getCzxid() != found.getCzxid())
        {
            return false;
        }

        return rights.Acls.Where(right => right.getPerms() != (int)ZooDefs.Perms.READ).All(right => IsOwn(right.getId()))
            ? true
            : !isExpected ? false
            : throw new InvalidOperationException($"Others than the owner of the credential can write {path}, so nobody could trust the answer. A Java node lets everyone do so, and has to be accepted as open");
    }

    [SuppressMessage("Security", "CA5350", Justification = "ZooKeeper's format. It identifies the owner, and protects nothing")]
    private bool IsOwn(Id id) => id.getScheme() == ZooKeeperOptions.DigestScheme
        && id.getId() == $"{options.Credential![..options.Credential!.IndexOf(':', StringComparison.Ordinal)]}:{Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(options.Credential!)))}";
}
