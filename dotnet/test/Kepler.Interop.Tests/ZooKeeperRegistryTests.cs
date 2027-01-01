using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.NetworkInformation;
using System.Text;
using Kepler.Configuration;
using Kepler.Registry;
using Kepler.ZooKeeper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using org.apache.zookeeper;
using Client = org.apache.zookeeper.ZooKeeper;

namespace Kepler.Interop.Tests;

/// <summary>The registry against a real ZooKeeper, the version that the Java stack uses.</summary>
public sealed partial class ZooKeeperRegistryTests(Oracle oracle) : ServiceRegistryContract
{
    private const string Credential = "dotnet:secret";

    // A test sees only its own nodes, and notices if anything depends on the default
    private readonly string _root = $"/test{Guid.NewGuid():N}";

    private string OrdersPath => $"{_root}/a.Orders/1.0.0(blue)";

    protected override IServiceRegistry Join() => Registry();

    protected override IServiceRegistry JoinRefreshing() => Registry(refresh: 100);

    protected override async Task<(object Owner, byte[] Status)?> EntriesAsync(string sid)
    {
        await using var client = await RawAsync();
        try
        {
            var status = await client.Client.getDataAsync($"{_root}_status/{sid}");
            return await OwnerAsync($"{_root}_configs/{sid}") == status.Stat.getEphemeralOwner() ? (status.Stat.getEphemeralOwner(), status.Data) : null;
        }
        catch (KeeperException.NoNodeException)
        {
            return null;
        }
    }

    /// <summary>The exit test of slice S2, one way.</summary>
    [Fact, Parity("KP-REG-01", "KP-REG-10")]
    public async Task A_Java_reader_decodes_our_node()
    {
        await using var registry = Registry();
        var instance = Example("10.0.0.1") with { Tag = "canary", Weight = 7, Location = "rack1", Token = "t1", Application = "shop é \U0001F600", Group = "team" };
        await registry.PublishAsync(instance, Cancel);

        var lines = await oracle.NodesAsync(OrdersPath);

        Assert.Equal(["NODE a.Orders|1.0.0|blue|10.0.0.1|9876|42-a|sid-10.0.0.1|canary|7|t1|rack1|shop é \U0001F600|team|1"], lines);
    }

