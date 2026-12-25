using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Hosting;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Serving;
using Kepler.Telemetry;
using Kepler.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>Settings that change while nodes run, from the board to the calls.</summary>
public sealed class PushTests : IAsyncDisposable
{
    private const string Timeout = "com.kepler.ack.impl.ackfuture.timeout";
    private const string Interval = "com.kepler.invoker.impl.actualinvoker.interval";
    private const string RetryTime = "com.kepler.invoker.impl.actualinvoker.timeout";
    private const string FailureLimit = "com.kepler.ack.impl.acktimeoutimpl.demotion";
    private const string LimitEnabled = "com.kepler.invoker.impl.maininvoker.threshold_enabled";
    private const string Limit = "com.kepler.invoker.impl.maininvoker.threshold";
    private const string Fallback = "com.kepler.mock.impl.defaultmockercontext.mock";
    private const string DemoteActive = "com.kepler.invoker.impl.demoteinvoker.actived";
    private const string Demote = "com.kepler.invoker.impl.demoteinvoker.demote";
    private const string RejectActive = "com.kepler.connection.reject.defaultrejectcontext.enabled";
    private const string RejectRule = "com.kepler.connection.reject.defaultrejectcontext.reject";
    private const string RejectService = "com.kepler.connection.reject.servicereject.reject";
    private const string RejectAddress = "com.kepler.connection.reject.addressreject.address";
    private const string Priority = "com.kepler.host.host.priority";
    private const string Tag = "com.kepler.host.host.tag";
    private const string Location = "com.kepler.router.routing.loadbalance.location_priority";
    private const string LocationActive = "com.kepler.router.routing.loadbalance.location_enabled";
    private const string Routing = "com.kepler.host.impl.defaulthostcontext.routing";
    private const string ForJava = "com.kepler.ack.impl.ackfuture.timeout_propagate";
    private const string BudgetKey = "com.kepler.ack.impl.ackfuture.budget";
    private const string Trace = "com.kepler.trace.trace.enabled";
    private const string Profiles = "com.kepler.config.profile.enabled";

    private static readonly ServiceKey Key = new("a.Shop", "1");

    private readonly InMemoryRegistry.Store _store = new();
    private readonly MemoryTransport _transport = new();
    private readonly ConcurrentStack<ServiceProvider> _nodes = new();
    private readonly Till _till = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [KeplerService("a.Shop", Version = "1")]
    public interface IShop
    {
        /// <returns>The sid of the node that answers.</returns>
        Task<string> AskAsync();

        /// <summary>Takes until the test ends it.</summary>
        Task<string> HoldAsync();
    }

    private sealed class Shop(Till till, Exports exports) : IShop
    {
        public Task<string> AskAsync() => Task.FromResult(exports.Sid);

        public async Task<string> HoldAsync()
        {
            till.Deadline = CallContext.Current.Deadline;
            till.Held.Release();
            await till.Open.Task;
            return exports.Sid;
        }
    }

    [KeplerQueue(Max = 1)]
    private sealed class SmallShop(Till till, Exports exports) : IShop
    {
        private readonly Shop _shop = new(till, exports);

        public Task<string> AskAsync() => _shop.AskAsync();

        public Task<string> HoldAsync() => _shop.HoldAsync();
    }

    private sealed class LocalShop : IShop
    {
        public Task<string> AskAsync() => Task.FromResult("fallback");

        public Task<string> HoldAsync() => AskAsync();
    }

    public sealed class Till
    {
        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SemaphoreSlim Held { get; } = new(0);

        /// <summary>What the last call knew of its caller's patience.</summary>
        internal Deadline? Deadline { get; set; }
    }

    public async ValueTask DisposeAsync()
    {
        _till.Open.TrySetResult();
        foreach (var node in _nodes)
        {
            await node.DisposeAsync();
        }
    }

