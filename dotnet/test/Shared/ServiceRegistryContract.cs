using Kepler.Registry;

namespace Kepler.Testing;

/// <summary>What every <see cref="IServiceRegistry"/> does. Runs against the fake and against ZooKeeper, so tests that use the fake can trust it.</summary>
public abstract class ServiceRegistryContract
{
    protected static readonly ServiceKey Orders = new("a.Orders", "1.0.0", "blue");

    /// <summary>A new node. All nodes of one test see each other.</summary>
    protected abstract IServiceRegistry Join();

    /// <summary>A node that notices soon what no event tells it.</summary>
    protected virtual IServiceRegistry JoinRefreshing() => Join();

    /// <summary>Who has written both entries of a node on the board, and the status. Null if one is missing. Only for a registry that is an <see cref="INodeBoard"/>.</summary>
    protected virtual Task<(object Owner, byte[] Status)?> EntriesAsync(string sid) => Task.FromResult<(object, byte[])?>(null);

    /// <summary>In Java, a node that restarts with the same sid before its old session has expired stays without entries.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task Entries_belong_to_the_first_node_with_their_name_until_it_leaves()
    {
        await using var second = JoinRefreshing();
        (object Owner, byte[] Status) before;
        await using (var first = Join())
        {
            Show(first, "h1");
            await UntilAsync(async () => await EntriesAsync("s") is not null);
            before = (await EntriesAsync("s"))!.Value;
            Show(second, "h2");
            await Task.Delay(500, Cancel);
            var now = (await EntriesAsync("s"))!.Value;
            Assert.Equal((before.Owner, Convert.ToHexString(before.Status)), (now.Owner, Convert.ToHexString(now.Status)));
        }

        await UntilAsync(async () => await EntriesAsync("s") is { } after && !after.Owner.Equals(before.Owner));
    }

    /// <summary>For example because the application starts another node on the same registry.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task What_a_node_shows_last_replaces_what_it_has_shown_before()
    {
        await using var node = Join();
        Show(node, "h1");
        await UntilAsync(async () => await EntriesAsync("s") is not null);
        var before = await EntriesAsync("s");

        Show(node, "h2");

        await UntilAsync(async () => await EntriesAsync("s") is { } after && !after.Status.SequenceEqual(before!.Value.Status));
        Assert.Equal(before!.Value.Owner, (await EntriesAsync("s"))?.Owner);
    }

    private static void Show(IServiceRegistry node, string host)
    {
        // A registry need not be one
        Assert.SkipUnless(node is INodeBoard, "Nodes are not shown here");
        ((INodeBoard)node).Show(new NodeStatus("s", "1", host, 1, "g", "a", new Dictionary<string, object>()), new Dictionary<string, string>(), pushed => pushed);
    }

