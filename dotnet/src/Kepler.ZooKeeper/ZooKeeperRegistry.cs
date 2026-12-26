using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.ExceptionServices;
using Kepler.Configuration;
using Kepler.Messages;
using Kepler.Registry;
using Microsoft.Extensions.Logging;
using org.apache.zookeeper;
using org.apache.zookeeper.data;

namespace Kepler.ZooKeeper;

/// <summary>
/// Java's registry, in ZooKeeper. See docs/dotnet-port/wire-contract.md § Registry.
/// <para>
/// Callers and watches only record what is wanted and what may have changed. One loop compares that with ZooKeeper and
/// removes the difference. Repeating a pass is harmless, so every failure has one remedy: run another.
/// </para>
/// </summary>
public sealed partial class ZooKeeperRegistry : IServiceRegistry, INodeBoard
{
    /// <summary>The name of the meter. Its counter <c>kepler.registry.invalid_nodes</c> counts nodes that were skipped.</summary>
    public const string MeterName = "Kepler.ZooKeeper";

    private const long VersionOfInvalid = -1;

    private static readonly TimeSpan FirstBackoff = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(10);
    private static readonly Counter<long> InvalidNodes = new Meter(MeterName).CreateCounter<long>("kepler.registry.invalid_nodes");

    private readonly ZooKeeperOptions _options;
    private readonly ILogger _logger;
    private readonly List<ACL> _ownAcl;
    private readonly List<ACL> _parentAcl;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _wake = new(0);

    private readonly Lock _gate = new();
    private readonly Dictionary<ServiceKey, Publication> _publications = [];
    private readonly Dictionary<ServiceKey, Observation> _observations = [];
    private Task? _loop;

    // Used by the loop only
    private Session? _session;
    private long _refreshed;
    private int _uselessSessions;
    private bool _hasLoggedExceptions;

    public ZooKeeperRegistry(ZooKeeperOptions options, ILogger<ZooKeeperRegistry> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _logger = logger;
        _ownAcl = options.Credential is null
            ? ZooDefs.Ids.OPEN_ACL_UNSAFE
            : [new ACL((int)ZooDefs.Perms.ALL, ZooDefs.Ids.AUTH_IDS), new ACL((int)ZooDefs.Perms.READ, ZooDefs.Ids.ANYONE_ID_UNSAFE)];
        _parentAcl = options.RestrictParents ? _ownAcl : ZooDefs.Ids.OPEN_ACL_UNSAFE;
    }

    /// <summary>The current session, for tests that end it.</summary>
    internal org.apache.zookeeper.ZooKeeper? Client => _session?.Client;

    public async Task PublishAsync(Instance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_options.Credential is null && !_options.OpenAcl)
        {
            throw new InvalidOperationException(
                $"Publishing needs a credential in '{KeplerKeys.ZooKeeperCredential.Name}'. To let anyone who reaches ZooKeeper change this node's entries, set '{KeplerKeys.ZooKeeperOpenAcl.Name}'");
        }

        if (instance.Token.Length > 0)
        {
            LogPublishedToken(_logger, instance.Service, KeplerKeys.PublishToken.Name);
        }

        Publication? publication;
        Request request;
        lock (_gate)
        {
            if (!_publications.TryGetValue(instance.Service, out publication))
            {
                _publications.Add(instance.Service, publication = new Publication(ServicePath(instance.Service)));
            }

            request = publication.Ask(instance);
        }