    /// <summary>And the other way.</summary>
    [Fact, Parity("KP-REG-02")]
    public async Task We_find_a_Java_provider_and_notice_when_it_goes()
    {
        await using var registry = Registry();
        var reports = new Reports();
        await registry.ObserveAsync(new ServiceKey("oracle.OracleService", "1.2.3", "cat"), reports.Add, Cancel);

        await using (await oracle.ProviderAsync(_root))
        {
            await reports.UntilAsync(instances => instances.Count == 1);
            var found = reports.Last.Single();
            // On WSL2, the loopback interface has a second address, and Java publishes that one
            Assert.Contains(found.Id.Host, NetworkInterface.GetAllNetworkInterfaces().Where(network => network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                .SelectMany(network => network.GetIPProperties().UnicastAddresses).Select(address => address.Address.ToString()).Append("localhost"));
            Assert.Equal(5, found.Weight);
        }

        // It was killed, so its session has to expire
        await reports.UntilAsync(instances => instances.Count == 0);
    }

    [Fact, Parity("KP-REG-03")]
    public async Task A_garbage_node_affects_only_itself_and_is_counted_once()
    {
        var invalid = 0;
        using var meters = new MeterListener { InstrumentPublished = (instrument, listener) => { if (instrument.Meter.Name == ZooKeeperRegistry.MeterName) { listener.EnableMeasurementEvents(instrument); } } };
        meters.SetMeasurementEventCallback<long>((_, count, _, _) => Interlocked.Add(ref invalid, (int)count));
        meters.Start();
        await using var registry = Registry(refresh: 100);
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        var reports = new Reports();
        await registry.ObserveAsync(Orders, reports.Add, Cancel);

        await using var peer = await RawAsync();
        await peer.Client.createAsync($"{OrdersPath}/", "garbage"u8.ToArray(), ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL);
        await peer.Client.createAsync($"{OrdersPath}/", InstanceNode.Write(Example("10.0.0.2")), ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL);

        await reports.UntilAsync(instances => instances.Count == 2);
        // Several refreshes read the node again
        await Task.Delay(500, Cancel);
        Assert.Equal(["10.0.0.1", "10.0.0.2"], reports.Last.Select(instance => instance.Id.Host));
        Assert.Equal(1, invalid);
    }

    [Fact, Parity("KP-REG-04")]
    public async Task An_expired_session_is_replaced_at_once()
    {
        await using var registry = Registry();
        await using var consumer = Registry();
        var (own, others) = (new Reports(), new Reports());
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await registry.ObserveAsync(Orders, own.Add, Cancel);
        await consumer.ObserveAsync(Orders, others.Add, Cancel);
        var expired = Assert.Single(await ChildrenAsync());

        await ExpireAsync(registry.Client!);

        // Observers cannot tell: one that looks after the replacement sees the same instance as before, and reports nothing
        var started = Stopwatch.StartNew();
        while (await ChildrenAsync() is not [var name] || name == expired)
        {
            // Java waits for three minutes
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(20, Cancel);
        }

        // It still observes, too
        await consumer.PublishAsync(Example("10.0.0.2"), Cancel);
        await own.UntilAsync(instances => instances.Count == 2);
        await others.UntilAsync(instances => instances.Count == 2);
        Assert.Equal(2, (await ChildrenAsync()).Count);
    }

    /// <summary>The nodes of a provider whose old session has not expired yet.</summary>
    [Fact, Parity("KP-REG-02")]
    public async Task An_instance_that_is_there_twice_counts_once_as_it_was_last()
    {
        await using var consumer = Registry();
        var reports = new Reports();
        await consumer.ObserveAsync(Orders, reports.Add, Cancel);
        await using var other = Registry();
        await other.PublishAsync(Example("10.0.0.2"), Cancel);
        await using var peer = await RawAsync();
        foreach (var weight in (int[])[1, 2])
        {
            await peer.Client.createAsync($"{OrdersPath}/", InstanceNode.Write(Example("10.0.0.1") with { Weight = weight }), ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL);
        }

        await reports.UntilAsync(instances => instances is [{ Id.Host: "10.0.0.2" }, { Weight: 2 }]);

        Assert.All(reports.All, instances => Assert.Equal(instances.Count, instances.DistinctBy(instance => instance.Id).Count()));
    }

    [Fact, Parity("KP-REG-05")]
    public async Task What_failed_does_not_happen_later()
    {
        await using var server = new OracleZooKeeper(Oracle.FreePort());
        await using var registry = new ZooKeeperRegistry(Options(server.Address, connectTimeout: 5000), NullLogger<ZooKeeperRegistry>.Instance);
        // The second attempt finds what is left of the first
        await FailsAsync(() => registry.PublishAsync(Example("10.0.0.1"), Soon()));
        await FailsAsync(() => registry.PublishAsync(Example("10.0.0.1"), Soon()));
        var reports = new Reports();

        await server.StartAsync();
        await registry.PublishAsync(Example("10.0.0.3") with { Service = new("a.Stock", "1") }, Cancel);
        await registry.ObserveAsync(Orders, reports.Add, Cancel);

        Assert.Empty(reports.Last);
    }

    [Fact, Parity("KP-REG-05")]
    public async Task A_replacement_that_failed_leaves_the_instance_as_it_was()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address), NullLogger<ZooKeeperRegistry>.Instance);
        await using var consumer = Registry();
        var reports = new Reports();
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await consumer.ObserveAsync(Orders, reports.Add, Cancel);
        proxy.LoseNextUpdate();

        await FailsAsync(() => registry.PublishAsync(Example("10.0.0.1") with { Weight = 0 }, Soon()));
        // ZooKeeper has carried it out
        await reports.UntilAsync(instances => instances is [{ Weight: 0 }]);
        proxy.Down = false;

        await reports.UntilAsync(instances => instances is [{ Weight: 5 }]);
        Assert.Equal(1, proxy.LostReplies);
    }

    [Fact, Parity("KP-REG-05")]
    public async Task A_caller_that_gives_up_does_not_affect_another()
    {
        await using var server = new OracleZooKeeper(Oracle.FreePort());
        await using var registry = new ZooKeeperRegistry(Options(server.Address), NullLogger<ZooKeeperRegistry>.Instance);
        var reports = new Reports();
        var impatient = FailsAsync(() => registry.PublishAsync(Example("10.0.0.1"), Soon()));
        var patient = registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await impatient;
        await FailsAsync(() => registry.PublishAsync(Example("10.0.0.1"), Soon()));

        await server.StartAsync();
        await patient;
        await registry.ObserveAsync(Orders, reports.Add, Cancel);

        Assert.Single(reports.Last);
    }

    /// <summary>ZooKeeper keeps every session until it expires, and Java nodes use the same servers.</summary>
    [Fact, Parity("KP-REG-04")]
    public async Task A_refused_credential_does_not_flood_ZooKeeper_with_sessions()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(
            Options(proxy.Address, startUnconnected: true, settings: [("zkfactory.scheme", "nosuch")]), NullLogger<ZooKeeperRegistry>.Instance);
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);

        await Task.Delay(3000, Cancel);

        // After about 0.1, 0.2, 0.4, 0.8 and 1.6 seconds
        Assert.InRange(proxy.Connections, 2, 8);
    }

    [Fact, Parity("KP-REG-05")]
    public async Task A_node_that_wants_nothing_opens_no_session()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address, settings: [("zkfactory.scheme", "nosuch")]), NullLogger<ZooKeeperRegistry>.Instance);
        await Assert.ThrowsAsync<KeeperException.AuthFailedException>(() => registry.PublishAsync(Example("10.0.0.1"), Cancel));
        await Task.Delay(300, Cancel);
        var before = proxy.Connections;

        await Task.Delay(1500, Cancel);

        Assert.Equal(before, proxy.Connections);
    }

    /// <summary>ZooKeeper starts numbering again when the parent is new, so another node can get the name that ours had.</summary>
    [Fact, Parity("KP-REG-10")]
    public async Task A_node_with_our_name_that_is_not_ours_stays_as_it_is()
    {
        await using var changing = Registry();
        await using var leaving = Registry();
        await using var idle = Registry(refresh: 200);
        await using var peer = await RawAsync();
        var foreign = InstanceNode.Write(Example("10.0.0.9"));
        async Task<string> TakeOverAsync(ServiceKey service, ZooKeeperRegistry registry)
        {
            await registry.PublishAsync(Example("10.0.0.1") with { Service = service }, Cancel);
            var parent = $"{_root}/{service.Name}/{service.Version}";
            var name = (await peer.Client.getChildrenAsync(parent)).Children.Single();
            await peer.Client.deleteAsync($"{parent}/{name}");
            await peer.Client.deleteAsync(parent);
            await peer.Client.createAsync(parent, [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.PERSISTENT);
            var taken = await peer.Client.createAsync($"{parent}/", foreign, ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL);
            Assert.Equal($"{parent}/{name}", taken);
            return taken;
        }

        var (changed, left, idled) = (new ServiceKey("a.Changed", "1"), new ServiceKey("a.Left", "1"), new ServiceKey("a.Idle", "1"));
        string[] taken = [await TakeOverAsync(changed, changing), await TakeOverAsync(left, leaving), await TakeOverAsync(idled, idle)];

        await changing.PublishAsync(Example("10.0.0.1") with { Service = changed, Weight = 1 }, Cancel);
        await leaving.WithdrawAsync(left, Cancel);
        var reports = new Reports();
        await changing.ObserveAsync(idled, reports.Add, Cancel);
        await reports.UntilAsync(instances => instances.Any(instance => instance.Id.Host == "10.0.0.1"));

        foreach (var path in taken)
        {
            Assert.Equal(foreign, (await peer.Client.getDataAsync(path)).Data);
        }
    }

    /// <summary>ADR 0002 § Exceptions to standards.</summary>
    [Fact, Parity("KP-REG-10")]
    public async Task Each_exception_to_the_security_rules_is_logged_when_it_is_used()
    {
        async Task<string[]> WarningsAsync(params (string Key, string Value)[] settings)
        {
            var log = new WarningLog();
            await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, settings: settings), log);
            await registry.PublishAsync(Example("10.0.0.1"), Cancel);
            await registry.PublishAsync(Example("10.0.0.1") with { Token = "t" }, Cancel);
            // It may also have warned about a slow start
            return [.. log.Warnings.Where(warning => warning.StartsWith("Anyone who", StringComparison.Ordinal))];
        }

        Assert.Collection(
            await WarningsAsync(("zkfactory.auth", ""), ("zkfactory.open_acl", "true")),
            warning => Assert.Contains(KeplerKeys.ZooKeeperOpenAcl.Name, warning, StringComparison.Ordinal),
            warning => Assert.Contains(KeplerKeys.ZooKeeperRestrictParents.Name, warning, StringComparison.Ordinal),
            warning => Assert.Contains(KeplerKeys.PublishToken.Name, warning, StringComparison.Ordinal));
        Assert.Contains("token", Assert.Single(await WarningsAsync(("zkcontext.root", $"{_root}/restricted"), ("zkfactory.restrict_parents", "true"))), StringComparison.Ordinal);
    }

    /// <summary>It leaves nothing that anyone could change.</summary>
    [Fact, Parity("KP-REG-10")]
    public async Task A_node_that_only_looks_writes_nothing_and_has_no_exception_to_report()
    {
        var service = new ServiceKey("a.Orders", "1.0.0", "blue");
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, settings: [("zkfactory.auth", "")]), log);

        await registry.ObserveAsync(service, _ => { }, Cancel);
        registry.Show(new NodeStatus("only-looks", "1", "10.0.0.1", 0, "", "", new Dictionary<string, object>()), new Dictionary<string, string>(), pushed => pushed);
        // For that to have an effect, if it had one
        await registry.ObserveAsync(new ServiceKey("a.Other", "1.0.0", ""), _ => { }, Cancel);

        Assert.DoesNotContain(log.Warnings, warning => warning.StartsWith("Anyone who", StringComparison.Ordinal));
        await using var peer = Registry();
        await peer.ObserveAsync(service, _ => { }, Cancel);
        Assert.Null(await peer.Client!.existsAsync(_root));
        Assert.Null(await peer.Client.existsAsync(_root + "_status"));
        Assert.Null(await peer.Client.existsAsync(_root + "_configs"));
    }

    [Fact, Parity("KP-REG-05")]
    public async Task Without_ZooKeeper_a_node_fails_after_the_timeout()
    {
        await using var registry = new ZooKeeperRegistry(Options("127.0.0.1:1", connectTimeout: 500), NullLogger<ZooKeeperRegistry>.Instance);

        await Assert.ThrowsAsync<TimeoutException>(() => registry.PublishAsync(Example("10.0.0.1"), Cancel));
        await Assert.ThrowsAsync<TimeoutException>(() => registry.ObserveAsync(Orders, _ => { }, Cancel));
        // The failed attempt left nothing behind
        await Assert.ThrowsAsync<TimeoutException>(() => registry.ObserveAsync(Orders, _ => { }, Cancel));
    }

    [Fact, Parity("KP-REG-05", "KP-REG-06")]
    public async Task A_node_can_start_before_ZooKeeper_and_outlive_it()
    {
        await using var server = new OracleZooKeeper(Oracle.FreePort());
        await using var registry = new ZooKeeperRegistry(Options(server.Address, startUnconnected: true), NullLogger<ZooKeeperRegistry>.Instance);
        var reports = new Reports();
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await registry.ObserveAsync(Orders, reports.Add, Cancel);
        Assert.Empty(reports.All);

        await server.StartAsync();
        await reports.UntilAsync(instances => instances.Count == 1);

        await server.StopAsync();
        await Task.Delay(1000, Cancel);
        Assert.Single(reports.Last);

        await server.StartAsync();
        await registry.PublishAsync(Example("10.0.0.1") with { Weight = 9 }, Cancel);
        await reports.UntilAsync(instances => instances is [{ Weight: 9 }]);
        // Observing can succeed one attempt before publishing does. After that, nothing may disappear
        Assert.All(reports.All.SkipWhile(instances => instances.Count == 0), instances => Assert.Single(instances));
    }

    [Fact, Parity("KP-REG-07")]
    public async Task Nodes_that_create_the_same_parents_at_once_all_succeed()
    {
        var registries = Enumerable.Range(1, 12).Select(_ => Registry()).ToList();
        try
        {
            await Task.WhenAll(registries.Select((registry, index) => registry.PublishAsync(Example($"10.0.0.{index}"), Cancel)));

            Assert.Equal(12, (await ChildrenAsync()).Count);
        }
        finally
        {
            await Task.WhenAll(registries.Select(registry => registry.DisposeAsync().AsTask()));
        }
    }

    [Fact, Parity("KP-REG-10")]
    public async Task Only_the_owner_can_change_a_node_and_Java_nodes_can_still_join()
    {
        await using var registry = Registry();
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await using var stranger = await RawAsync();
        var path = $"{OrdersPath}/{(await ChildrenAsync()).Single()}";

        await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => stranger.Client.setDataAsync(path, []));
        Assert.NotEmpty((await stranger.Client.getDataAsync(path)).Data);
        await stranger.Client.createAsync($"{OrdersPath}/", InstanceNode.Write(Example("10.0.0.2")), ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL);
    }

    [Fact, Parity("KP-REG-10")]
    public async Task Parents_can_be_restricted_once_no_Java_node_is_left()
    {
        await using var registry = Registry(("zkfactory.restrict_parents", "true"));
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await using var second = Registry(("zkfactory.restrict_parents", "true"));
        await second.PublishAsync(Example("10.0.0.2"), Cancel);
        await using var stranger = await RawAsync();
        var path = $"{OrdersPath}/{(await ChildrenAsync())[0]}";

        await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => stranger.Client.deleteAsync(path));
        await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => stranger.Client.createAsync($"{OrdersPath}/", [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL_SEQUENTIAL));
    }

    [Fact, Parity("KP-REG-10")]
    public async Task Publishing_without_a_credential_needs_a_decision()
    {
        await using var undecided = Registry(("zkfactory.auth", ""));
        await using var open = Registry(("zkfactory.auth", ""), ("zkfactory.open_acl", "true"));
        var reports = new Reports();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => undecided.PublishAsync(Example("10.0.0.1"), Cancel));
        await open.PublishAsync(Example("10.0.0.1"), Cancel);
        await undecided.ObserveAsync(Orders, reports.Add, Cancel);

        Assert.Contains("zkfactory.auth", refused.Message, StringComparison.Ordinal);
        Assert.Single(reports.Last);
    }

    [Fact]
    public async Task A_missing_base_path_is_named()
    {
        await using var registry = new ZooKeeperRegistry(Options($"{oracle.ZooKeeper}/missing"), NullLogger<ZooKeeperRegistry>.Instance);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => registry.PublishAsync(Example("10.0.0.1"), Cancel));

        Assert.Contains("zkfactory.host", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>The caller must learn of a failure that waiting cannot repair.</summary>
    [Fact]
    public async Task A_node_that_may_not_publish_is_told_so()
    {
        await using var owner = Registry(("zkfactory.restrict_parents", "true"));
        await owner.PublishAsync(Example("10.0.0.1"), Cancel);
        await using var stranger = Registry(("zkfactory.auth", "other:secret"));

        await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => stranger.PublishAsync(Example("10.0.0.2"), Cancel));

        Assert.Single(await ChildrenAsync());
    }

    [Fact, Parity("KP-REG-01")]
    public async Task A_creation_whose_reply_was_lost_is_not_repeated()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address), NullLogger<ZooKeeperRegistry>.Instance);
        proxy.LoseNextCreation();

        await registry.PublishAsync(Example("10.0.0.1"), Cancel);

        Assert.Equal(1, proxy.LostReplies);
        Assert.Single(await ChildrenAsync());
        await registry.WithdrawAsync(Orders, Cancel);
        Assert.Empty(await ChildrenAsync());
    }

    [Fact, Parity("KP-REG-02")]
    public async Task A_change_that_could_not_be_read_is_read_later()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var consumer = new ZooKeeperRegistry(Options(proxy.Address), NullLogger<ZooKeeperRegistry>.Instance);
        await using var provider = Registry();
        var reports = new Reports();
        await consumer.ObserveAsync(Orders, reports.Add, Cancel);
        proxy.LoseNextListing();

        await provider.PublishAsync(Example("10.0.0.1"), Cancel);

        await reports.UntilAsync(instances => instances.Count == 1);
        Assert.Equal(1, proxy.LostReplies);
    }

    [Fact]
    public async Task A_deleted_node_is_published_again()
    {
        await using var registry = Registry(refresh: 200);
        var reports = new Reports();
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await registry.ObserveAsync(Orders, reports.Add, Cancel);
        await using var administrator = await RawAsync();

        await administrator.Client.deleteAsync($"{OrdersPath}/{(await ChildrenAsync()).Single()}");

        await reports.UntilAsync(instances => instances.Count == 0);
        await reports.UntilAsync(instances => instances.Count == 1);
    }

    [Fact, Parity("KP-REG-02")]
    public async Task A_refresh_finds_what_a_lost_notification_would_have_told()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper) { LoseEvents = true };
        await using var consumer = new ZooKeeperRegistry(Options(proxy.Address, refresh: 200), NullLogger<ZooKeeperRegistry>.Instance);
        await using var provider = Registry();
        var reports = new Reports();
        await provider.PublishAsync(Example("10.0.0.1"), Cancel);
        await consumer.ObserveAsync(Orders, reports.Add, Cancel);

        await provider.PublishAsync(Example("10.0.0.1") with { Weight = 1 }, Cancel);
        await reports.UntilAsync(instances => instances is [{ Weight: 1 }]);
        await provider.WithdrawAsync(Orders, Cancel);
        await reports.UntilAsync(instances => instances.Count == 0);

        Assert.InRange(proxy.LostEvents, 1, int.MaxValue);
    }

    /// <summary>The exit test of slice S6a.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_Java_reader_decodes_what_a_node_shows()
    {
        await using var registry = Registry();
        registry.Show(Status, new Dictionary<string, string> { ["com.kepler.host.host.name"] = "shop é \U0001F600", ["orders.com.kepler.host.host.tag"] = "" }, pushed => pushed);
        await ShownAsync();

        Assert.Equal(
            ["STATUS sid-1|42-a|10.0.0.1|9876|team|shop é", "FACT app_uptime=5 Long", "FACT system_name=Linux String", "FACT system_processors=4 Integer", "CONFIG com.kepler.host.host.name=shop é \U0001F600", "CONFIG orders.com.kepler.host.host.tag="],
            await oracle.EntriesAsync(_root, "sid-1"));
    }

    [Fact, Parity("KP-OBS-05", "KP-SEC-04")]
    public async Task A_complete_node_shows_itself_without_its_secrets()
    {
        await using var node = await Node.StartAsync(oracle, _root, kepler => kepler.AddClient<IOracleService>(),
            ("com.kepler.host.impl.serverhost.sid", "caller"), ("com.kepler.host.host.name", "shop"), ("com.kepler.host.host.group", "team"), ("com.kepler.zookeeper.zkfactory.auth", Credential), ("com.kepler.token.impl.accesstokencontext.token_profile", "s3cret"));
        await ShownAsync("caller");

        var lines = await oracle.EntriesAsync(_root, "caller");

        Assert.Contains($"CONFIG com.kepler.zookeeper.zkcontext.root={_root}", lines);
        Assert.Contains(lines, line => line.StartsWith("STATUS caller|", StringComparison.Ordinal) && line.EndsWith("|0|team|shop", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("s3cret", StringComparison.Ordinal) || line.Contains(Credential, StringComparison.Ordinal) || line.Contains("zkfactory.auth", StringComparison.Ordinal));
    }

    [Fact, Parity("KP-OBS-05")]
    public async Task What_a_node_shows_returns_with_a_new_session()
    {
        await using var registry = Registry();
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await ShownAsync();
        var expired = await OwnerAsync(ConfigPath);

        await ExpireAsync(registry.Client!);

        await UntilAsync(async () => await OwnerAsync(StatusPath) is { } status && status != expired && await OwnerAsync(ConfigPath) == status);
    }

    /// <summary>In Java, it is gone for good.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task What_a_node_shows_returns_after_somebody_has_deleted_it()
    {
        await using var registry = Registry(refresh: 200);
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await ShownAsync();

        await using var peer = await RawAsync();
        // The parent is open, as Java nodes need it
        await peer.Client.deleteAsync(StatusPath);
        await peer.Client.deleteAsync(ConfigPath);

        await ShownAsync();
    }

    /// <summary>In Java, the new process stays without.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_that_restarts_with_the_same_sid_waits_for_its_old_session_to_end()
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, refresh: 100), log);
        long? old;
        await using (var before = Registry())
        {
            before.Show(Status, new Dictionary<string, string>(), pushed => pushed);
            await ShownAsync();
            old = await OwnerAsync(ConfigPath);

            registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
            await registry.PublishAsync(Example("10.0.0.1"), Cancel);
            await Task.Delay(500, Cancel);

            Assert.Equal((old, old), (await OwnerAsync(StatusPath), await OwnerAsync(ConfigPath)));
        }

        await UntilAsync(async () => await EntriesAsync("sid-1") is { } after && !after.Owner.Equals(old));
        // Once for each, not at every attempt
        Assert.Equal(2, log.Warnings.Count(warning => warning.Contains("another session", StringComparison.Ordinal)));
    }

    /// <summary>Everyone can create an entry, because Java nodes must be able to.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_permanent_entry_in_the_place_of_a_nodes_own_is_reported_and_replaced_once_it_is_gone()
    {
        await using var peer = await RawAsync();
        await peer.Client.createAsync($"{_root}_status", [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.PERSISTENT);
        await peer.Client.createAsync(StatusPath, [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.PERSISTENT);
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, refresh: 100), log);

        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await UntilAsync(async () => await OwnerAsync(ConfigPath) is not null);

        await UntilAsync(() => Task.FromResult(log.Warnings.Any(warning => warning.Contains("permanent", StringComparison.Ordinal))));
        Assert.Empty((await peer.Client.getDataAsync(StatusPath)).Data);
        await peer.Client.deleteAsync(StatusPath);
        await UntilAsync(async () => await OwnerAsync(StatusPath) is > 0 or < 0);
    }

    /// <summary>Services matter more.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_that_may_not_show_itself_still_publishes()
    {
        await using (var other = Registry(("zkfactory.auth", "someone:else"), ("zkfactory.restrict_parents", "true")))
        {
            // Another name, because ZooKeeper can keep an entry until its session expires
            other.Show(Status with { Sid = "other" }, new Dictionary<string, string>(), pushed => pushed);
            await ShownAsync("other");
        }

        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, refresh: 100), log);
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        await Task.Delay(500, Cancel);

        Assert.Single(await ChildrenAsync());
        Assert.Equal((null, null), (await OwnerAsync(StatusPath), await OwnerAsync(ConfigPath)));
        Assert.Equal(2, log.Warnings.Count(warning => warning.Contains(_root, StringComparison.Ordinal)));
        AssertNoRetries(log);
    }

    /// <summary>ZooKeeper would end the connection, again and again, and with it everything else that this node does there.</summary>
    [Theory, Parity("KP-OBS-05")]
    [InlineData("sid-1", 600_000)]
    // The path would lead below another entry
    [InlineData("a/b", 1)]
    [InlineData("..", 1)]
    [InlineData("a\0b", 1)]
    [InlineData("", 1)]
    public async Task What_ZooKeeper_cannot_take_is_not_sent(string sid, int size)
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, refresh: 100), log);
        await registry.PublishAsync(Example("10.0.0.1"), Cancel);
        var session = registry.Client;

        registry.Show(Status with { Sid = sid }, new Dictionary<string, string> { ["x"] = new('x', size) }, pushed => pushed);
        await registry.PublishAsync(Example("10.0.0.1") with { Weight = 1 }, Cancel);
        await UntilAsync(() => Task.FromResult(log.Warnings.Any(warning => warning.Contains($"{_root}_configs/", StringComparison.Ordinal))));
        // Would it be tried again at once?
        await Task.Delay(500, Cancel);

        Assert.Same(session, registry.Client);
        AssertNoRetries(log);
    }

    [Fact, Parity("KP-OBS-05", "KP-REG-10")]
    public async Task Only_the_owner_can_change_what_a_node_shows_and_Java_nodes_can_still_join()
    {
        await using var registry = Registry();
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await ShownAsync();

        await using var peer = await RawAsync();
        foreach (var path in (string[])[StatusPath, ConfigPath])
        {
            await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => peer.Client.setDataAsync(path, []));
            await peer.Client.createAsync($"{path}-java", [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL);
        }
    }

    [Fact, Parity("KP-OBS-05", "KP-REG-10")]
    public async Task Without_a_credential_a_node_shows_nothing()
    {
        await using var registry = Registry(("zkfactory.auth", ""));
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await registry.ObserveAsync(Orders, _ => { }, Cancel);
        // Entries come last in each pass of the registry, and this takes another
        await registry.ObserveAsync(new ServiceKey("a.Other", "1"), _ => { }, Cancel);

        await using var peer = await RawAsync();
        Assert.Null(await peer.Client.existsAsync($"{_root}_status"));
        Assert.Null(await peer.Client.existsAsync($"{_root}_configs"));

        await using var open = Registry(("zkfactory.auth", ""), ("zkfactory.open_acl", "true"));
        open.Show(Status, new Dictionary<string, string>(), pushed => pushed);
        await ShownAsync();
    }

    [Fact, Parity("KP-OBS-05", "KP-CFG-01")]
    public async Task The_paths_are_those_that_Java_is_configured_with()
    {
        await using var registry = Registry(("zkcontext.status", "/s"), ("zkcontext.config", "_c"));
        registry.Show(Status, new Dictionary<string, string>(), pushed => pushed);

        await UntilAsync(async () => await OwnerAsync($"{_root}/s/sid-1") is not null && await OwnerAsync($"{_root}_c/sid-1") is not null);
    }

    private static readonly NodeStatus Status = new("sid-1", "42-a", "10.0.0.1", 9876, "team", "shop é", new Dictionary<string, object> { ["app_uptime"] = 5L, ["system_name"] = "Linux", ["system_processors"] = 4 });

    private string StatusPath => $"{_root}_status/sid-1";

    private string ConfigPath => $"{_root}_configs/sid-1";

    /// <summary>What cannot succeed must not be tried again at once.</summary>
    private static void AssertNoRetries(WarningLog log) =>
        Assert.DoesNotContain(log.Warnings, warning => warning.Contains("Trying again in", StringComparison.Ordinal));

    /// <summary>Waits for both entries. Either can come first, because the connection can break in between.</summary>
    private Task ShownAsync(string sid = "sid-1") => UntilAsync(async () => await EntriesAsync(sid) is not null);

    /// <summary>The session that an entry belongs to. Null if there is no entry.</summary>
    private async Task<long?> OwnerAsync(string path)
    {
        await using var client = await RawAsync();
        return (await client.Client.existsAsync(path))?.getEphemeralOwner();
    }

    private static CancellationToken Soon() => new CancellationTokenSource(TimeSpan.FromMilliseconds(500)).Token;

    private static Task FailsAsync(Func<Task> action) => Assert.ThrowsAnyAsync<OperationCanceledException>(action);

    private ZooKeeperRegistry Registry(params (string Key, string Value)[] settings) =>
        new(Options(oracle.ZooKeeper, settings: settings), NullLogger<ZooKeeperRegistry>.Instance);

    private ZooKeeperRegistry Registry(int refresh) => new(Options(oracle.ZooKeeper, refresh), NullLogger<ZooKeeperRegistry>.Instance);

    /// <param name="refresh">So long by default that only a watch can bring a change.</param>
    private ZooKeeperOptions Options(string hosts, int refresh = 3_600_000, int connectTimeout = 20_000, bool startUnconnected = false, (string Key, string Value)[]? settings = null) =>
        ZooKeeperOptions.From(new Settings(((string Key, string Value)[])
        [
            ("zkfactory.host", hosts), ("zkcontext.root", _root), ("zkfactory.auth", Credential), ("zkfactory.timeout_session", "10000"),
            ("zkfactory.timeout_connect", $"{connectTimeout}"), ("zkcontext.refresh", $"{refresh}"), ("zkfactory.start_unconnected", $"{startUnconnected}"),
            .. settings ?? [],
        ] is var all ? all.Select(entry => KeyValuePair.Create($"com.kepler.zookeeper.{entry.Key}", entry.Value)) : []));

    private async Task<List<string>> ChildrenAsync()
    {
        await using var client = await RawAsync();
        return (await client.Client.getChildrenAsync(OrdersPath)).Children;
    }

    private Task<RawClient> RawAsync(Client? session = null) => RawClient.StartAsync(oracle.ZooKeeper, session);

    /// <summary>Takes over a session and ends it, which is what the server does to one that it no longer hears from.</summary>
    private async Task ExpireAsync(Client session)
    {
        // The client reconnects when its session is taken over. If it is faster than we are, it takes the session back
        while (session.getState() != Client.States.CLOSED)
        {
            await (await RawAsync(session)).DisposeAsync();
            for (var waited = Stopwatch.StartNew(); waited.Elapsed.TotalSeconds < 3 && session.getState() != Client.States.CLOSED;)
            {
                await Task.Delay(20, Cancel);
            }
        }
    }

    private sealed class WarningLog : ILogger<ZooKeeperRegistry>
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Warnings.Enqueue(formatter(state, exception));
            }
        }
    }
}