    /// <summary>One case for each setting that can change while a node runs. Each shows the effect before and after the push.</summary>
    private static readonly Dictionary<string, Func<PushTests, Task>> Effects = new()
    {
        [Timeout] = async test =>
        {
            var shop = await test.ShopAndClientAsync();
            var early = shop.HoldAsync();
            test.Push("client", (Timeout, "100"));
            await FailsAsync(FailureCode.DeadlineExceeded, shop.HoldAsync());
            // It began by the old rules
            Assert.False(early.IsCompleted);
        },
        [ForJava] = test => test.HeaderAsync(CallContext.JavaDeadline, before: false, (ForJava, "true"), after: true),
        [BudgetKey] = test => test.HeaderAsync(Budget.Header, before: true, (BudgetKey, "false"), after: false),
        [Trace] = test => test.HeaderAsync(TraceHeaders.StartTime, before: false, (Trace, "true"), after: true),
        [Interval] = async test =>
        {
            var shop = await test.FullShopAndClientAsync((Interval, "60000"), (RetryTime, "60000"));
            _ = shop.AskAsync();
            await Task.Delay(300, Cancel);
            Assert.Equal(1, test._recorder.Requests("askAsync"));
            test.Push("client", (Interval, "10"));
            _ = shop.AskAsync();
            await UntilAsync(() => test._recorder.Requests("askAsync") > 8);
        },
        [RetryTime] = async test =>
        {
            var shop = await test.FullShopAndClientAsync((Interval, "10"), (RetryTime, "60000"));
            var early = shop.AskAsync();
            test.Push("client", (RetryTime, "0"));
            await FailsAsync(FailureCode.ResourceExhausted, shop.AskAsync());
            Assert.False(early.IsCompleted);
        },
        [Routing] = async test =>
        {
            await test.StartAsync("a", kepler => kepler.Serve<IShop, Shop>());
            await test.StartAsync("b", kepler => kepler.Serve<IShop, Shop>());
            var shop = await test.ClientAsync(instances: 2);
            test.Push("client", (Routing, "roundrobin"));
            var answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => shop.AskAsync()));
            // By chance, both together happen twice in a thousand times
            Assert.Equal((50, 50), (answers.Count(sid => sid == "a"), answers.Count(sid => sid == "b")));
            answers = await Task.WhenAll(Enumerable.Range(0, 1000).Select(_ => shop.AskAsync()));
            Assert.Equal(500, answers.Count(sid => sid == "a"));
        },
        [Location] = async test =>
        {
            await test.StartAsync("a", kepler => kepler.Serve<IShop, Shop>(), ("com.kepler.host.host.location", "east"));
            await test.StartAsync("b", kepler => kepler.Serve<IShop, Shop>(), ("com.kepler.host.host.location", "west"));
            var shop = await test.ClientAsync(instances: 2, (LocationActive, "true"));
            Assert.Equal(2, (await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => shop.AskAsync()))).Distinct().Count());
            test.Push("client", ($"{Location}.east", "-5"));
            Assert.Equal(["b"], (await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => shop.AskAsync()))).Distinct());
        },
        [FailureLimit] = async test =>
        {
            var shop = await test.ShopAndClientAsync((Timeout, "300"), (RetryTime, "0"));
            await FailsAsync(FailureCode.DeadlineExceeded, shop.HoldAsync());
            Assert.Equal("shop", await shop.AskAsync());
            test.Push("client", (FailureLimit, "1"));
            await FailsAsync(FailureCode.DeadlineExceeded, shop.HoldAsync());
            await FailsAsync(FailureCode.Unavailable, shop.AskAsync());
        },
        [LimitEnabled] = async test =>
        {
            var shop = await test.ShopAndClientAsync((Limit, "1"));
            _ = shop.HoldAsync();
            Assert.Equal("shop", await shop.AskAsync());
            test.Push("client", (LimitEnabled, "true"));
            _ = shop.HoldAsync();
            await FailsAsync(FailureCode.ResourceExhausted, shop.AskAsync());
        },
        [Limit] = async test =>
        {
            // Calls that began without any limit are not counted
            var shop = await test.ShopAndClientAsync((LimitEnabled, "true"), (Limit, "2"));
            var held = shop.HoldAsync();
            Assert.Equal("shop", await shop.AskAsync());
            test.Push("client", (Limit, "1"));
            await FailsAsync(FailureCode.ResourceExhausted, shop.AskAsync());
            // The call that was there before counts, and it stops counting when it ends
            test._till.Open.SetResult();
            await held;
            Assert.Equal("shop", await shop.AskAsync());
        },
        [Fallback] = async test =>
        {
            var shop = await test.StartAsync("client", kepler => kepler.AddClient<IShop>().AddFallback<IShop, LocalShop>(), (RetryTime, "0"));
            await FailsAsync(FailureCode.Unavailable, shop.GetRequiredService<IShop>().AskAsync());
            test.Push("client", (Fallback, "true"));
            Assert.Equal("fallback", await shop.GetRequiredService<IShop>().AskAsync());
        },
        [Demote] = async test =>
        {
            var shop = await test.ShopAndClientAsync((DemoteActive, "true"));
            Assert.Equal("shop", await shop.AskAsync());
            test.Push("client", (Demote, "true"));
            await FailsAsync(FailureCode.Unavailable, shop.AskAsync());
            test.Push("client", (Demote, "false"));
            Assert.Equal("shop", await shop.AskAsync());
        },
        [RejectRule] = test => test.RejectsAsync((RejectRule, "address"), (RejectRule, "default"), (RejectAddress, "10.0.0.7")),
        [RejectService] = test => test.RejectsAsync((RejectService, "true"), (RejectService, "false"), (RejectRule, "service")),
        [RejectAddress] = async test =>
        {
            // Whoever has no address that can be read is refused by every such rule
            test._transport.Client = "10.0.0.8:5000";
            await test.RejectsAsync((RejectAddress, "10.0.0.8"), (RejectAddress, "10.0.0.7"), (RejectRule, "address"), (RejectAddress, "10.0.0.7"));
            // New connections as well
            test.Push("shop", (RejectAddress, "10.0.0.8"));
            var refuses = test.Node("shop").GetRequiredService<Exports>().RefusesConnection();
            Assert.Equal((true, false), (refuses("10.0.0.8:1"), refuses("10.0.0.7:1")));
            test.Push("shop", (RejectAddress, "10.0.0.7"));
            Assert.Equal((false, true), (refuses("10.0.0.8:1"), refuses("10.0.0.7:1")));
        },
        [Priority] = test => test.RegisteredAsync((Priority, "0"), instance => instance.Weight == 0),
        [Tag] = async test =>
        {
            await test.RegisteredAsync((Tag, "canary"), instance => instance.Tag == "canary");
            // A client gets only those with its own tag
            var shop = await test.ClientAsync(instances: 1, (RetryTime, "0"));
            await FailsAsync(FailureCode.Unavailable, shop.AskAsync());
            test.Push("client", (Tag, "canary"));
            Assert.Equal("shop", await shop.AskAsync());
            Assert.Equal("canary", test._recorder.Last[Tag]);
        },
    };

    public static TheoryData<string> Pushable => [.. Effects.Keys];

    private readonly Recorder _recorder = new();

    [Theory, Parity("KP-CFG-04")]
    [MemberData(nameof(Pushable))]
    public Task A_push_takes_effect_without_a_restart(string setting) => Effects[setting](this);

    /// <summary>For whoever makes a setting pushable.</summary>
    [Fact, Parity("KP-CFG-04")]
    public void Every_setting_that_can_be_pushed_has_a_case_above()
    {
        Assert.Equal(KeplerKeys.Live.Keys.Select(key => key.Name).Order(StringComparer.Ordinal), Effects.Keys.Order(StringComparer.Ordinal));
        Assert.All(KeplerKeys.Live, entry => Assert.False(entry.Key.IsSecret || (entry.Value is { } needed && KeplerKeys.Live.ContainsKey(needed)), entry.Key.Name));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_provider_stops_following_budgets()
    {
        var shop = await ShopAndClientAsync();
        _ = shop.HoldAsync();
        Assert.True(await _till.Held.WaitAsync(TimeSpan.FromSeconds(20), Cancel));
        Assert.NotNull(_till.Deadline);

        Push("shop", (BudgetKey, "false"));

        _ = shop.HoldAsync();
        Assert.True(await _till.Held.WaitAsync(TimeSpan.FromSeconds(20), Cancel));
        Assert.Null(_till.Deadline);
    }

    [Fact, Parity("KP-CFG-04", "KP-CFG-03")]
    public async Task A_push_can_concern_one_profile()
    {
        await StartAsync("shop", kepler => kepler.Serve<IShop, Shop>("shops"), (Profiles, "true"));
        IReadOnlyList<Instance> instances = [];
        await new InMemoryRegistry(_store).ObserveAsync(Key, found => instances = found, Cancel);

        Push("shop", ($"Shops.{Priority}", "3"), (Priority, "4"));

        await UntilAsync(() => instances is [{ Weight: 3 }]);
        Assert.Equal(("3", "4"), (_store.Entries["shop"].Settings[$"shops.{Priority}"], _store.Entries["shop"].Settings[Priority]));
    }

    /// <summary>A push that does nothing, or only half of what it should, must not look like one that worked.</summary>
    [Theory, Parity("KP-CFG-04")]
    // Not while the node runs
    [InlineData("com.kepler.host.impl.serverhost.port", "1")]
    [InlineData("com.kepler.queue.impl.queueexecutorimpl.max", "1")]
    [InlineData(DemoteActive, "true")]
    // Its switch is off
    [InlineData(Demote, "true")]
    [InlineData($"{Location}.east", "1")]
    [InlineData(RejectService, "true")]
    // Unknown
    [InlineData("com.kepler.ack.impl.ackfuture.timeuot", "1")]
    [InlineData("app.setting", "1")]
    [InlineData("", "")]
    // A secret, which would then be there for all to read
    [InlineData("com.kepler.token.impl.accesstokencontext.token_profile", "s3cret")]
    [InlineData("com.kepler.host.host.token", "s3cret")]
    // Not that value
    [InlineData(Timeout, "s3cret")]
    [InlineData(Interval, "0")]
    [InlineData(FailureLimit, "-1")]
    [InlineData(Routing, "s3cret")]
    [InlineData(Priority, "-1")]
    // Nothing has this profile
    [InlineData($"shosp.{Timeout}", "1")]
    [InlineData($"shops.{Interval}", "0")]
    public async Task A_push_with_one_bad_setting_changes_nothing(string name, string value)
    {
        var log = new Log();
        await StartAsync("node", kepler => kepler.Serve<IShop, Shop>("shops").AddClient<IShop>("shops"), log, (Profiles, "true"), (Timeout, "5000"));
        var (before, shown) = (Node("node").GetRequiredService<CurrentSettings>().Now, _store.Entries["node"].Settings);

        // Good ones on both sides
        Push("node", (RetryTime, "7"), (name, value), (Tag, "blue"));

        Assert.Same(before, Node("node").GetRequiredService<CurrentSettings>().Now);
        Assert.Equal(shown, _store.Entries["node"].Settings);
        var warning = Assert.Single(log.Warnings);
        Assert.Contains($"'{name}'".Replace("shops.", "", StringComparison.Ordinal), warning.Replace("shops.", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", warning, StringComparison.Ordinal);
    }

    /// <summary>Only a location makes it one of the settings that a profile can have.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task A_weight_for_all_other_locations_has_no_profile()
    {
        var log = new Log();
        await StartAsync("node", kepler => kepler.AddClient<IShop>("shops"), log, (Profiles, "true"), (LocationActive, "true"));

        Push("node", ($"shops.{Location}", "5"));
        Assert.Contains($"'shops.{Location}'", Assert.Single(log.Warnings), StringComparison.Ordinal);
        Push("node", ($"shops.{Location}.east", "5"), (Location, "5"));

        Assert.Single(log.Warnings);
        Assert.Equal(("5", "5"), (_store.Entries["node"].Settings[$"shops.{Location}.east"], _store.Entries["node"].Settings[Location]));
    }

    [Theory, Parity("KP-CFG-04")]
    [InlineData("false", "5")]
    [InlineData("true", "s3cret")]
    [InlineData("true", "5")]
    public async Task A_name_can_neither_forge_a_line_of_the_log_nor_fill_it(string isActive, string value)
    {
        var log = new Log();
        await StartAsync("node", kepler => kepler.AddClient<IShop>(), log, (LocationActive, isActive));
        var before = log.All.Count;

        Push("node", [.. Enumerable.Range(0, 1000).Select(index => ($"{Location}.x\n{index:0000}{new string('y', 400)}", value))]);

        var lines = log.All.Skip(before).ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.True(!line.Contains('\n', StringComparison.Ordinal) && line.Length < 7000, line));
    }

    /// <summary>What a tool does that reads all, changes one line, and writes all.</summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task What_a_node_shows_can_be_written_back()
    {
        var log = new Log();
        await StartAsync("node", kepler => kepler.AddClient<IShop>(), log, ("com.kepler.host.host.name", "shop"), (Timeout, "5000"), ("com.kepler.host.host.token", "s3cret"));
        var before = Node("node").GetRequiredService<CurrentSettings>().Now;

        Push("node", [.. _store.Entries["node"].Settings.Select(entry => (entry.Key.ToUpperInvariant(), $" {entry.Value} "))]);
        Assert.Same(before, Node("node").GetRequiredService<CurrentSettings>().Now);
        Push("node", [.. _store.Entries["node"].Settings.Select(entry => (entry.Key, entry.Key == Timeout ? "7" : entry.Value))]);

        Assert.Equal((7, "s3cret"), (Node("node").GetRequiredService<CurrentSettings>().Now.Get(KeplerKeys.CallTimeout), Node("node").GetRequiredService<CurrentSettings>().Now.Get(KeplerKeys.HostToken)));
        Assert.Empty(log.Warnings);
    }

    /// <summary>
    /// Pushes are right-biased unions of partial maps, applied if the result is valid. The model below says that again, without the
    /// code under test.
    /// </summary>
    [Fact, Parity("KP-CFG-04")]
    public void Any_sequence_of_pushes_agrees_with_the_model()
    {
        (string Name, string[] Good, string[] Bad)[] all =
        [
            (Timeout, ["1", "", "-1"], ["x", "1.5"]), (Tag, ["", "a", "b c"], []), (LimitEnabled, ["true", "False", ""], ["yes"]), ("p." + Timeout, ["1", "2"], ["x"]),
            ("com.kepler.host.impl.serverhost.port", ["9"], ["8", ""]), ("q." + Timeout, [], ["1"]), ("com.kepler.x", [], ["1"]),
        ];
        var random = new Random(6);
        var settings = new CurrentSettings(new Settings([new(Profiles, "true"), new("com.kepler.host.impl.serverhost.port", "9")]));
        var model = new Dictionary<string, string> { [Profiles] = "true", ["com.kepler.host.impl.serverhost.port"] = "9" };
        var (applied, refused) = (0, 0);
        for (var round = 0; round < 5000; round++)
        {
            var isGood = true;
            var push = new Dictionary<string, string>();
            foreach (var (name, good, bad) in random.GetItems(all, random.Next(4)))
            {
                var takesBad = good.Length == 0 || (bad.Length > 0 && random.Next(8) == 0);
                push[name] = (takesBad ? bad : good)[random.Next(takesBad ? bad.Length : good.Length)];
            }

            isGood = push.All(entry => all.Single(known => known.Name == entry.Key).Good.Contains(entry.Value));
            var before = settings.Now;
            try
            {
                var names = settings.Push(push, ["p"], _ => { });
                Assert.True(isGood);
                Assert.Equal(push.Where(entry => model.GetValueOrDefault(entry.Key) != entry.Value).Select(entry => entry.Key).Order(StringComparer.Ordinal), names);
                foreach (var (name, value) in push)
                {
                    model[name] = value;
                }

                applied++;
                // Idempotent
                var once = settings.Now;
                Assert.Empty(settings.Push(push, ["p"], _ => { }));
                Assert.Same(once, settings.Now);
            }
            catch (InvalidSettingException)
            {
                Assert.False(isGood);
                Assert.Same(before, settings.Now);
                refused++;
            }

            Assert.Equal(model.OrderBy(entry => entry.Key, StringComparer.Ordinal), settings.Now.Shown().OrderBy(entry => entry.Key, StringComparer.Ordinal));
        }

        Assert.All([applied, refused], count => Assert.InRange(count, 1000, 4000));
    }

    /// <summary>
    /// The fallback is decided before the call, and the tag during it. With the first settings a call fails and names the tag "off".
    /// With the second, it falls back. "on" in a failure is one of each.
    /// </summary>
    [Fact, Parity("KP-CFG-04")]
    public async Task No_call_sees_half_a_push()
    {
        var node = await StartAsync("client", kepler => kepler.AddClient<IShop>().AddFallback<IShop, LocalShop>(), (RetryTime, "0"), (Fallback, "false"), (Tag, "off"));
        var (shop, stopped) = (node.GetRequiredService<IShop>(), false);
        var pushes = 0;
        var pushing = Task.Run(() =>
        {
            for (; !Volatile.Read(ref stopped); pushes++)
            {
                Push("client", (Fallback, $"{pushes % 2 == 0}"), (Tag, pushes % 2 == 0 ? "on" : "off"));
            }
        }, Cancel);
        var calls = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            var (fallbacks, failures) = (0, 0);
            for (var started = Stopwatch.StartNew(); started.Elapsed.TotalSeconds < 2 || fallbacks * failures == 0;)
            {
                try
                {
                    Assert.Equal("fallback", await shop.AskAsync());
                    fallbacks++;
                }
                catch (KeplerException failure)
                {
                    Assert.Contains("'off'", failure.Message, StringComparison.Ordinal);
                    failures++;
                }

                Assert.InRange(started.Elapsed.TotalSeconds, 0, 20);
            }
        }, Cancel)).ToList();

        try
        {
            await Task.WhenAll(calls);
        }
        finally
        {
            Volatile.Write(ref stopped, true);
            await pushing;
        }

        Assert.InRange(pushes, 100, int.MaxValue);
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task An_instance_without_answers_stays_suspended_after_a_push()
    {
        var shop = await ShopAndClientAsync((Timeout, "300"), (RetryTime, "0"), (FailureLimit, "1"));
        await FailsAsync(FailureCode.DeadlineExceeded, shop.HoldAsync());

        Push("client", (FailureLimit, "5"), (Tag, "blue"));
        await FailsAsync(FailureCode.Unavailable, shop.AskAsync());

        Push("client", (FailureLimit, ""));
        Assert.Equal("shop", await shop.AskAsync());
    }

    /// <summary>It would come back to a registry that it has left.</summary>
    [Fact, Parity("KP-CFG-04", "KP-SRV-08")]
    public async Task A_push_to_a_node_that_is_leaving_does_not_publish_it_again()
    {
        var node = await StartAsync("shop", kepler => kepler.Serve<IShop, Shop>(), ("com.kepler.main.impl.start.demote_waiting", "0"));
        IReadOnlyList<Instance>? instances = null;
        await new InMemoryRegistry(_store).ObserveAsync(Key, found => instances = found, Cancel);
        Assert.Single(instances!);

        await ((IHostedLifecycleService)node.GetRequiredService<IHostedService>()).StoppingAsync(Cancel);
        Push("shop", (Priority, "9"));
        await Task.Delay(100, Cancel);

        Assert.Empty(instances!);
        Assert.Equal("9", _store.Entries["shop"].Settings[Priority]);
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_push_reaches_a_registry_that_fails_at_first()
    {
        var registry = new Failing(new InMemoryRegistry(_store));
        await StartAsync("shop", kepler => kepler.Serve<IShop, Shop>(), registry, new Log(), ("com.kepler.zookeeper.zkcontext.refresh", "20"));
        IReadOnlyList<Instance> instances = [];
        await new InMemoryRegistry(_store).ObserveAsync(Key, found => instances = found, Cancel);

        registry.Failures = 3;
        Push("shop", (Priority, "9"));

        await UntilAsync(() => instances is [{ Weight: 9 }]);
        Assert.Equal(0, registry.Failures);
    }

    private static async Task FailsAsync(FailureCode code, Task<string> call) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<KeplerException>(() => call.WaitAsync(TimeSpan.FromSeconds(20), Cancel))).Code);

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 20);
            await Task.Delay(10, Cancel);
        }
    }

    private void Push(string sid, params (string Name, string Value)[] settings) => _store.Push(sid, settings.ToDictionary(entry => entry.Name, entry => entry.Value));

    private async Task HeaderAsync(string header, bool before, (string, string) push, bool after)
    {
        var shop = await ShopAndClientAsync();
        await shop.AskAsync();
        Assert.Equal(before, _recorder.Last.ContainsKey(header));
        Push("client", push);
        await shop.AskAsync();
        Assert.Equal(after, _recorder.Last.ContainsKey(header));
    }

    private async Task RejectsAsync((string, string) push, (string, string) back, params (string, string)[] settings)
    {
        var shop = await ShopAndClientAsync([], [(RejectActive, "true"), .. settings]);
        Assert.Equal("shop", await shop.AskAsync());
        Push("shop", push);
        // On the connection that is there already
        await FailsAsync(FailureCode.PermissionDenied, shop.AskAsync());
        Push("shop", back);
        Assert.Equal("shop", await shop.AskAsync());
    }

    private async Task RegisteredAsync((string, string) push, Func<Instance, bool> expected)
    {
        IReadOnlyList<Instance> instances = [];
        await new InMemoryRegistry(_store).ObserveAsync(Key, found => instances = found, Cancel);
        await StartAsync("shop", kepler => kepler.Serve<IShop, Shop>());
        Assert.False(expected(Assert.Single(instances)));
        Push("shop", push);
        await UntilAsync(() => expected(Assert.Single(instances)));
    }

    private Task<IShop> ShopAndClientAsync(params (string, string)[] client) => ShopAndClientAsync(client, []);

    private async Task<IShop> ShopAndClientAsync((string, string)[] client, params (string, string)[] provider)
    {
        await StartAsync("shop", kepler => kepler.Serve<IShop, Shop>(), provider);
        return await ClientAsync(instances: 1, client);
    }

    /// <summary>A shop that refuses every call, because it holds one.</summary>
    private async Task<IShop> FullShopAndClientAsync(params (string, string)[] client)
    {
        await StartAsync("shop", kepler => kepler.Serve<IShop, SmallShop>(), ("com.kepler.queue.impl.queueexecutorimpl.actived", "true"), ("com.kepler.queue.impl.queueexecutorimpl.queue", "0"));
        var shop = await ClientAsync(instances: 1, client);
        _ = shop.HoldAsync();
        Assert.True(await _till.Held.WaitAsync(TimeSpan.FromSeconds(20), Cancel));
        return shop;
    }

    private async Task<IShop> ClientAsync(int instances, params (string, string)[] settings)
    {
        var node = await StartAsync("client", kepler => kepler.AddClient<IShop>(), settings);
        var table = node.GetRequiredService<Kepler.Routing.InstanceTable>();
        await UntilAsync(() => table.Active(Key)?.Count == instances);
        return node.GetRequiredService<IShop>();
    }

    private ServiceProvider Node(string sid) => _nodes.Single(node => node.GetRequiredService<Exports>().Sid == sid);

    private Task<ServiceProvider> StartAsync(string sid, Action<KeplerBuilder> configure, params (string, string)[] settings) => StartAsync(sid, configure, new Log(), settings);

    private Task<ServiceProvider> StartAsync(string sid, Action<KeplerBuilder> configure, Log log, params (string, string)[] settings) => StartAsync(sid, configure, new InMemoryRegistry(_store), log, settings);

    private async Task<ServiceProvider> StartAsync(string sid, Action<KeplerBuilder> configure, IServiceRegistry registry, Log log, params (string Key, string Value)[] settings)
    {
        var node = new ServiceCollection().AddLogging(logging => logging.AddProvider(log)).AddSingleton(registry).AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton(_till)
            .AddSingleton<IPayloadCodec>(provider => new Recording(new HessianCodec(HessianVersion.Hessian1, provider.GetRequiredService<ServiceCatalogue>().Types), _recorder))
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                settings.Append((KeplerKeys.AddressCheck.Name, "false")).Append((KeplerKeys.HostSid.Name, sid)).Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build())
            .AddKepler(configure).BuildServiceProvider();
        _nodes.Push(node);
        var host = (IHostedLifecycleService)node.GetRequiredService<IHostedService>();
        await host.StartingAsync(Cancel);
        await host.StartAsync(Cancel);
        await host.StartedAsync(Cancel);
        return node;
    }

    /// <summary>What clients have sent.</summary>
    private sealed class Recorder
    {
        private readonly ConcurrentQueue<RequestHead> _heads = new();

        public IReadOnlyDictionary<string, string?> Last => _heads.Last().Headers;

        public void Add(RequestHead head) => _heads.Enqueue(head);

        public int Requests(string operation) => _heads.Count(head => head.Operation.Equals(operation, StringComparison.OrdinalIgnoreCase) || $"{head.Operation}Async".Equals(operation, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Recording(IPayloadCodec codec, Recorder recorder) : IPayloadCodec
    {
        public byte SerialId => codec.SerialId;

        public ScannedRequest ScanRequest(ReadOnlyMemory<byte> payload) => codec.ScanRequest(payload);

        public object?[] ReadArguments(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> parameters) => codec.ReadArguments(payload, parameters);

        public void WriteRequest(IBufferWriter<byte> output, RequestHead head, IReadOnlyList<TypeShape> parameters, IReadOnlyList<object?> arguments)
        {
            recorder.Add(head);
            codec.WriteRequest(output, head, parameters, arguments);
        }

        public ReplyHead ScanReply(ReadOnlyMemory<byte> payload) => codec.ScanReply(payload);

        public object? ReadResult(ReadOnlyMemory<byte> payload, TypeShape? result) => codec.ReadResult(payload, result);

        public RemoteFailure ReadFailure(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> faults) => codec.ReadFailure(payload, faults);

        public void WriteResult(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, TypeShape? result, object? value) => codec.WriteResult(output, correlation, result, value);

        public void WriteFailure(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, RemoteFailure failure) => codec.WriteFailure(output, correlation, failure);
    }

    private sealed class Failing(InMemoryRegistry registry) : IServiceRegistry, INodeBoard
    {
        public int Failures { get; set; }

        public Task PublishAsync(Instance instance, CancellationToken cancellationToken = default)
        {
            if (Failures > 0)
            {
                Failures--;
                return Task.FromException(new TimeoutException());
            }

            return registry.PublishAsync(instance, cancellationToken);
        }

        public Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default) => registry.WithdrawAsync(service, cancellationToken);

        public Task ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, CancellationToken cancellationToken = default) => registry.ObserveAsync(service, observer, cancellationToken);

        public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush) => registry.Show(status, settings, onPush);

        public ValueTask DisposeAsync() => registry.DisposeAsync();
    }

    /// <summary>Warnings about pushes.</summary>
    private sealed class Log : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public ConcurrentQueue<string> All { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            All.Enqueue(text);
            if (logLevel >= LogLevel.Warning && text.Contains("push", StringComparison.Ordinal))
            {
                Warnings.Enqueue($"{text} {exception}");
            }
        }

        public void Dispose()
        {
        }
    }
}