        // The caller is told that it failed, so it must not happen later
        await AppliedAsync(request.Applied, _options.StartUnconnected, () => publication.Drop(request), cancellationToken).ConfigureAwait(false);
    }

    public async Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default)
    {
        Request request;
        lock (_gate)
        {
            if (!_publications.TryGetValue(service, out var publication))
            {
                return;
            }

            request = publication.Ask(null);
        }

        // Stays in force even if the wait fails: a node that is leaving must not be announced again
        await AppliedAsync(request.Applied, unconnected: false, () => { }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(observer);
        var observation = new Observation(service, ServicePath(service), observer);
        lock (_gate)
        {
            if (!_observations.TryAdd(service, observation))
            {
                throw new InvalidOperationException($"{service} is already observed");
            }
        }

        await AppliedAsync(observation.Reported, _options.StartUnconnected, () => _observations.Remove(service), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends the session, which withdraws everything.</summary>
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            _stopping.Cancel();
            loop = _loop;
        }

        if (loop is not null)
        {
            await loop.ConfigureAwait(false);
        }
    }

    /// <summary>Wakes the loop and waits until it has done what was asked.</summary>
    /// <param name="giveUp">Called under the lock when the wait fails, unless it was done in the meantime after all.</param>
    private async Task AppliedAsync(Completion applied, bool unconnected, Action giveUp, CancellationToken cancellationToken)
    {
        Wake();
        if (unconnected)
        {
            return;
        }

        try
        {
            await applied.Task.WaitAsync(_options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                if (applied.Task.IsCompletedSuccessfully)
                {
                    return;
                }

                giveUp();
            }

            _wake.Release();
            if (failure is TimeoutException)
            {
                throw new TimeoutException($"ZooKeeper at {_options.Hosts} did not answer within {_options.ConnectTimeout}", failure);
            }

            throw;
        }
    }

    /// <summary>Lets the loop look at what has changed, and starts it if it is the first time.</summary>
    private void Wake()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
            _loop ??= Task.Run(RunAsync, CancellationToken.None);
        }

        _wake.Release();
    }

    private async Task RunAsync()
    {
        var failures = 0;
        while (!_stopping.IsCancellationRequested)
        {
            TimeSpan wait;
            while (_wake.Wait(0))
            {
                // One pass answers every call so far
            }

            try
            {
                await ReconcileAsync().ConfigureAwait(false);
                failures = 0;
                wait = _session is null ? _options.Refresh : _options.Refresh - Stopwatch.GetElapsedTime(_refreshed);
            }
            catch (Exception) when (_stopping.IsCancellationRequested)
            {
                break;
            }
            catch (Exception failure)
            {
                wait = Backoff(failures++);
                LogFailure(_logger, failure, wait);
            }

            try
            {
                await _wake.WaitAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        if (_session is not null)
        {
            await _session.CloseAsync().ConfigureAwait(false);
        }

        lock (_gate)
        {
            var disposed = new ObjectDisposedException(nameof(ZooKeeperRegistry));
            foreach (var applied in _publications.Values.SelectMany(publication => publication.Requests).Select(request => request.Applied).Concat(_observations.Values.Select(observation => observation.Reported)))
            {
                applied.Fail(disposed);
            }
        }
    }

    /// <summary>Doubles up to a limit. The random part keeps nodes that failed together from returning together.</summary>
    private static TimeSpan Backoff(int failures)
    {
        var longest = Math.Min(FirstBackoff.TotalMilliseconds * Math.Pow(2, failures), MaxBackoff.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(longest * (0.5 + (Random.Shared.NextDouble() / 2)));
    }

    private async Task ReconcileAsync()
    {
        if (_session is { Lost: true } lost)
        {
            await EndAsync(lost).ConfigureAwait(false);
        }

        List<Publication> publications;
        List<Observation> observations;
        List<BoardEntry> entries;
        lock (_gate)
        {
            publications = [.. _publications.Values];
            observations = [.. _observations.Values];
            entries = [.. _entries];
        }

        if (_session is null && publications.Count == 0 && observations.Count == 0 && entries.Count == 0)
        {
            return;
        }

        var session = _session ??= new Session(_options, OnChanged);
        var everything = _refreshed == 0 || Stopwatch.GetElapsedTime(_refreshed) >= _options.Refresh;

        // One service that fails must not keep the others from being up to date
        Exception? failed = null;
        foreach (var publication in publications)
        {
            failed = await FailureOfAsync(session, ApplyAsync(session, publication, everything)).ConfigureAwait(false) ?? failed;
        }

        foreach (var observation in observations)
        {
            failed = await FailureOfAsync(session, ReportAsync(session, observation, everything)).ConfigureAwait(false) ?? failed;
        }

        // Last, because services matter more
        foreach (var entry in entries)
        {
            failed = await FailureOfAsync(session, WriteAsync(session, entry, everything)).ConfigureAwait(false) ?? failed;
        }

        if (everything)
        {
            // What failed is marked, and is read again on its own
            _refreshed = Stopwatch.GetTimestamp();
        }

        if (failed is not null)
        {
            ExceptionDispatchInfo.Throw(failed);
        }
    }

    private static async Task<Exception?> FailureOfAsync(Session session, Task work)
    {
        try
        {
            await work.ConfigureAwait(false);
            return null;
        }
        catch (Exception failure)
        {
            if (failure is KeeperException.SessionExpiredException or KeeperException.AuthFailedException)
            {
                session.Lost = true;
            }

            return failure;
        }
    }

    /// <summary>Forgets a lost session, so that the next one starts anew.</summary>
    private async Task EndAsync(Session lost)
    {
        LogLost(_logger);
        await lost.CloseAsync().ConfigureAwait(false);
        _session = null;
        // The watches went with the session, so everything must be read again
        _refreshed = 0;
        lock (_gate)
        {
            foreach (var publication in _publications.Values)
            {
                publication.Forget();
            }
        }

        // ZooKeeper keeps each session until it expires. Nothing may shorten this pause, least of all another call
        _uselessSessions = lost.WasUseful ? 0 : _uselessSessions + 1;
        if (_uselessSessions > 0)
        {
            await Task.Delay(Backoff(_uselessSessions - 1), _stopping.Token).ConfigureAwait(false);
        }
    }

    /// <summary>The exceptions to the security rules that are in use, once. See ADR 0002. None is as long as this node writes nothing.</summary>
    private void LogExceptions()
    {
        if (_hasLoggedExceptions)
        {
            return;
        }

        _hasLoggedExceptions = true;
        if (_options.Credential is null && _options.OpenAcl)
        {
            LogOpenAcl(_logger, KeplerKeys.ZooKeeperOpenAcl.Name);
        }

        if (!_options.RestrictParents)
        {
            LogOpenParents(_logger, KeplerKeys.ZooKeeperRestrictParents.Name);
        }
    }

    private void OnChanged(WatchedEvent change)
    {
        if (change.getPath() is { } path)
        {
            lock (_gate)
            {
                foreach (var observation in _observations.Values)
                {
                    observation.MarkStale(path);
                }

                foreach (var entry in _entries)
                {
                    // Not "|=", which would read first, and could undo what the loop writes in between
                    if (entry.Path == path)
                    {
                        entry.IsUnfinished = true;
                    }
                }
            }
        }
        else
        {
            LogConnection(_logger, change.getState());
        }

        _wake.Release();
    }

    private async Task ApplyAsync(Session session, Publication publication, bool verify)
    {
        Request? request;
        lock (_gate)
        {
            request = publication.Current;
        }

        try
        {
            if (request?.Instance is null)
            {
                await DeleteAsync(session, publication).ConfigureAwait(false);
            }
            else
            {
                await WriteAsync(session, publication, request, verify || publication.IsSuspect).ConfigureAwait(false);
            }

            publication.IsSuspect = false;
        }
        catch (Exception failure)
        {
            publication.IsSuspect = true;
            if (!IsTransient(failure))
            {
                request?.Applied.Fail(failure);
            }

            throw;
        }

        lock (_gate)
        {
            // Otherwise it changed in the meantime, and the next pass applies the change
            if (publication.Current == request)
            {
                if (request is not null)
                {
                    publication.Settle(request);
                }

                if (request?.Instance is null)
                {
                    _publications.Remove(_publications.First(entry => entry.Value == publication).Key);
                }
            }
        }
    }

    /// <param name="verify">Whether to check that nobody has deleted the node.</param>
    private async Task WriteAsync(Session session, Publication publication, Request request, bool verify)
    {
        var content = InstanceNode.Write(request.Instance!);
        await FindUnconfirmedAsync(session, publication).ConfigureAwait(false);
        var differs = !content.AsSpan().SequenceEqual(publication.Content);
        if (verify || differs)
        {
            await CheckOwnerAsync(session, publication).ConfigureAwait(false);
        }

        if (publication.Node is { } path && differs)
        {
            if (!IsCurrent(publication, request))
            {
                return;
            }

            try
            {
                // Unknown until the reply arrives
                publication.Content = null;
                await Call(session.Client.setDataAsync(path, content)).ConfigureAwait(false);
                publication.Content = content;
            }
            catch (KeeperException.NoNodeException)
            {
                publication.Forget();
            }
        }

        if (publication.Node is null)
        {
            await CreateParentsAsync(session, publication.ServicePath).ConfigureAwait(false);
            if (!IsCurrent(publication, request))
            {
                return;
            }

            publication.Unconfirmed = true;
            try
            {
                publication.Node = await Call(session.Client.createAsync(publication.ServicePath + "/", content, _ownAcl, CreateMode.EPHEMERAL_SEQUENTIAL)).ConfigureAwait(false);
                publication.Content = content;
                publication.Unconfirmed = false;
                LogPublished(_logger, publication.Node);
            }
            catch (KeeperException failure) when (!IsTransient(failure))
            {
                publication.Unconfirmed = false;
                throw;
            }
        }
    }

    /// <summary>False if its caller has given up or wants something else by now. The next pass sees to that.</summary>
    private bool IsCurrent(Publication publication, Request request)
    {
        lock (_gate)
        {
            return publication.Current == request;
        }
    }

    /// <summary>
    /// Forgets a node that is gone, or that is not ours. If somebody deleted its parent too, ZooKeeper starts numbering again
    /// and gives our node's name to another.
    /// </summary>
    private async Task CheckOwnerAsync(Session session, Publication publication)
    {
        if (publication.Node is { } path && (await Call(session.Client.existsAsync(path)).ConfigureAwait(false))?.getEphemeralOwner() != session.Client.getSessionId())
        {
            publication.Forget();
        }
    }

    private async Task DeleteAsync(Session session, Publication publication)
    {
        await FindUnconfirmedAsync(session, publication).ConfigureAwait(false);
        await CheckOwnerAsync(session, publication).ConfigureAwait(false);
        if (publication.Node is not { } path)
        {
            return;
        }

        try
        {
            await Call(session.Client.deleteAsync(path)).ConfigureAwait(false);
        }
        catch (KeeperException.NoNodeException)
        {
            // Already gone
        }

        publication.Forget();
        LogWithdrawn(_logger, path);
    }

    /// <summary>
    /// If the connection broke while a node was being created, it may exist. Creating another would announce the instance twice,
    /// and only one of the two would ever be withdrawn.
    /// </summary>
    private async Task FindUnconfirmedAsync(Session session, Publication publication)
    {
        if (!publication.Unconfirmed)
        {
            return;
        }

        try
        {
            // The server that answers now may not have heard yet what the other one did
            await Call(session.Client.sync(publication.ServicePath)).ConfigureAwait(false);
            foreach (var name in (await Call(session.Client.getChildrenAsync(publication.ServicePath)).ConfigureAwait(false)).Children)
            {
                var path = $"{publication.ServicePath}/{name}";
                if (await Existing(Call(session.Client.getDataAsync(path))).ConfigureAwait(false) is { } node && node.Stat.getEphemeralOwner() == session.Client.getSessionId())
                {
                    (publication.Node, publication.Content) = (path, node.Data);
                    break;
                }
            }
        }
        catch (KeeperException.NoNodeException)
        {
            // Not even the parent exists
        }

        publication.Unconfirmed = false;
    }

    /// <summary>Creates the path, except for what exists.</summary>
    private async Task CreateParentsAsync(Session session, string path)
    {
        LogExceptions();
        var parent = "";
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            parent += $"/{name}";
            if (await Call(session.Client.existsAsync(parent)).ConfigureAwait(false) is not null)
            {
                continue;
            }

            try
            {
                await Call(session.Client.createAsync(parent, [], _parentAcl, CreateMode.PERSISTENT)).ConfigureAwait(false);
            }
            catch (KeeperException.NodeExistsException)
            {
                // Another node was faster
            }
            catch (KeeperException.NoNodeException missing) when (parent == $"/{name}")
            {
                throw new InvalidOperationException($"The path at the end of '{KeplerKeys.ZooKeeperHosts.Name}' does not exist in ZooKeeper", missing);
            }
        }
    }

    private async Task ReportAsync(Session session, Observation observation, bool everything)
    {
        Staleness stale;
        lock (_gate)
        {
            stale = observation.TakeStale(everything);
        }

        if (stale.IsNone)
        {
            return;
        }

        try
        {
            await ReadAsync(session, observation, stale).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                observation.MarkAllStale();
            }

            if (!IsTransient(failure))
            {
                observation.Reported.Fail(failure);
            }

            throw;
        }

        // Nodes are in the order of their creation. An instance that is there twice, such as after a reconnection, counts once
        var instances = observation.Nodes.OrderBy(node => node.Key, StringComparer.Ordinal).Select(node => node.Value.Instance).OfType<Instance>()
            .Reverse().DistinctBy(instance => instance.Id).Reverse().ToArray();
        if (observation.Last is null || !observation.Last.SequenceEqual(instances))
        {
            observation.Last = instances;
            lock (_gate)
            {
                if (_observations.GetValueOrDefault(observation.Service) != observation)
                {
                    // Its caller has given up
                    return;
                }
            }

            try
            {
                observation.Observer(instances);
            }
            catch (Exception failure)
            {
                LogObserverFailure(_logger, failure, observation.Service);
            }
        }

        observation.Reported.Succeed();
    }

    private async Task ReadAsync(Session session, Observation observation, Staleness stale)
    {
        if (stale.List)
        {
            var names = await ChildrenAsync(session, observation.ServicePath).ConfigureAwait(false);
            foreach (var gone in observation.Nodes.Keys.Except(names).ToList())
            {
                observation.Nodes.Remove(gone);
            }

            stale.Nodes.UnionWith(stale.EveryNode ? names : names.Except(observation.Nodes.Keys));
        }

        var nodes = await Task.WhenAll(stale.Nodes.Select(async name =>
            (Name: name, Node: await ReadNodeAsync(session, observation, name).ConfigureAwait(false)))).ConfigureAwait(false);
        foreach (var (name, node) in nodes)
        {
            if (node is null)
            {
                observation.Nodes.Remove(name);
            }
            else
            {
                observation.Nodes[name] = node;
            }
        }
    }

    /// <summary>The names of the nodes below a path, now and with a watch for changes. The path does not need to exist yet.</summary>
    private async Task<List<string>> ChildrenAsync(Session session, string path)
    {
        while (true)
        {
            try
            {
                return (await Call(session.Client.getChildrenAsync(path, session)).ConfigureAwait(false)).Children;
            }
            catch (KeeperException.NoNodeException)
            {
                if (await Call(session.Client.existsAsync(path, session)).ConfigureAwait(false) is null)
                {
                    return [];
                }
            }
        }
    }

    /// <summary>Reads one node and watches it. Null if it is gone. A node that cannot be used affects only itself.</summary>
    private async Task<Node?> ReadNodeAsync(Session session, Observation observation, string name)
    {
        var path = $"{observation.ServicePath}/{name}";
        var known = observation.Nodes.GetValueOrDefault(name);
        string problem;
        long version;
        try
        {
            if (await Existing(Call(session.Client.getDataAsync(path, session))).ConfigureAwait(false) is not { } read)
            {
                return null;
            }

            version = read.Stat.getMzxid();
            if (known?.Version == version)
            {
                return known;
            }

            // A service without a version has its instances next to the directories of its other versions
            return new Node(version, read.Data is { Length: > 0 } content ? InstanceNode.Read(content, observation.Service) : null);
        }
        catch (PayloadException failure)
        {
            (problem, version) = (failure.Message, VersionOfInvalid);
        }
        catch (KeeperException.NoAuthException)
        {
            (problem, version) = ("This node may not read it", VersionOfInvalid);
        }

        // Counted and logged once, not at every refresh
        if (known?.Version != version)
        {
            InvalidNodes.Add(1);
            LogInvalidNode(_logger, path, problem);
        }

        return new Node(version, null);
    }

    private static async Task<DataResult?> Existing(Task<DataResult> read)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (KeeperException.NoNodeException)
        {
            return null;
        }
    }

    /// <summary>Waits for ZooKeeper, but not when the registry is being disposed.</summary>
    private async Task<T> Call<T>(Task<T> call)
    {
        var reply = await call.WaitAsync(_stopping.Token).ConfigureAwait(false);
        _session!.WasUseful = true;
        return reply;
    }

    private Task Call(Task call) => call.WaitAsync(_stopping.Token);

    /// <summary>Whether the same request can succeed later without anyone changing anything.</summary>
    internal static bool IsTransient(Exception failure) => failure
        is KeeperException.ConnectionLossException or KeeperException.SessionExpiredException or KeeperException.SessionMovedException or KeeperException.OperationTimeoutException
        or OperationCanceledException
        // Somebody has just deleted a parent that did exist
        or KeeperException.NoNodeException;

    /// <summary>Java's path for a service. It leaves out an empty version.</summary>
    private string ServicePath(ServiceKey service)
    {
        var version = service.Catalog.Length > 0 ? $"{service.Version}({service.Catalog})" : service.Version;
        return version.Length > 0 ? $"{_options.Root}/{service.Name}/{version}" : $"{_options.Root}/{service.Name}";
    }
}
