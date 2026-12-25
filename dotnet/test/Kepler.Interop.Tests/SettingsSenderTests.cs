using System.Text;
using Kepler.Configuration;
using Kepler.ZooKeeper;
using org.apache.zookeeper;
using org.apache.zookeeper.data;

namespace Kepler.Interop.Tests;

/// <summary>The exit tests of slice S6c.</summary>
public sealed class SettingsSenderTests(Oracle oracle)
{
    private const string Credential = "dotnet:secret";
    private const string Timeout = "com.kepler.ack.impl.ackfuture.timeout";
    private const string Sid = "com.kepler.host.impl.serverhost.sid";

    // Enough to connect, even if ZooKeeper's client drops the connection at first and then waits for up to a second
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(4);

    private readonly string _root = $"/send{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Entry => $"{_root}_configs/one";

    [Fact, Parity("KP-CFG-04")]
    public async Task It_says_whether_a_node_has_applied_a_push()
    {
        await using var node = await StartAsync();
        var settings = node.Get<CurrentSettings>();

        Assert.Equal(PushResult.Applied, await PushAsync((Timeout, "1234")));
        Assert.Equal(1234, settings.Now.Get(KeplerKeys.CallTimeout));
        Assert.Equal(PushResult.Refused, await PushAsync((Timeout, "5"), ("com.kepler.host.impl.serverhost.port", "1")));
        Assert.Equal(PushResult.Refused, await PushAsync((Timeout, "abc")));
        Assert.Equal(1234, settings.Now.Get(KeplerKeys.CallTimeout));
        // Again, and as a careless operator writes it. Java's blanks include control characters
        Assert.Equal(PushResult.Applied, await PushAsync(($" {Timeout.ToUpperInvariant()}", " 1234 ")));
        Assert.Equal(PushResult.Applied, await PushAsync(("com.kepler.host.host.tag", "\u00a0blue\u0001")));
        Assert.Equal("\u00a0blue", settings.Now.Get(KeplerKeys.HostTag));
        Assert.Equal(PushResult.Applied, await PushAsync());
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task Ten_senders_at_once_all_succeed()
    {
        await using var node = await StartAsync();
        (string Name, string Value)[] all =
        [
            (Timeout, "11"), ("com.kepler.ack.impl.ackfuture.timeout_propagate", "true"), ("com.kepler.ack.impl.ackfuture.budget", "false"),
            ("com.kepler.invoker.impl.actualinvoker.interval", "12"), ("com.kepler.invoker.impl.actualinvoker.timeout", "13"), ("com.kepler.trace.trace.enabled", "true"),
            ("com.kepler.ack.impl.acktimeoutimpl.demotion", "14"), ("com.kepler.mock.impl.defaultmockercontext.mock", "true"), ("com.kepler.host.host.priority", "15"), ("com.kepler.host.host.tag", "blue"),
        ];

        // Three want the impossible. They must neither take the others with them nor keep each other from hearing the answer
        // They take turns, which needs 4 s, but over 13 s on a busy machine. This is not about how long it takes
        var enough = TimeSpan.FromMinutes(1);
        var results = await Task.WhenAll([.. all.Select(change => PushAsync(isOpen: false, enough, change)), .. Enumerable.Range(0, 3).Select(_ => PushAsync(isOpen: false, enough, ("com.kepler.unknown", "1")))]);

        Assert.Equal([.. all.Select(_ => PushResult.Applied), PushResult.Refused, PushResult.Refused, PushResult.Refused], results);
        var shown = node.Get<CurrentSettings>().Now.Shown();
        Assert.All(all, change => Assert.Equal(change.Value, shown[change.Name]));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task It_changes_a_Java_node_only_if_the_caller_accepts_that_anyone_can()
    {
        await using var node = await oracle.ProviderAsync(_root, (Sid, "one"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => PushAsync((Timeout, "1234")));
        Assert.Equal(PushResult.Applied, await PushAsync(isOpen: true, null, (Timeout, "1234")));
        Assert.Contains($"CONFIG {Timeout}=1234", await oracle.EntriesAsync(_root, "one"));
        // Java never refuses anything
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 5).Select(index => PushAsync(isOpen: true, null, ($"any.{index}", "abc")))), result => Assert.Equal(PushResult.Applied, result));
        Assert.Equal(5, (await oracle.EntriesAsync(_root, "one")).Count(line => line.StartsWith("CONFIG any.", StringComparison.Ordinal)));
    }

