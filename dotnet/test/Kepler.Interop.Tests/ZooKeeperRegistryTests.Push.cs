using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Kepler.ZooKeeper;
using org.apache.zookeeper;
using Client = org.apache.zookeeper.ZooKeeper;

namespace Kepler.Interop.Tests;

// What somebody writes to a node's settings
public sealed partial class ZooKeeperRegistryTests
{
    /// <summary>A node that accepts everything.</summary>
    private sealed class Pushed
    {
        private readonly ConcurrentQueue<IReadOnlyDictionary<string, string>> _all = new();
        private volatile Dictionary<string, string> _settings = new() { ["start"] = "1" };

        public IReadOnlyCollection<IReadOnlyDictionary<string, string>> All => _all;

        public IReadOnlyDictionary<string, string> Settings => _settings;

        public IReadOnlyDictionary<string, string> Take(IReadOnlyDictionary<string, string> pushed)
        {
            _all.Enqueue(pushed);
            return _settings = _settings.Concat(pushed).GroupBy(entry => entry.Key).ToDictionary(same => same.Key, same => same.Last().Value);
        }
    }

    /// <summary>In place: whoever watches the entry sees no deletion, and nothing that arrives in between is lost.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task The_answer_to_a_push_is_what_is_in_force_then()
    {
        await using var registry = Registry();
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();
        var before = (await operators.Client.getDataAsync(ConfigPath)).Stat;

        await PushAsync(operators, ("a", "1"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 2 });
        await PushAsync(operators, ("start", "2"), ("b", "é"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 3 });

        Assert.Equal(new Dictionary<string, string> { ["start"] = "2", ["a"] = "1", ["b"] = "é" }, await SettingsAsync(operators));
        Assert.Equal(2, node.All.Count);
        var after = (await operators.Client.getDataAsync(ConfigPath)).Stat;
        Assert.Equal((before.getCzxid(), before.getVersion() + 4), (after.getCzxid(), after.getVersion()));
    }

