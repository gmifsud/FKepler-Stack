using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Telemetry;

namespace Kepler.Core.Tests;

/// <summary>Calls that go to several instances: fork/join over tags, and broadcast. Against providers within the process.</summary>
public sealed class BranchTests : IAsyncDisposable
{
    private const string ForkIsOn = "com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived";
    private const string Tags = "com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags";
    private const string BroadcastIsOn = "com.kepler.invoker.impl.broadcastinvoker.actived";
    private const string CallTimeout = "com.kepler.ack.impl.ackfuture.timeout";
    private const string Demotion = "com.kepler.ack.impl.acktimeoutimpl.demotion";

    private readonly FakeNetwork _network = new();
    private readonly HessianCodec _codec;
    private readonly ServiceCatalogue _catalogue = new([typeof(ICluster)]);
    private readonly ConnectionSettings _connections;
    private readonly InstanceTable _table;
    private readonly Meter _meter = new("test");
    private readonly List<Instance> _instances = [];
    private readonly ConcurrentDictionary<string, FakeProvider> _providers = new();
    private readonly ConcurrentQueue<string> _suspended = new();

    public BranchTests()
    {
        _codec = new HessianCodec(HessianVersion.Hessian1, _catalogue.Types);
        _connections = new ConnectionSettings(_network, _ => _codec, new Backoff(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2)), TimeProvider.System, Random.Shared, new Observer(_suspended));
        _table = new InstanceTable(_connections);
    }

    [KeplerService("a.Cluster", Version = "1")]
    public interface ICluster
    {
        [KeplerForkJoin]
        Task<IReadOnlyList<string>?> ListAsync(string text, CancellationToken cancellationToken = default);

        [KeplerForkJoin]
        Task<IReadOnlyDictionary<string, string>> MapAsync(string text);

        [KeplerForkJoin]
        Task<string[]> ArrayAsync(string text);

        [KeplerForkJoin]
        Task<IReadOnlySet<string>> SetAsync(string text);

        [KeplerForkJoin(Fork = "by-tag", Join = "minus")]
        Task<int> CustomAsync(string text);

        [KeplerBroadcast]
        Task TellAsync(string text, CancellationToken cancellationToken = default);

        [KeplerBroadcast, KeplerOneWay]
        Task HintAsync(string text);

        [KeplerBroadcast, KeplerFault(typeof(FullException))]
        Task StoreAsync(string text);

        Task<string> PlainAsync(string text);
    }

    [KeplerType("a.Full")]
    public sealed class FullException(string? message) : Exception(message);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _table.DisposeAsync();
        _meter.Dispose();
    }

    /// <summary>S9a-1.</summary>
    [Theory, Parity("KP-INV-06")]
    [InlineData(0, 30, 60)]
    [InlineData(60, 30, 0)]
    [InlineData(30, 60, 0)]
    [InlineData(0, 60, 30)]
    [InlineData(30, 0, 60)]
    [InlineData(60, 0, 30)]
    public async Task Results_are_joined_in_the_order_of_the_tags_whatever_the_order_of_arrival(params int[] delays)
    {
        foreach (var (tag, delay) in ((string[])["a", "b", "c"]).Zip(delays))
        {
            Provide(tag, tag, async () => await Task.Delay(delay, Cancel));
        }

        Provide("untagged");
        var client = Client((Tags, "a;b;c"));

        Assert.Equal(["a", "b", "c"], (await client.ListAsync("x", Cancel))!);
        Assert.Equal(["a", "b", "c"], await client.ArrayAsync("x"));
        Assert.Equal(["a", "b", "c"], (await client.SetAsync("x")).Order());
        // The last tag wins
        Assert.Equal(new Dictionary<string, string> { ["a"] = "a", ["b"] = "b", ["c"] = "c", ["same"] = "c" }, await client.MapAsync("x"));
        Assert.Empty(_providers["untagged"].Requests);
        Assert.Equal(["a", "b", "c"], _providers.Values.SelectMany(provider => provider.Requests).Where(request => request.Head.Operation == "list").Select(request => request.Head.Headers["com.kepler.host.host.tag"]!).Order());
    }

    /// <summary>S9a-2. Java asks an untagged instance once for each missing tag, and returns its data as often.</summary>
    [Theory, Parity("KP-INV-06")]
    [InlineData("a;missing")]
    [InlineData("missing;a")]
    public async Task A_tag_that_nobody_has_fails_the_call(string tags)
    {
        Provide("a", "a");
        Provide("untagged");

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((Tags, tags)).ListAsync("x", Cancel));

        Assert.Equal(FailureCode.Internal, failure.Code);
        Assert.Contains("'missing'", failure.Message, StringComparison.Ordinal);
        Assert.Equal(FailureCode.Unavailable, Assert.IsType<KeplerException>(failure.InnerException).Code);
        Assert.Empty(_providers["untagged"].Requests);
    }

    [Fact, Parity("KP-INV-06")]
    public async Task An_entry_can_name_the_untagged_instances_or_alternatives()
    {
        Provide("a", "a");
        Provide("untagged");

        Assert.Equal(["untagged", "a", "a"], (await Client((Tags, "; missing, a ;a;")).ListAsync("x", Cancel))!);
    }

    /// <summary>As in Java, where the default is the tag of the node.</summary>
    [Fact, Parity("KP-INV-06")]
    public async Task Without_tags_it_is_an_ordinary_call()
    {
        Provide("a", "a");
        Provide("untagged");

        Assert.Equal(["untagged"], (await Client().ListAsync("x", Cancel))!);
        Assert.Equal(["a"], (await Client(("com.kepler.host.host.tag", "a")).ListAsync("x", Cancel))!);
    }

    [Fact, Parity("KP-INV-06")]
    public async Task An_application_can_split_the_arguments_and_join_the_results_itself()
    {
        Provide("a", "a");
        Provide("b", "b");

        Assert.Equal(("a0 x".Length * 10) - "b1 xx".Length, await Client(
            [(Tags, "a;b")],
            new ForkJoinStrategies(
                [new("by-tag", (arguments, tag, index) => [$"{tag}{index} {arguments[0]}{(index == 1 ? "x" : "")}"])],
                [new("minus", (left, right) => ((int)left! * 10) - (int)right!)])).CustomAsync("x"));
        Assert.Equal(["a0 x", "b1 xx"], _texts.Order());
    }

    [Fact]
    public async Task A_split_that_loses_an_argument_fails_the_call_before_anything_runs()
    {
        Provide("a", "a");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Client([(Tags, "a")], new ForkJoinStrategies([new("by-tag", (_, _, _) => [])], [new("minus", (left, _) => left)])).CustomAsync("x"));

        Assert.Empty(_providers["a"].Requests);
    }

    [Fact]
    public async Task A_branch_without_a_result_adds_nothing()
    {
        Provide("a", "a", result: _ => null);
        Provide("b", "b");

        Assert.Equal(["b"], (await Client((Tags, "a;b")).ListAsync("x", Cancel))!);
        Assert.Null(await Client((Tags, "a;a")).ListAsync("x", Cancel));
    }

    [Fact, Parity("KP-INV-06")]
    public async Task One_failed_branch_ends_the_call_at_once()
    {
        Provide("a", "a", () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b", "b", () => throw new KeplerException(FailureCode.PermissionDenied, "no"));
        var started = Stopwatch.StartNew();

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((Tags, "a;b")).ListAsync("x", Cancel));

        Assert.Equal(FailureCode.PermissionDenied, failure.Code);
        Assert.InRange(started.ElapsedMilliseconds, 0, 2000);
        Assert.Equal(0, _table.PendingCalls);
    }

    /// <summary>S9a-6. In Java, each branch has a time of its own.</summary>
    [Fact, Parity("KP-INV-06", "KP-INV-07")]
    public async Task One_deadline_covers_everything()
    {
        Provide("a", "a", () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b", "b");
        Provide("c", "", () => Task.Delay(Timeout.Infinite, Cancel));
        var client = Client((Tags, "a;b"), (CallTimeout, "300"));

        foreach (var call in (Func<Task>[])[() => client.ListAsync("x", Cancel), () => client.TellAsync("x", Cancel)])
        {
            var started = Stopwatch.StartNew();
            var failure = await Assert.ThrowsAsync<KeplerException>(call);
            Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
            Assert.Contains("did not finish within 00:00:00.3", failure.Message, StringComparison.Ordinal);
            Assert.InRange(started.ElapsedMilliseconds, 290, 2000);
        }

        Assert.Equal(0, _table.PendingCalls);
        // Each provider knows how long it has
        Assert.All(_providers.Values.SelectMany(provider => provider.Requests), request => Assert.Contains("kepler.budget", request.Head.Headers.Keys));
    }

    /// <summary>The time that a broadcast waits for its first instance counts as well.</summary>
    [Fact, Parity("KP-INV-07")]
    public async Task The_deadline_does_not_begin_again_with_the_first_instance()
    {
        _table.Update(Cluster, []);
        var started = Stopwatch.StartNew();
        var call = Client((CallTimeout, "2000"), ("com.kepler.invoker.impl.actualinvoker.timeout", "5000")).TellAsync("x", Cancel);
        await Task.Delay(1000, Cancel);
        Provide("late", delay: () => Task.Delay(Timeout.Infinite, Cancel));

        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        Assert.InRange(started.ElapsedMilliseconds, 1990, 2900);
    }

    [Fact, Parity("KP-INV-07")]
    public async Task A_broadcast_that_runs_out_of_time_says_so_and_names_who_did()
    {
        Provide("good");
        Provide("slow", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("stuck", delay: () => Task.Delay(Timeout.Infinite, Cancel));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((CallTimeout, "300")).TellAsync("x", Cancel));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
        Assert.Contains("2 of 3 instances: slow:9876 (DEADLINE_EXCEEDED), stuck:9876 (DEADLINE_EXCEEDED)", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Until its old session ends, both entries lead to the same process.</summary>
    [Fact, Parity("KP-INV-07")]
    public async Task A_node_that_is_back_after_a_crash_gets_a_broadcast_once()
    {
        _instances.Add(new Instance(Cluster, new InstanceId("one", 9876, "0", "before")) { Weight = 5 });
        Provide("one");

        await Client().TellAsync("x", Cancel);

        Assert.Single(_providers["one"].Requests);
    }

    [Fact]
    public async Task A_join_that_fails_does_not_look_as_if_nothing_had_run()
    {
        Provide("a", "a");

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client(
            [(Tags, "a;a")],
            new ForkJoinStrategies([new("by-tag", (arguments, _, _) => arguments)], [new("minus", (_, _) => throw new KeplerException(FailureCode.Unavailable, "inside"))])).CustomAsync("x"));

        Assert.Equal(FailureCode.Internal, failure.Code);
    }

    [Fact]
    public async Task No_failure_of_a_branch_is_left_unobserved()
    {
        var unobserved = new ConcurrentQueue<Exception>();
        void Note(object? sender, UnobservedTaskExceptionEventArgs args) => args.Exception.InnerExceptions.OfType<KeplerException>().Where(each => each.Message == "marked").ToList().ForEach(unobserved.Enqueue);
        TaskScheduler.UnobservedTaskException += Note;
        try
        {
            await FailAsync();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Note;
        }

        Assert.Empty(unobserved);

        // Of its own, so that nothing holds the tasks any more
        async Task FailAsync() => await Assert.ThrowsAsync<KeplerException>(() => Client(new Scripted((_, _, _, _) => throw new KeplerException(FailureCode.Internal, "marked")), (Tags, "a;b;c")).ListAsync("x", Cancel));
    }

    [Fact]
    public async Task A_caller_can_cancel()
    {
        Provide("a", "a", () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("c", "", () => Task.Delay(Timeout.Infinite, Cancel));
        var client = Client((Tags, "a;a"));

        foreach (var call in (Func<CancellationToken, Task>[])[token => client.ListAsync("x", token), token => client.TellAsync("x", token)])
        {
            using var stop = new CancellationTokenSource(50);
            Assert.Equal(stop.Token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call(stop.Token))).CancellationToken);
        }

        Assert.Equal(0, _table.PendingCalls);
    }

    /// <summary>S9a-3.</summary>
    [Fact, Parity("KP-INV-07")]
    public async Task A_broadcast_reaches_every_instance_once()
    {
        Provide("one");
        Provide("idle", weight: 0);
        // A configured sid can exist twice
        Provide("two", sid: "one");
        Provide("tagged", "a");

        await Client().TellAsync("x", Cancel);

        Assert.All(["one", "idle", "two"], name => Assert.Single(_providers[name].Requests));
        Assert.Empty(_providers["tagged"].Requests);

        using (new CallContext { Tag = "missing,a" }.Use())
        {
            await Client().TellAsync("x", Cancel);
        }

        Assert.Single(_providers["tagged"].Requests);
        Assert.Single(_providers["one"].Requests);
    }

    [Fact, Parity("KP-INV-07")]
    public async Task A_broadcast_reaches_an_instance_that_gets_no_other_calls_for_now()
    {
        Provide("one");
        var isSlow = true;
        Provide("two", delay: () => isSlow ? Task.Delay(Timeout.Infinite, Cancel) : Task.CompletedTask);
        var client = Client((Demotion, "1"), (CallTimeout, "500"));
        while (_suspended.IsEmpty)
        {
            await ((Task)client.PlainAsync("x")).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        isSlow = false;
        var before = _providers["two"].Requests.Count;
        var started = Stopwatch.StartNew();
        await client.TellAsync("x", Cancel);

        // It would get a trial after one to two seconds
        Assert.InRange(started.ElapsedMilliseconds, 0, 900);
        Assert.Equal(before + 1, _providers["two"].Requests.Count);
    }

    /// <summary>S9a-4.</summary>
    [Fact, Parity("KP-INV-07")]
    public async Task A_broadcast_goes_on_after_a_failure_and_names_who_failed()
    {
        Provide("bad", delay: () => throw new KeplerException(FailureCode.Internal, "broken"));
        Provide("slow", delay: () => Task.Delay(200, Cancel));
        Know("away");

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client().TellAsync("x", Cancel));

        Assert.Equal(FailureCode.Internal, failure.Code);
        Assert.Contains("2 of 3", failure.Message, StringComparison.Ordinal);
        Assert.Contains("bad:9876 (INTERNAL)", failure.Message, StringComparison.Ordinal);
        Assert.Contains("away:9876 (UNAVAILABLE)", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("slow", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, Assert.IsType<AggregateException>(failure.InnerException).InnerExceptions.Count);
        Assert.Single(_providers["slow"].Requests);
        Assert.Single(_providers["bad"].Requests);
    }

    [Fact]
    public async Task A_declared_exception_comes_through()
    {
        Provide("a", delay: () => throw new FullException("a"));
        Provide("b");
        Assert.Equal("a", (await Assert.ThrowsAsync<FullException>(() => Client().StoreAsync("x"))).Message);

        Provide("c", delay: () => throw new FullException("c"));
        var both = await Assert.ThrowsAsync<KeplerException>(() => Client().StoreAsync("x"));
        Assert.Equal(["a", "c"], ((AggregateException)both.InnerException!).InnerExceptions.Select(each => Assert.IsType<FullException>(each).Message).Order());
    }

    [Fact, Parity("KP-INV-07")]
    public async Task A_broadcast_can_be_one_way()
    {
        Provide("a", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b");

        await Client().HintAsync("x").WaitAsync(TimeSpan.FromSeconds(5), Cancel);

        await UntilAsync(() => _providers.Values.All(provider => provider.Requests.Count == 1));
    }

    [Fact]
    public async Task A_broadcast_waits_for_a_first_instance_like_any_call()
    {
        _table.Update(Cluster, []);
        var call = Client(("com.kepler.invoker.impl.actualinvoker.timeout", "5000")).TellAsync("x", Cancel);
        await Task.Delay(100, Cancel);
        Provide("late");
        await call;
        Assert.Single(_providers["late"].Requests);

        _table.Update(Cluster, []);
        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => Client().TellAsync("x", Cancel))).Code);
    }

    /// <summary>The caller has said who may get the call.</summary>
    [Fact]
    public async Task A_call_for_one_instance_goes_nowhere_else()
    {
        Provide("a", "a");
        Provide("b", "b");
        using var context = new CallContext { Instance = "b" }.Use();

        await Client().TellAsync("x", Cancel);
        Assert.Equal(["b"], (await Client((Tags, "a;b")).ListAsync("x", Cancel))!);

        Assert.Empty(_providers["a"].Requests);
    }

    /// <summary>D18. One instance out of several would look like a success.</summary>
    [Theory, Parity("KP-INV-06", "KP-INV-07")]
    [InlineData(ForkIsOn)]
    [InlineData(BroadcastIsOn)]
    public async Task What_is_switched_off_fails_and_says_so(string key)
    {
        Provide("a", "a");
        Provide("b");
        var client = Client((Tags, "a;a"), (key, "false"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => key == ForkIsOn ? client.ListAsync("x", Cancel) : client.TellAsync("x", Cancel));

        Assert.Contains(key, failure.Message, StringComparison.Ordinal);
        Assert.All(_providers.Values, provider => Assert.Empty(provider.Requests));
        Assert.Equal("b", await client.PlainAsync("x"));
    }

    /// <summary>
    /// S9a-5: a code that promises that nothing has run is only right if no provider has got the request. Every combination of ends for
    /// three branches. The tests against providers show that the branches themselves count right.
    /// </summary>
    [Theory, Parity("KP-INV-06", "KP-INV-07")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_code_that_says_that_nothing_has_run_is_right(bool isBroadcast)
    {
        var ends = (End[])[End.Result, End.Refusal, End.Full, End.Failure, End.Silence, End.NeverSent];
        foreach (var (first, second, third) in ends.SelectMany(first => ends.SelectMany(second => ends.Select(third => (first, second, third)))))
        {
            var branches = (End[])[first, second, third];
            var ran = 0;
            var next = new Scripted(async (_, rules, index, cancellationToken) =>
            {
                var end = branches[index];
                if (end is not End.NeverSent)
                {
                    rules.Branch!.Sent();
                    ran += end is End.Refusal or End.Full ? 0 : 1;
                }

                await Task.Yield();
                if (end is End.Refusal or End.Full)
                {
                    rules.Branch!.WasRefused();
                }

                switch (end)
                {
                    case End.Result:
                        return (string[])["x"];
                    case End.Refusal:
                        throw new KeplerException(FailureCode.Unavailable, "no");
                    case End.Full:
                        throw new KeplerException(FailureCode.ResourceExhausted, "full");
                    case End.Failure:
                        throw new KeplerException(FailureCode.Internal, "failed");
                    default:
                        await Task.Delay(isBroadcast ? 20 : Timeout.Infinite, cancellationToken);
                        throw new KeplerException(end == End.NeverSent ? FailureCode.Unavailable : FailureCode.ConnectionLost, "late");
                }
            });
            // Without a failure, silence would last for ever
            if (branches.All(end => end is End.Result) || (!isBroadcast && !branches.Any(end => end is End.Refusal or End.Full or End.Failure)))
            {
                continue;
            }

            for (var index = 0; index < 3; index++)
            {
                _instances.RemoveAll(instance => instance.Id.Host == $"h{index}");
                Know($"h{index}");
            }

            var client = Client(next, (Tags, "0;1;2"));
            var failure = await Assert.ThrowsAsync<KeplerException>(() => isBroadcast ? client.TellAsync("x", Cancel) : client.ListAsync("x", Cancel));

            Assert.True(failure.Code.ProvesNothingRan() == (ran == 0), $"{string.Join(", ", branches)}: {failure.Code}, but {ran} ran");
            Assert.Equal(3, next.Ended);
        }
    }

    private enum End
    {
        Result,

        /// <summary>The provider has it, and says that it did nothing.</summary>
        Refusal,

        /// <summary>The same, because it is busy.</summary>
        Full,
        Failure,

        /// <summary>The provider has it, and does not answer.</summary>
        Silence,

        /// <summary>Still looks for a provider.</summary>
        NeverSent,
    }

    /// <summary>The same with the real client: nobody is there, so a fallback may answer.</summary>
    [Theory, Parity("KP-INV-06", "KP-INV-07")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task If_nobody_is_there_the_code_says_that_nothing_has_run(bool isBroadcast)
    {
        Know("x", "a");
        Know("y", "b");
        Know("z");
        Know("w");
        for (var round = 0; round < 3; round++)
        {
            var client = Client((Tags, "a;b;c;d"));
            var failure = await Assert.ThrowsAsync<KeplerException>(() => isBroadcast ? client.TellAsync("x", Cancel) : client.ListAsync("x", Cancel));
            Assert.Equal(FailureCode.Unavailable, failure.Code);
        }
    }

    /// <summary>Providers that refuse a request have seen it, and still nothing has run.</summary>
    [Theory, Parity("KP-INV-06"), Parity("KP-INV-07")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task If_all_providers_refuse_the_code_says_that_nothing_has_run(bool isBroadcast)
    {
        Provide("a", isBroadcast ? "" : "a", () => throw new KeplerException(FailureCode.ResourceExhausted, "full"));
        Provide("b", isBroadcast ? "" : "b", () => throw new KeplerException(FailureCode.ResourceExhausted, "full"));
        var client = Client((Tags, "a;b"), ("com.kepler.invoker.impl.actualinvoker.timeout", "200"));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => isBroadcast ? client.TellAsync("x", Cancel) : client.ListAsync("x", Cancel));

        Assert.Equal(FailureCode.ResourceExhausted, failure.Code);
        Assert.NotEmpty(_texts);
    }

    /// <summary>One branch is with a provider that does not answer, and the other finds none.</summary>
    [Fact, Parity("KP-INV-06")]
    public async Task If_one_branch_is_with_a_provider_the_code_does_not_say_that_nothing_has_run()
    {
        Provide("a", "a", () => Task.Delay(Timeout.Infinite, Cancel));

        Assert.Equal(FailureCode.Internal, (await Assert.ThrowsAsync<KeplerException>(() => Client((Tags, "a;b")).ListAsync("x", Cancel))).Code);
    }

    /// <summary>S9a-6.</summary>
    [Theory, Parity("KP-INV-06", "KP-INV-07")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task No_call_is_lost_whatever_the_branches_do(int seed)
    {
        var random = new Random(seed);
        var gate = new Lock();
        foreach (var name in (string[])["a", "b", "c", "d"])
        {
            Provide(name, name is "a" or "b" ? name : "", async () =>
            {
                int end;
                lock (gate)
                {
                    end = random.Next(12);
                }

                await Task.Delay(end % 4, Cancel);
                switch (end)
                {
                    case 0:
                        throw new KeplerException(FailureCode.Internal, "failed");
                    case 1:
                        throw new KeplerException(FailureCode.ResourceExhausted, "full");
                    case 2:
                        _providers[name].Break();
                        break;
                    case 3:
                        await Task.Delay(Timeout.Infinite, Cancel);
                        break;
                }
            });
        }

        var client = Client((Tags, "a;b;a;b"), (CallTimeout, "500"));
        var results = 0;
        await Task.WhenAll(Enumerable.Range(0, 200).Select(async number =>
        {
            try
            {
                await (number % 2 == 0 ? CheckedAsync() : client.TellAsync("x", Cancel)).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
                Interlocked.Increment(ref results);
            }
            catch (KeplerException)
            {
                // Any of the ends above
            }
        }));

        Assert.InRange(results, 1, 199);
        await UntilAsync(() => _table.PendingCalls == 0);

        async Task CheckedAsync() => Assert.Equal(["a", "b", "a", "b"], (await client.ListAsync("x", Cancel))!);
    }

    [Theory]
    [InlineData(typeof(IVoidFork), "must return something to join")]
    [InlineData(typeof(IScalar), "'complex' joins only")]
    [InlineData(typeof(ILoud), "must not return anything")]
    [InlineData(typeof(IBoth), "cannot be both")]
    public void A_contract_that_cannot_work_is_refused(Type contract, string expected) =>
        Assert.Contains(expected, Assert.Throws<ContractException>(() => new ServiceCatalogue([contract])).Message, StringComparison.Ordinal);

    [KeplerService("a.VoidFork")]
    public interface IVoidFork
    {
        [KeplerForkJoin]
        Task DoAsync();
    }

    [KeplerService("a.Scalar")]
    public interface IScalar
    {
        [KeplerForkJoin]
        Task<int> CountAsync();
    }

    [KeplerService("a.Loud")]
    public interface ILoud
    {
        [KeplerBroadcast]
        Task<int> CountAsync();
    }

    [KeplerService("a.Both")]
    public interface IBoth
    {
        [KeplerBroadcast, KeplerForkJoin(Join = "own")]
        Task DoAsync();
    }

    [Fact]
    public void A_strategy_has_one_meaning()
    {
        Assert.Throws<ContractException>(() => new ForkJoinStrategies([new("x", (arguments, _, _) => arguments), new("x", (arguments, _, _) => arguments)], []));
        Assert.Throws<ContractException>(() => new ForkJoinStrategies([], [new("complex", (left, _) => left)]));
        var operation = _catalogue.Contracts.Single().Operations.Single(each => each.Name == "custom");
        Assert.Contains("'by-tag'", Assert.Throws<ContractException>(() => ForkJoinStrategies.BuiltIn.Check([operation])).Message, StringComparison.Ordinal);
    }

    private static ServiceKey Cluster => new("a.Cluster", "1");

    private readonly ConcurrentQueue<string> _texts = new();

    private void Know(string host, string tag = "", int weight = 5, string? sid = null)
    {
        _instances.Add(new Instance(Cluster, new InstanceId(host, 9876, "1", sid ?? host)) { Weight = weight, Tag = tag });
        _table.Update(Cluster, [.. _instances]);
    }

    /// <param name="delay">Runs before the answer. An exception is the answer.</param>
    private void Provide(string host, string tag = "", Func<Task>? delay = null, Func<string, object?>? result = null, int weight = 5, string? sid = null)
    {
        _providers[host] = _network.Listen(host, new FakeProvider(_ => _codec, async (_, request, payload) =>
        {
            var text = (string)_codec.ReadArguments(payload, [_catalogue.Types.Shape(typeof(string))])[0]!;
            _texts.Enqueue(text);
            try
            {
                await (delay?.Invoke() ?? Task.CompletedTask);
            }
            catch (FullException full)
            {
                return new FakeReply((codec, output, correlation) => codec.WriteFailure(output, correlation, new RemoteFailure("a.Full", full.Message, null) { Fault = full }));
            }
            catch (KeplerException failure)
            {
                return FakeReply.Failure(new RemoteFailure(RemoteFailure.KeplerRemoteException, failure.Message, failure.Code.ToWire()));
            }

            var shape = _catalogue.Contracts.Single().Operations.Single(operation => operation.Name == request.Head.Operation).Result;
            return FakeReply.Result(shape, result is not null ? result(host) : request.Head.Operation switch
            {
                "list" => new List<string> { host },
                "array" => (string[])[host],
                "set" => new HashSet<string> { host },
                "map" => new Dictionary<string, string> { [host] = host, ["same"] = host },
                "custom" => text.Length,
                "plain" => host,
                _ => null,
            });
        }));
        Know(host, tag, weight, sid);
    }

    private ICluster Client(params (string Key, string Value)[] settings) => Client(settings, null);

    private ICluster Client((string Key, string Value)[] settings, ForkJoinStrategies? strategies) =>
        Client(new CallInvoker(_table, _codec, _connections, Rules(settings), new NodeTelemetry(_meter)), settings, strategies);

    private ICluster Client(RuledInvoker next, params (string Key, string Value)[] settings) => Client(next, settings, null);

    private ICluster Client(RuledInvoker next, (string Key, string Value)[] settings, ForkJoinStrategies? strategies) => (ICluster)ServiceProxy.Create(
        _catalogue.Contracts.Single(),
        new BranchingInvoker(next, _table, strategies ?? ForkJoinStrategies.BuiltIn, Rules(settings), TimeProvider.System, new NodeTelemetry(_meter)));

    private static CallRulesOfServices Rules((string Key, string Value)[] settings) => new(
        new CurrentSettings(new Settings(((string Key, string Value)[])
        [
            (ForkIsOn, "true"), (BroadcastIsOn, "true"), ("com.kepler.invoker.impl.actualinvoker.interval", "50"), ("com.kepler.invoker.impl.actualinvoker.timeout", "300"), .. settings,
        ] is var all ? all.GroupBy(entry => entry.Key).Select(same => KeyValuePair.Create(same.Key, same.Last().Value)) : [])),
        _ => null,
        new Random(1));

    /// <summary>Lets a test decide how each branch ends.</summary>
    private sealed class Scripted(Func<Invocation, CallRules, int, CancellationToken, Task<object?>> answer) : RuledInvoker(Rules([]))
    {
        private int _started = -1;
        private int _ended;

        public int Ended => _ended;

        internal override async Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
        {
            var index = Interlocked.Increment(ref _started);
            try
            {
                return await answer(invocation, rules, index, cancellationToken);
            }
            finally
            {
                Interlocked.Increment(ref _ended);
            }
        }
    }

    private sealed class Observer(ConcurrentQueue<string> suspended) : IConnectionObserver
    {
        public void Connected(InstanceId instance)
        {
        }

        public void Lost(InstanceId instance, Exception failure)
        {
        }

        public void Suspended(ServiceKey service, InstanceId instance) => suspended.Enqueue(instance.Host);

        public void Resumed(ServiceKey service, InstanceId instance)
        {
        }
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