    [Fact, Parity("KP-CFG-04", "KP-SEC-04")]
    public async Task A_node_without_a_credential_refuses()
    {
        await using var node = await NodeAsync(("com.kepler.zookeeper.zkcontext.refresh", "200"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => PushAsync((Timeout, "1234")));
        Assert.Equal(PushResult.Refused, await PushAsync(isOpen: true, null, (Timeout, "1234")));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task Without_an_answer_it_says_so()
    {
        Assert.Equal(PushResult.NotConfirmed, await PushAsync(isOpen: false, Short, (Timeout, "1")));
        await using var nobody = await OwnerAsync();
        await ShowAsync(nobody, OwnRights, BoardEntry.Write(new Dictionary<string, string>()));
        Assert.Equal(PushResult.NotConfirmed, await PushAsync(isOpen: false, Short, (Timeout, "1")));
        Assert.True(BoardEntry.IsPush((await nobody.Client.getDataAsync(Entry)).Data));
        Assert.Equal(PushResult.NotConfirmed, await new SettingsSender(ZooKeeperOptions.From(Settings, "127.0.0.1:1")).PushAsync("one", new Dictionary<string, string>(), timeout: Short, cancellationToken: Cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SettingsSender(ZooKeeperOptions.From(Settings, oracle.ZooKeeper)).PushAsync("one", new Dictionary<string, string>(), cancellationToken: new CancellationTokenSource(300).Token));
    }

    /// <summary>Everyone can delete an entry, put another one there that shows what the operator wants to see, and give the operator all rights to it.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_forged_answer_does_not_count()
    {
        await using var attacker = await OwnerAsync(isOwner: false);
        var forged = BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "1234" });
        List<ACL> rights = [new ACL((int)ZooDefs.Perms.ALL, (await RightsOfOwnerAsync()).getId()), new ACL((int)ZooDefs.Perms.READ, ZooDefs.Ids.ANYONE_ID_UNSAFE)];
        await ShowAsync(attacker, rights, forged);

        var push = PushAsync(isOpen: false, Short, (Timeout, "1234"));
        var answered = 0;
        while (!push.IsCompleted)
        {
            if (BoardEntry.IsPush((await attacker.Client.getDataAsync(Entry)).Data))
            {
                await attacker.Client.multiAsync([Op.delete(Entry, -1), Op.create(Entry, forged, rights, CreateMode.EPHEMERAL)]);
                answered++;
            }

            await Task.WhenAny(push, Task.Delay(10, Cancel));
        }

        Assert.Equal(PushResult.NotConfirmed, await push);
        Assert.InRange(answered, 1, int.MaxValue);

        // Open to everyone, or closed to all, after the push has been sent
        foreach (var others in (List<ACL>[])[ZooDefs.Ids.OPEN_ACL_UNSAFE, ZooDefs.Ids.READ_ACL_UNSAFE])
        {
            await attacker.Client.multiAsync([Op.delete(Entry, -1), Op.create(Entry, forged, rights, CreateMode.EPHEMERAL)]);
            push = PushAsync(isOpen: false, Short, (Timeout, "1234"));
            await UntilPushAsync(attacker);
            await attacker.Client.multiAsync([Op.delete(Entry, -1), Op.create(Entry, forged, others, CreateMode.EPHEMERAL)]);
            Assert.Equal(PushResult.NotConfirmed, await push);
        }
    }

    /// <summary>What a tool writes that knows neither versions nor the mark is not the node's answer.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task Somebody_elses_words_are_no_refusal()
    {
        await using var node = await OwnerAsync();
        var old = BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "1" });
        await ShowAsync(node, OwnRights, old);

        var push = PushAsync((Timeout, "2"));
        await UntilPushAsync(node);
        // The tool, and then the node's answer to it
        await node.Client.setDataAsync(Entry, old);
        await Task.Delay(100, Cancel);
        await node.Client.setDataAsync(Entry, old);