    /// <summary>Java loses one of two pushes within a few milliseconds, and nobody learns of it.</summary>
    [Theory, Parity("KP-CFG-04")]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(50)]
    public async Task Of_two_pushes_in_a_row_none_is_lost_without_a_warning(int pause)
    {
        const int Rounds = 25;
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();
        await using var others = await OperatorAsync();

        var (sent, fences) = (0, 0);
        for (var round = 0; round < Rounds; round++)
        {
            try
            {
                var first = PushAsync(operators, ($"{round}.first", "x"));
                if (pause > 0)
                {
                    await first;
                    await Task.Delay(pause, Cancel);
                }

                await Task.WhenAll(first, PushAsync(others, ($"{round}.second", "x")));
                sent += 2;
            }
            // ZooKeeper's client sometimes drops a healthy connection, see docs/dotnet-port/spec.md § Risks. Nobody knows then what has arrived.
            // Once the node has read one more push, it has counted everything before
            catch (KeeperException.ConnectionLossException) when (fences < 5)
            {
                var fence = $"{fences++}.fence";
                await UntilAsync(() => IsSentAsync(fence));
                await UntilAsync(() => Task.FromResult(node.Settings.ContainsKey(fence)));
                sent = node.All.Count + Overwritten();
            }

            await UntilAsync(async () => node.All.Count + Overwritten() is var seen && seen <= sent && seen >= sent - PerhapsOverwritten()
                && await ShownNowAsync() == node.Settings.Count);
        }

        // The last of each pair always arrives
        Assert.InRange(node.All.Count, Rounds, (2 * Rounds) + (5 * fences));
        Assert.Equal(node.All.Count, node.Settings.Count - 1);
        Assert.Equal(node.Settings, await SettingsAsync(others));

        async Task<bool> IsSentAsync(string name)
        {
            try
            {
                await PushAsync(others, (name, "x"));
                return true;
            }
            catch (KeeperException.ConnectionLossException)
            {
                return false;
            }
        }

        async Task<int> ShownNowAsync()
        {
            try
            {
                return (await SettingsAsync(operators)).Count;
            }
            catch (KeeperException.ConnectionLossException)
            {
                return -1;
            }
        }

        // If it is the node that has lost its connection
        int PerhapsOverwritten() => log.Warnings.Count(warning => warning.Contains("may have been overwritten", StringComparison.Ordinal));

        int Overwritten() => log.Warnings.Where(warning => warning.Contains("were overwritten", StringComparison.Ordinal)).Sum(warning => int.Parse(warning.Split(' ')[0], CultureInfo.InvariantCulture));
    }

    /// <summary>As if somebody had taken a push back before the node could read it.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_push_that_was_taken_back_is_not_lost_without_a_warning()
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();
        var before = (await operators.Client.getDataAsync(ConfigPath)).Data;

        // In one step, or the node is faster
        await operators.Client.multiAsync([Op.setData(ConfigPath, BoardEntry.Write(new Dictionary<string, string> { ["a"] = "1" }), -1), Op.setData(ConfigPath, before, -1)]);

        await UntilAsync(() => Task.FromResult(log.Warnings.Any(warning => warning.StartsWith("1 ", StringComparison.Ordinal) && warning.Contains("were overwritten", StringComparison.Ordinal))));
        Assert.Empty(node.All);
    }

    /// <summary>The next version is always the node's, so that a sender can tell an answer from its own words.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_push_that_already_looks_like_the_answer_is_answered_once()
    {
        await using var registry = Registry(refresh: 100);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        await PushAsync(operators, ("start", "2"));
        await UntilAsync(async () => await VersionAsync() == 2);
        await PushAsync(operators, ("start", "2"));
        await UntilAsync(async () => await VersionAsync() == 4);
        await Task.Delay(500, Cancel);

        Assert.Equal(4, await VersionAsync());
        Assert.Equal(node.Settings, await SettingsAsync(operators));

        async Task<int> VersionAsync() => (await operators.Client.getDataAsync(ConfigPath)).Stat.getVersion();
    }

    /// <summary>ZooKeeper takes up to a megabyte, but the node could not show the result, and would not hear of any later push.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_push_that_is_too_large_is_refused_and_the_next_one_is_not()
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        await PushAsync(operators, ("a", new string('x', 600_000)));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 1 } shown && shown.ContainsKey("start"));
        Assert.Empty(node.All);
        Assert.Contains(log.Warnings, warning => warning.Contains("too large", StringComparison.Ordinal));

        await PushAsync(operators, ("a", "1"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 2 });
    }

    /// <summary>A sender would send again what somebody has overwritten, so only the node can tell.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task Senders_do_not_overwrite_each_other()
    {
        const int Senders = 20;
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        var sender = new SettingsSender(Options(oracle.ZooKeeper));

        var results = await Task.WhenAll(Enumerable.Range(0, Senders).Select(index => sender.PushAsync(Status.Sid, new Dictionary<string, string> { [$"{index}"] = "x" }, cancellationToken: Cancel)));

        Assert.All(results, result => Assert.Equal(PushResult.Applied, result));
        Assert.Equal(Senders + 1, node.Settings.Count);
        Assert.DoesNotContain(log.Warnings, warning => warning.Contains("were overwritten", StringComparison.Ordinal));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task What_is_no_map_of_texts_is_replaced_by_what_is_in_force()
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        await operators.Client.setDataAsync(ConfigPath, Encoding.UTF8.GetBytes("a=s3cret"));

        await UntilAsync(async () => (await operators.Client.getDataAsync(ConfigPath)).Data is [(byte)'M', ..]);
        Assert.Equal(node.Settings, await SettingsAsync(operators));
        Assert.Empty(node.All);
        Assert.Contains(log.Warnings, warning => warning.Contains("not a map", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Warnings, warning => warning.Contains("s3cret", StringComparison.Ordinal));
    }

    /// <summary>With the same credential, or else nobody could delete it.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task An_entry_that_somebody_else_has_put_in_the_place_of_a_nodes_own_changes_nothing()
    {
        await using var operators = await OperatorAsync();
        await using var registry = Registry(refresh: 100);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();

        // Java does this to its own entry. In one step, or the node is faster
        await operators.Client.multiAsync([
            Op.delete(ConfigPath, -1),
            Op.create(ConfigPath, BoardEntry.Write(new Dictionary<string, string> { ["a"] = "1" }), ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.EPHEMERAL),
        ]);
        for (var change = 0; change < 5; change++)
        {
            await Task.Delay(100, Cancel);
            await PushAsync(operators, ("a", $"{change}"));
        }

        await Task.Delay(300, Cancel);
        Assert.Empty(node.All);
        Assert.Equal(new Dictionary<string, string> { ["a"] = "4" }, await SettingsAsync(operators));

        await operators.Client.deleteAsync(ConfigPath);
        await ShownAsync();
        Assert.Equal(node.Settings, await SettingsAsync(operators));
    }

    [Fact, Parity("KP-CFG-04", "KP-SEC-04")]
    public async Task Without_a_credential_a_node_accepts_nothing_and_says_why()
    {
        var log = new WarningLog();
        await using var registry = new ZooKeeperRegistry(Options(oracle.ZooKeeper, refresh: 100, settings: [("zkfactory.auth", ""), ("zkfactory.open_acl", "true")]), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();

        await using var anyone = await RawAsync();
        await PushAsync(anyone, ("start", "2"));

        await UntilAsync(async () => (await SettingsAsync(anyone))["start"] == "1");
        Assert.Empty(node.All);
        Assert.Contains(log.Warnings, warning => warning.Contains("com.kepler.zookeeper.zkfactory.auth", StringComparison.Ordinal) && warning.Contains(ConfigPath, StringComparison.Ordinal));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_refresh_finds_a_push_that_a_lost_notification_would_have_told()
    {
        await using var proxy = new BreakableProxy(oracle.ZooKeeper) { LoseEvents = true };
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address, refresh: 200), new WarningLog());
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        await PushAsync(operators, ("a", "1"));

        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 2 });
        Assert.InRange(proxy.LostEvents, 1, int.MaxValue);
    }

    [Fact, Parity("KP-CFG-04", "KP-REG-04")]
    public async Task What_was_pushed_outlasts_the_session()
    {
        await using var registry = Registry();
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();
        await PushAsync(operators, ("a", "1"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 2 });
        var before = await OwnerAsync(ConfigPath);

        await ExpireAsync(registry.Client!);

        await UntilAsync(async () => await OwnerAsync(ConfigPath) is { } owner && owner != before);
        Assert.Equal(node.Settings, await SettingsAsync(operators));
        await PushAsync(operators, ("b", "1"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 3 });
        Assert.Equal(2, node.All.Count);
    }

    /// <summary>The node cannot know whether ZooKeeper has carried out its request, and must not take its own words for a push or a push for its own.</summary>
    [Theory, Parity("KP-CFG-04")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_push_after_a_lost_reply_counts_once(bool isPushed)
    {
        var log = new WarningLog();
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address), log);
        await using var operators = await OperatorAsync();
        var node = new Pushed();
        // The first entry
        proxy.LoseNextEntry("_configs/");
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await BackAsync(("a", "1"));
        Assert.Equal(isPushed ? 1 : 0, node.All.Count);

        // An answer
        proxy.LoseNextUpdate();
        await PushAsync(operators, ("b", "1"));
        await UntilAsync(async () => (await SettingsAsync(operators)).ContainsKey("start"));
        await BackAsync(("c", "1"));

        Assert.Equal(isPushed ? 3 : 1, node.All.Count);
        Assert.Equal(2, proxy.LostReplies);
        // Each push is answered once, although the node has not heard of the first answer to "b"
        Assert.Equal(isPushed ? 6 : 2, (await operators.Client.getDataAsync(ConfigPath)).Stat.getVersion());
        Assert.DoesNotContain(log.Warnings, warning => warning.Contains("were overwritten", StringComparison.Ordinal));
        // Between the push that it answered and the one that it has read there is one more. It cannot know that it was its own answer
        Assert.Equal(isPushed ? 1 : 0, log.Warnings.Count(warning => warning.Contains("may have been overwritten", StringComparison.Ordinal)));

        async Task BackAsync((string, string) push)
        {
            if (isPushed)
            {
                await PushAsync(operators, push);
            }

            var pushes = node.All.Count + (isPushed ? 1 : 0);
            proxy.Down = false;
            // It has settled when a pass has gone through
            await registry.ObserveAsync(new ServiceKey($"a.Any{Guid.NewGuid():N}", "1"), _ => { }, Cancel);
            await UntilAsync(() => Task.FromResult(node.All.Count == pushes));
            await UntilAsync(async () => (await SettingsAsync(operators)).Count == node.Settings.Count);
        }
    }

    /// <summary>The other half of the test above: here ZooKeeper has never heard of the answer.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task An_answer_that_got_lost_is_given_again()
    {
        var log = new WarningLog();
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        await using var registry = new ZooKeeperRegistry(Options(proxy.Address), log);
        var node = new Pushed();
        registry.Show(Status, node.Settings, node.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        proxy.DropNextUpdate();
        await PushAsync(operators, ("start", "2"));
        await UntilAsync(() => Task.FromResult(proxy.Down));
        Assert.Equal(1, await VersionAsync());
        proxy.Down = false;
        await UntilAsync(async () => await VersionAsync() == 2);

        Assert.Single(node.All);
        Assert.Equal(node.Settings, await SettingsAsync(operators));
        Assert.DoesNotContain(log.Warnings, warning => warning.Contains("overwritten", StringComparison.Ordinal));

        async Task<int> VersionAsync() => (await operators.Client.getDataAsync(ConfigPath)).Stat.getVersion();
    }

    /// <summary>For example if the application starts a second node on the same registry.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task What_a_node_shows_itself_is_no_push()
    {
        await using var registry = Registry(refresh: 100);
        var (first, second) = (new Pushed(), new Pushed());
        second.Take(new Dictionary<string, string> { ["second"] = "1" });
        registry.Show(Status, first.Settings, first.Take);
        await ShownAsync();
        await using var operators = await OperatorAsync();

        registry.Show(Status, second.Settings, second.Take);
        await UntilAsync(async () => (await SettingsAsync(operators)).ContainsKey("second"));
        await PushAsync(operators, ("a", "1"));
        await UntilAsync(async () => await SettingsAsync(operators) is { Count: 3 });

        Assert.Equal((0, 2), (first.All.Count, second.All.Count));
    }

    private async Task<RawClient> OperatorAsync()
    {
        var client = await RawAsync();
        client.Client.addAuthInfo("digest", Encoding.UTF8.GetBytes(Credential));
        return client;
    }

    private Task PushAsync(RawClient client, params (string Name, string Value)[] settings) =>
        client.Client.setDataAsync(ConfigPath, BoardEntry.Write(settings.ToDictionary(entry => entry.Name, entry => entry.Value)));

    private async Task<IReadOnlyDictionary<string, string>> SettingsAsync(RawClient client) => BoardEntry.Read((await client.Client.getDataAsync(ConfigPath)).Data);
}
