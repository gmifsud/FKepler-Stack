using System.Diagnostics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hosting;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Transport;
using Kepler.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kepler.Core.Tests;

/// <summary>Calls that go to several nodes, one of which is the caller itself. Nodes as an application builds them.</summary>
public sealed class ClusterNodeTests : IAsyncDisposable
{
    private readonly MemoryTransport _transport = new();
    private readonly InMemoryRegistry.Store _store = new();
    private readonly List<ServiceProvider> _nodes = [];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [KeplerService("a.Own")]
    public interface IOwn
    {
        [KeplerForkJoin(Fork = "number", Join = "sum")]
        Task<int> SquareAsync(int number);
    }

    private sealed class Own : IOwn
    {
        public Task<int> SquareAsync(int number) => Task.FromResult(number * number);
    }

    private sealed class LocalCluster : ICluster
    {
        public Task<IReadOnlyList<string>> SeenAsync(string text) => Task.FromResult<IReadOnlyList<string>>(["local"]);

        public Task TellAsync(string text) => Task.CompletedTask;

        public Task<string> AskAsync(string text) => Task.FromResult("local");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var node in _nodes)
        {
            await node.DisposeAsync();
        }
    }

    /// <summary>With the local short cut, all branches of a broadcast would end in this node.</summary>
    [Theory, Parity("KP-INV-06", "KP-INV-07")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_node_that_provides_the_service_itself_is_one_of_many(string local)
    {
        var other = await StartAsync("other", "b,all", Both);
        var node = await StartAsync("own", "a,all", Both, (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.ForkTags.Name, "b;a;a"));
        await UntilAsync(() => node.GetRequiredService<InstanceTable>().Known is [(_, 2, 2)]);
        var cluster = node.GetRequiredService<ICluster>();

        Assert.Equal(["other saw x", "own saw x", "own saw x"], await cluster.SeenAsync("x"));
        foreach (var tag in (string[])["a", "b", "all"])
        {
            using var context = new CallContext { Tag = tag }.Use();
            await cluster.TellAsync(tag);
        }

        Assert.Equal(["a", "all"], node.GetRequiredService<ClusterService.Memory>().Texts);
        Assert.Equal(["b", "all"], other.GetRequiredService<ClusterService.Memory>().Texts);
    }

    /// <summary>It answers alone, and does not compete with itself.</summary>
    [Theory, Parity("KP-INV-08")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_node_that_provides_the_service_itself_competes_only_over_the_network(string local)
    {
        await StartAsync("other", "", Both);
        var node = await StartAsync("own", "", Both, (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.CompeteEnabled.Name, "true"));
        await UntilAsync(() => node.GetRequiredService<InstanceTable>().Known is [(_, 2, 2)]);

        var started = Stopwatch.StartNew();
        // It is late itself
        Assert.Equal(local == "true" ? "own" : "other", await node.GetRequiredService<ICluster>().AskAsync("own"));

        Assert.Equal(local == "true", started.Elapsed > TimeSpan.FromSeconds(3.9));

        // One that has the short cut, but not the service
        var client = await StartAsync("client", "", kepler => kepler.AddClient<ICluster>(), (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.CompeteEnabled.Name, "true"));
        await UntilAsync(() => client.GetRequiredService<InstanceTable>().Known is [(_, 2, 2)]);
        started.Restart();
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal("other", await client.GetRequiredService<ICluster>().AskAsync("own"));
        }

        Assert.InRange(started.Elapsed.TotalSeconds, 0, 3.9);
    }

    /// <summary>S9a-5 within one node: a branch that never leaves it has run as well.</summary>
    [Theory, Parity("KP-INV-06")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_fallback_answers_only_if_no_branch_can_have_run(string local)
    {
        var node = await StartAsync(
            "own",
            "a",
            kepler => Both(kepler.AddFallback<ICluster, LocalCluster>()),
            (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.ForkTags.Name, "a;zz"), (KeplerKeys.FallbackEnabled.Name, "true"), (KeplerKeys.RetryTime.Name, "200"));
        await UntilAsync(() => node.GetRequiredService<InstanceTable>().Known is [(_, 1, 1)]);

        Assert.Equal(FailureCode.Internal, (await Assert.ThrowsAsync<KeplerException>(() => node.GetRequiredService<ICluster>().SeenAsync("x"))).Code);

        var nobody = await StartAsync(
            "nobody", "", kepler => kepler.AddClient<ICluster>().AddFallback<ICluster, LocalCluster>(), (KeplerKeys.ForkTags.Name, "yy;zz"), (KeplerKeys.FallbackEnabled.Name, "true"), (KeplerKeys.RetryTime.Name, "200"));
        Assert.Equal(["local"], await nobody.GetRequiredService<ICluster>().SeenAsync("x"));
    }

    /// <summary>
    /// S9a-5 at the worst moment: the call fails while its local branch is on the way to the operation, after it has waited for the last time. Then either the
    /// code says that something may have run, or nothing runs.
    /// </summary>
    [Fact, Parity("KP-INV-06")]
    public async Task A_local_branch_does_not_begin_after_the_call_has_said_that_nothing_ran()
    {
        using var moment = new Moment();
        var node = await StartAsync(
            "own",
            "a",
            kepler =>
            {
                kepler.Services.AddSingleton<TimeProvider>(moment).AddSingleton<IRequestValidator>(moment);
                Both(kepler.AddValidation(ValidatedCalls.Served).AddFork("number", (arguments, _, _) => arguments).AddJoin("sum", (left, _) => left));
                kepler.Serve<IOwn, Counted>().AddClient<IOwn>();
            },
            (KeplerKeys.ForkTags.Name, "a;zz"), (KeplerKeys.RetryTime.Name, "500"), (KeplerKeys.RetryInterval.Name, "20"));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => node.GetRequiredService<IOwn>().SquareAsync(2));
        Assert.True(moment.IsHeld);
        moment.Go.Set();
        await Task.Delay(300, Cancel);

        Assert.Equal(failure.Code == FailureCode.Unavailable ? 0 : 1, node.GetRequiredService<ClusterService.Memory>().Texts.Count);
    }

    private sealed class Counted(ClusterService.Memory memory) : IOwn
    {
        public Task<int> SquareAsync(int number)
        {
            memory.Texts.Enqueue("ran");
            return Task.FromResult(number * number);
        }
    }

    /// <summary>Holds the thread of the validator when it next looks at the clock. That is just before the operation would begin.</summary>
    private sealed class Moment : TimeProvider, IRequestValidator, IDisposable
    {
        [ThreadStatic]
        private static bool _isNext;

        public ManualResetEventSlim Go { get; } = new();

        public bool IsHeld { get; private set; }

        public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
        {
            // By then the call waits for the result, so it goes on in this thread
            Thread.Sleep(100);
            _isNext = true;
            return [];
        }

        public override long GetTimestamp()
        {
            if (_isNext)
            {
                _isNext = false;
                IsHeld = true;
                Go.Wait(TimeSpan.FromSeconds(10));
            }

            return base.GetTimestamp();
        }

        public void Dispose() => Go.Dispose();
    }

    [Fact, Parity("KP-INV-06")]
    public async Task An_application_registers_its_own_ways_to_split_and_to_join()
    {
        var node = await StartAsync(
            "own",
            "a",
            kepler => kepler.Serve<IOwn, Own>().AddClient<IOwn>().AddFork("number", (arguments, _, index) => [(int)arguments[0]! + index]).AddJoin("sum", (left, right) => (int)left + (int)right),
            (KeplerKeys.ForkTags.Name, "a;a;a"));

        Assert.Equal(4 + 9 + 16, await node.GetRequiredService<IOwn>().SquareAsync(2));
    }

    [Fact]
    public async Task A_way_that_is_not_there_stops_only_a_node_that_calls_the_operation()
    {
        await StartAsync("provider", "", kepler => kepler.Serve<IOwn, Own>());

        var failure = await Assert.ThrowsAsync<ContractException>(() => StartAsync("client", "", kepler => kepler.AddClient<IOwn>().AddFork("number", (arguments, _, _) => arguments)));

        Assert.Contains("'sum'", Assert.Single(failure.Problems), StringComparison.Ordinal);
    }

    private static void Both(KeplerBuilder kepler) => kepler.Serve<ICluster, ClusterService>().AddClient<ICluster>();

    private async Task<ServiceProvider> StartAsync(string sid, string tag, Action<KeplerBuilder> configure, params (string Key, string Value)[] settings)
    {
        (string Key, string Value)[] all =
        [
            (KeplerKeys.AddressCheck.Name, "false"), (KeplerKeys.HostSid.Name, sid), (KeplerKeys.HostTag.Name, tag),
            (KeplerKeys.ForkJoinEnabled.Name, "true"), (KeplerKeys.BroadcastEnabled.Name, "true"), .. settings,
        ];
        var node = new ServiceCollection().AddLogging().AddSingleton<ClusterService.Memory>()
            .AddSingleton<IServiceRegistry>(new InMemoryRegistry(_store)).AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(all.Select(entry => KeyValuePair.Create(entry.Key, (string?)entry.Value))).Build())
            .AddKepler(configure)
            .BuildServiceProvider();
        _nodes.Add(node);
        var service = (IHostedLifecycleService)node.GetRequiredService<IHostedService>();
        await service.StartAsync(Cancel);
        await service.StartedAsync(Cancel);
        return node;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(5, Cancel);
        }
    }
}