        await UntilPushAsync(node);
        await AnswerAsync(node, push, BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "2" }));
        Assert.Equal(PushResult.Applied, await push);
    }

    /// <summary>Java begins to watch its entry only after it has created it, and never looks again by itself.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_push_that_a_Java_node_has_missed_does_not_block_the_next_one()
    {
        await using var node = await OwnerAsync(isOwner: false);
        await ShowAsync(node, ZooDefs.Ids.OPEN_ACL_UNSAFE, BoardEntry.WritePush(new Dictionary<string, string> { ["missed"] = "1", [Timeout] = "1" }));

        var push = PushAsync(isOpen: true, null, (Timeout, "2"));
        await UntilAsync(async () => (await node.Client.getDataAsync(Entry)).Stat.getVersion() == 1);

        // It wakes the node, and loses nothing
        var both = new Dictionary<string, string> { ["missed"] = "1", [Timeout] = "2" };
        Assert.Equal(both, BoardEntry.Read((await node.Client.getDataAsync(Entry)).Data));
        await AnswerAsync(node, push, BoardEntry.Write(both));
        Assert.Equal(PushResult.Applied, await push);
    }

    /// <summary>What was wrong with somebody else's push does not count against this one.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_refusal_of_two_pushes_together_is_not_the_answer()
    {
        await using var node = await OwnerAsync();
        var old = BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "1" });
        await ShowAsync(node, OwnRights, BoardEntry.WritePush(new Dictionary<string, string> { ["bad"] = "1" }));

        var push = PushAsync(isOpen: true, null, (Timeout, "2"));
        await UntilAsync(async () => (await node.Client.getDataAsync(Entry)).Stat.getVersion() == 1);
        await node.Client.setDataAsync(Entry, old);

        await UntilPushAsync(node);
        Assert.Equal(new Dictionary<string, string> { [Timeout] = "2" }, BoardEntry.Read((await node.Client.getDataAsync(Entry)).Data));
        await AnswerAsync(node, push, old);
        Assert.Equal(PushResult.Refused, await push);
    }

    /// <summary>As with a node that finds a push only when it refreshes everything.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_late_refusal_is_an_answer()
    {
        await using var node = await OwnerAsync();
        var old = BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "1" });
        await ShowAsync(node, ZooDefs.Ids.OPEN_ACL_UNSAFE, old);

        var push = PushAsync(isOpen: true, null, (Timeout, "2"));
        // Always too late: only after the sender has written its own push again
        await AnswerAsync(node, push, old, after: 2);

        Assert.Equal(PushResult.Refused, await push);
    }

    /// <summary>With a server that lags behind, what is there can be older than what was pushed last.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task What_is_there_already_is_sent_all_the_same()
    {
        await using var node = await OwnerAsync(isOwner: false);
        await ShowAsync(node, ZooDefs.Ids.OPEN_ACL_UNSAFE, BoardEntry.Write(new Dictionary<string, string> { [Timeout] = "1" }));

        Assert.Equal(PushResult.NotConfirmed, await PushAsync(isOpen: true, Short, (Timeout, "1")));
        Assert.True(BoardEntry.IsPush((await node.Client.getDataAsync(Entry)).Data));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_lost_reply_changes_nothing()
    {
        await using var node = await StartAsync();
        await using var proxy = new BreakableProxy(oracle.ZooKeeper);
        proxy.LoseNextUpdate();

        var push = new SettingsSender(ZooKeeperOptions.From(Settings, proxy.Address)).PushAsync("one", new Dictionary<string, string> { [Timeout] = "1234" }, cancellationToken: Cancel);
        await UntilAsync(() => Task.FromResult(proxy.LostReplies == 1));
        proxy.Down = false;

        Assert.Equal(PushResult.Applied, await push);
        Assert.Equal(1234, node.Get<CurrentSettings>().Now.Get(KeplerKeys.CallTimeout));
    }

    [Fact, Parity("KP-CFG-04", "KP-SEC-04")]
    public async Task It_sends_no_secrets_and_nothing_without_the_right_credential()
    {
        await using var node = await StartAsync();

        foreach (var name in KeplerKeys.All.Where(key => key.IsSecret).SelectMany(key => (string[])[key.Name, $"orders.{key.Name}", $" {key.Name.ToUpperInvariant()}"]))
        {
            var failure = await Assert.ThrowsAsync<ArgumentException>(() => PushAsync((name, "s3cret")));
            Assert.DoesNotContain("s3cret", failure.Message, StringComparison.Ordinal);
        }

        await Assert.ThrowsAsync<ArgumentException>(() => PushAsync(("a", new string('x', 600_000))));
        await Assert.ThrowsAsync<ArgumentException>(() => new SettingsSender(ZooKeeperOptions.From(Settings, oracle.ZooKeeper)).PushAsync("one/two", new Dictionary<string, string>(), cancellationToken: Cancel));
        var other = new SettingsSender(ZooKeeperOptions.From(new Settings([.. Pairs, new("com.kepler.zookeeper.zkfactory.auth", "someone:else")]), oracle.ZooKeeper));
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.PushAsync("one", new Dictionary<string, string> { [Timeout] = "1" }, cancellationToken: Cancel));
        // It could not even tell whose the entry is
        foreach (var (name, value) in ((string, string)[])[("com.kepler.zookeeper.zkfactory.auth", ""), ("com.kepler.zookeeper.zkfactory.scheme", "ip")])
        {
            var unable = new SettingsSender(ZooKeeperOptions.From(new Settings([.. Pairs, new(name, value)]), oracle.ZooKeeper));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => unable.PushAsync("one", new Dictionary<string, string> { [Timeout] = "1" }, cancellationToken: Cancel));
            Assert.Contains("com.kepler.zookeeper.zkfactory.auth", failure.Message, StringComparison.Ordinal);
        }

        await Assert.ThrowsAsync<KeeperException.NoAuthException>(() => other.PushAsync("one", new Dictionary<string, string> { [Timeout] = "1" }, isOpen: true, cancellationToken: Cancel));
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        while (!await condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    private Task UntilPushAsync(RawClient client) => UntilAsync(async () => BoardEntry.IsPush((await client.Client.getDataAsync(Entry)).Data));

    /// <summary>Answers every push until the sender is content. There can be more than one, if a reply to the sender gets lost.</summary>
    /// <param name="after">How often it must have been written.</param>
    private async Task AnswerAsync(RawClient node, Task<PushResult> push, byte[] content, int after = 1)
    {
        var answered = after == 1 ? -1 : 0;
        while (!push.IsCompleted)
        {
            var found = await node.Client.getDataAsync(Entry);
            if (BoardEntry.IsPush(found.Data) && found.Stat.getVersion() >= answered + after)
            {
                answered = (await node.Client.setDataAsync(Entry, content)).getVersion();
            }

            await Task.WhenAny(push, Task.Delay(10, Cancel));
        }
    }

    /// <summary>Stands in for a node.</summary>
    private async Task ShowAsync(RawClient client, List<ACL> rights, byte[] content)
    {
        await client.Client.createAsync($"{_root}_configs", [], ZooDefs.Ids.OPEN_ACL_UNSAFE, CreateMode.PERSISTENT);
        await client.Client.createAsync(Entry, content, rights, CreateMode.EPHEMERAL);
    }

    private static List<ACL> OwnRights => [new ACL((int)ZooDefs.Perms.ALL, ZooDefs.Ids.AUTH_IDS), new ACL((int)ZooDefs.Perms.READ, ZooDefs.Ids.ANYONE_ID_UNSAFE)];

    private IEnumerable<KeyValuePair<string, string>> Pairs => [new("com.kepler.zookeeper.zkcontext.root", _root), new("com.kepler.zookeeper.zkfactory.auth", Credential)];

    private Settings Settings => new(Pairs);

    private Task<Node> StartAsync() => NodeAsync(("com.kepler.zookeeper.zkfactory.auth", Credential));

    private Task<Node> NodeAsync(params (string, string)[] settings) => Node.StartAsync(oracle, _root, kepler => kepler.Serve<IOracleService, OracleService>().AddClient<IOracleService>(),
        [(Sid, "one"), .. settings]);

    private Task<PushResult> PushAsync(params (string Name, string Value)[] changes) => PushAsync(isOpen: false, null, changes);

    private Task<PushResult> PushAsync(bool isOpen, TimeSpan? timeout, params (string Name, string Value)[] changes) =>
        new SettingsSender(ZooKeeperOptions.From(Settings, oracle.ZooKeeper)).PushAsync("one", changes.ToDictionary(change => change.Name, change => change.Value), isOpen, timeout, Cancel);

    private async Task<RawClient> OwnerAsync(bool isOwner = true)
    {
        var client = await RawClient.StartAsync(oracle.ZooKeeper);
        if (isOwner)
        {
            client.Client.addAuthInfo("digest", Encoding.UTF8.GetBytes(Credential));
        }

        return client;
    }

    /// <summary>What ZooKeeper makes of the credential.</summary>
    private async Task<ACL> RightsOfOwnerAsync()
    {
        await using var owner = await OwnerAsync();
        await owner.Client.createAsync($"{_root}-rights", [], OwnRights, CreateMode.EPHEMERAL);
        return (await owner.Client.getACLAsync($"{_root}-rights")).Acls.Single(right => right.getPerms() == (int)ZooDefs.Perms.ALL);
    }
}