    protected static async Task UntilAsync(Func<Task<bool>> condition)
    {
        for (var started = System.Diagnostics.Stopwatch.StartNew(); !await condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 20);
            await Task.Delay(20, Cancel);
        }
    }

    [Fact, Parity("KP-REG-01", "KP-REG-02")]
    public async Task An_instance_reaches_nodes_that_already_observe_and_nodes_that_join_later()
    {
        await using var provider = Join();
        await using var early = Join();
        await using var late = Join();
        var (first, second) = (new Reports(), new Reports());
        var instance = Example("10.0.0.1") with { Tag = "canary", Weight = 7, Location = "rack1", Token = "secret", Application = "shop", Group = "team" };

        await early.ObserveAsync(Orders, first.Add, Cancel);
        Assert.Empty(first.Last);
        await provider.PublishAsync(instance, Cancel);
        await late.ObserveAsync(Orders, second.Add, Cancel);

        Assert.Equal([instance], second.Last);
        await first.UntilAsync(instances => instances.SequenceEqual([instance]));
    }

    [Fact, Parity("KP-REG-01", "KP-REG-02")]
    public async Task Only_the_exact_service_is_reported()
    {
        await using var node = Join();
        var reports = new Reports();
        foreach (var other in (ServiceKey[])[new("a.Orders", "1.0.0"), new("a.Orders", "1.0.1", "blue"), new("a.orders", "1.0.0", "blue"), new("a.Orders", "")])
        {
            await node.PublishAsync(Example("10.0.0.1") with { Service = other }, Cancel);
        }

        await node.ObserveAsync(Orders, reports.Add, Cancel);

        Assert.Empty(reports.Last);
    }

    /// <summary>Its instances are next to the versions of the same service.</summary>
    [Fact, Parity("KP-REG-02")]
    public async Task A_service_without_a_version_is_found_among_versions()
    {
        var plain = Example("10.0.0.1") with { Service = new("a.Orders", "") };
        await using var node = Join();
        var reports = new Reports();
        await node.PublishAsync(Example("10.0.0.2"), Cancel);
        await node.PublishAsync(plain, Cancel);

        await node.ObserveAsync(plain.Service, reports.Add, Cancel);

        Assert.Equal([plain], reports.Last);
    }

    [Fact]
    public async Task Publishing_again_replaces_the_instance()
    {
        await using var provider = Join();
        await using var consumer = Join();
        var reports = new Reports();
        await provider.PublishAsync(Example("10.0.0.1"), Cancel);
        await consumer.ObserveAsync(Orders, reports.Add, Cancel);

        await provider.PublishAsync(Example("10.0.0.1") with { Weight = 0 }, Cancel);

        await reports.UntilAsync(instances => instances is [{ Weight: 0 }]);
        // At no time were there none or two
        Assert.All(reports.All, instances => Assert.Single(instances));
    }

    [Fact, Parity("KP-REG-12")]
    public async Task A_withdrawn_service_disappears_and_the_others_stay()
    {
        var other = new ServiceKey("a.Stock", "1");
        await using var provider = Join();
        await using var consumer = Join();
        var (orders, stock) = (new Reports(), new Reports());
        await provider.PublishAsync(Example("10.0.0.1"), Cancel);
        await provider.PublishAsync(Example("10.0.0.1") with { Service = other }, Cancel);
        await consumer.ObserveAsync(Orders, orders.Add, Cancel);
        await consumer.ObserveAsync(other, stock.Add, Cancel);

        await provider.WithdrawAsync(Orders, Cancel);

        await orders.UntilAsync(instances => instances.Count == 0);
        Assert.Single(stock.Last);
        await provider.WithdrawAsync(Orders, Cancel);
        await provider.PublishAsync(Example("10.0.0.1"), Cancel);
        await orders.UntilAsync(instances => instances.Count == 1);
    }

    [Fact]
    public async Task A_node_that_leaves_takes_its_instances_with_it()
    {
        await using var consumer = Join();
        var reports = new Reports();
        await using (var provider = Join())
        {
            await provider.PublishAsync(Example("10.0.0.1"), Cancel);
            await consumer.ObserveAsync(Orders, reports.Add, Cancel);
        }

        await reports.UntilAsync(instances => instances.Count == 0);
    }

    [Fact]
    public async Task A_service_is_observed_once()
    {
        await using var node = Join();
        await node.ObserveAsync(Orders, _ => { }, Cancel);

        await Assert.ThrowsAsync<InvalidOperationException>(() => node.ObserveAsync(Orders, _ => { }, Cancel));
    }

    protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

    protected static Instance Example(string host) => new(Orders, new InstanceId(host, 9876, "42-a", $"sid-{host}")) { Weight = 5 };
}

/// <summary>Collects what an observer is told.</summary>
public sealed class Reports
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly Lock _gate = new();
    private readonly List<IReadOnlyList<Instance>> _all = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<IReadOnlyList<Instance>> All
    {
        get
        {
            lock (_gate)
            {
                return [.. _all];
            }
        }
    }

    public IReadOnlyList<Instance> Last => All[^1];

    public void Add(IReadOnlyList<Instance> instances)
    {
        lock (_gate)
        {
            _all.Add(instances);
            _changed.TrySetResult();
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Waits until the last report satisfies a condition.</summary>
    public async Task UntilAsync(Func<IReadOnlyList<Instance>, bool> condition)
    {
        using var limit = new CancellationTokenSource(Limit);
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (_all.Count > 0 && condition(_all[^1]))
                {
                    return;
                }

                changed = _changed.Task;
            }

            try
            {
                await changed.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"Not reported within {Limit}. Reports so far:\n{string.Join('\n', All.Select(instances => $"[{string.Join(", ", instances)}]"))}");
            }
        }
    }
}
