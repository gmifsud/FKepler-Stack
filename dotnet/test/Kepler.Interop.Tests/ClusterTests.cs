using System.Diagnostics;
using Kepler.Calls;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Interop.Tests;

/// <summary>Calls that go to several nodes at once, two in Java and two in .NET.</summary>
public sealed class ClusterTests(Oracle oracle)
{
    private const string Sid = "com.kepler.host.impl.serverhost.sid";
    private const string Tag = "com.kepler.host.host.tag";
    private const string Tags = "com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags";

    private readonly string _root = $"/cluster{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>S9a-1 to S9a-4 with real processes.</summary>
    [Fact, Parity("KP-INV-06", "KP-INV-07")]
    public async Task Calls_reach_several_nodes_of_both_kinds()
    {
        // Not at once: of two Java nodes that create the same path together, one can fail to start
        await using var one = await oracle.ServerAsync(_root, [(Sid, "one"), (Tag, "a,all")], "cluster");
        await using var two = await oracle.ServerAsync(_root, [(Sid, "two"), (Tag, "b,all")], "cluster");
        await using var three = await ServeAsync("three", "c,all");
        await using var four = await ServeAsync("four", "");
        await using var client = await ClientAsync("c;a;b");
        await using var other = await ClientAsync("a;zz");
        var cluster = client.Get<ICluster>();
        foreach (var sid in (string[])["one", "two", "three", "four"])
        {
            // Waits until it is connected
            using var context = new CallContext { Instance = sid }.Use();
            Assert.Equal([$"{sid} saw x"], await cluster.SeenAsync("x"));
        }

        Assert.Equal(["three saw x", "one saw x", "two saw x"], await cluster.SeenAsync("x"));

        // Java asks the untagged node then, and returns its data for a tag that it does not have
        var missing = await Assert.ThrowsAsync<KeplerException>(() => other.Get<ICluster>().SeenAsync("x"));
        Assert.Equal(FailureCode.Internal, missing.Code);
        Assert.Contains("'zz'", missing.Message, StringComparison.Ordinal);

        using (new CallContext { Tag = "all" }.Use())
        {
            await cluster.TellAsync("news");
            var failure = await Assert.ThrowsAsync<KeplerException>(() => cluster.TellAsync("two"));
            Assert.Contains("1 of 3", failure.Message, StringComparison.Ordinal);
            Assert.Contains("(INTERNAL)", failure.Message, StringComparison.Ordinal);
        }

        Assert.Equal(
            ((string[])["three", "one", "two"]).SelectMany(sid => (string[])[$"{sid} saw y", $"{sid} was told news", $"{sid} was told two"]),
            await cluster.SeenAsync("y"));
        Assert.Empty(four.Get<ClusterService.Memory>().Texts);

        // Its connection and its entry stay
        await two.SignalAsync("STOP");
        using (new CallContext { Tag = "all", Timeout = TimeSpan.FromSeconds(2) }.Use())
        {
            Assert.Contains("(DEADLINE_EXCEEDED)", (await Assert.ThrowsAsync<KeplerException>(() => cluster.TellAsync("more"))).Message, StringComparison.Ordinal);
        }

        Assert.Equal(["news", "two", "more"], three.Get<ClusterService.Memory>().Texts);
    }

    /// <summary>S9c-1 with real processes.</summary>
    [Theory, Parity("KP-INV-08")]
    [InlineData("one")]
    [InlineData("two")]
    public async Task No_call_waits_for_a_node_that_is_late(string late)
    {
        await using var one = await oracle.ServerAsync(_root, [(Sid, "one")], "cluster");
        await using var two = await ServeAsync("two", "");
        await using var three = await ServeAsync("three", "");
        await using var client = await ClientAsync("");
        var cluster = client.Get<ICluster>();
        foreach (var sid in (string[])["one", "two", "three"])
        {
            using var context = new CallContext { Instance = sid }.Use();
            Assert.Equal(sid, await cluster.AskAsync("x"));
        }

        var started = Stopwatch.StartNew();
        for (var i = 0; i < 15; i++)
        {
            Assert.NotEqual(late, await cluster.AskAsync(late));
        }

        // Alone, two of three calls would do without the late one, and five would take 4 s each
        Assert.InRange(started.ElapsedMilliseconds, 0, 3900);
    }

    private Task<Node> ServeAsync(string sid, string tag) => Node.StartAsync(
        oracle,
        _root,
        kepler =>
        {
            kepler.Services.AddSingleton<ClusterService.Memory>();
            kepler.Serve<ICluster, ClusterService>();
        },
        (Sid, sid),
        (Tag, tag));

    private Task<Node> ClientAsync(string tags) => Node.StartAsync(
        oracle,
        _root,
        kepler => kepler.AddClient<ICluster>(),
        (Tags, tags),
        ("com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived", "true"),
        ("com.kepler.invoker.impl.broadcastinvoker.actived", "true"),
        ("com.kepler.invoker.impl.competeinvoker.actived", "true"));
}
