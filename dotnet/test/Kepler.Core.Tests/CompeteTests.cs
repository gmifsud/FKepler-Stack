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

/// <summary>Calls that go to several instances, of which the first answer counts. Against providers within the process.</summary>
public sealed class CompeteTests : IAsyncDisposable
{
    private const string IsOn = "com.kepler.invoker.impl.competeinvoker.actived";
    private const string Span = "com.kepler.invoker.impl.competeinvoker.span";
    private const string CallTimeout = "com.kepler.ack.impl.ackfuture.timeout";
    private const string RetryTime = "com.kepler.invoker.impl.actualinvoker.timeout";
    private const string Demotion = "com.kepler.ack.impl.acktimeoutimpl.demotion";
    private const string HostTag = "com.kepler.host.impl.defaulthostcontext.tag";

    private readonly FakeNetwork _network = new();
    private readonly HessianCodec _codec;
    private readonly ServiceCatalogue _catalogue = new([typeof(IQuotes)]);
    private readonly ConnectionSettings _connections;
    private readonly InstanceTable _table;
    private readonly Meter _meter = new("compete-tests");
    private readonly List<Instance> _instances = [];
    private readonly ConcurrentDictionary<string, FakeProvider> _providers = new();
    private readonly ConcurrentQueue<string> _suspended = new();
    private readonly ConcurrentQueue<string> _asked = new();

    public CompeteTests()
    {
        _codec = new HessianCodec(HessianVersion.Hessian1, _catalogue.Types);
        _connections = new ConnectionSettings(_network, _ => _codec, new Backoff(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2)), TimeProvider.System, Random.Shared, new Observer(_suspended));
        _table = new InstanceTable(_connections);
        _table.Update(Quotes, []);
    }

    [KeplerService("a.Quotes", Version = "1")]
    public interface IQuotes
    {
        [KeplerCompete(Span = 2), KeplerIdempotent, KeplerFault(typeof(SoldOutException))]
        Task<string> QuoteAsync(string article, CancellationToken cancellationToken = default);

        [KeplerCompete(Span = 3), KeplerIdempotent]
        Task<string> WideAsync(string article);
    }

    [KeplerType("a.SoldOut")]
    public sealed class SoldOutException(string? message) : Exception(message);

    /// <summary>How a provider answers.</summary>
    public enum Outcome
    {
        Answer,
        Declared,
        Failure,

        /// <summary>It is busy, so nothing has run.</summary>
        Refusal,
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ServiceKey Quotes => new("a.Quotes", "1");

    public async ValueTask DisposeAsync()
    {
        await _table.DisposeAsync();
        _meter.Dispose();
    }

    /// <summary>S9c-1 and S9c-4.</summary>
    [Fact, Parity("KP-INV-08")]
    public async Task No_call_waits_for_an_instance_that_hangs()
    {
        Provide("fast");
        Provide("quick");
        Provide("hangs", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        var client = Client((Demotion, "1"), (CallTimeout, "60000"));

        var started = Stopwatch.StartNew();
        for (var i = 0; i < 30; i++)
        {
            Assert.NotEqual("hangs", await client.QuoteAsync("x", Cancel));
        }

        Assert.InRange(started.ElapsedMilliseconds, 0, 30_000);
        Assert.NotEmpty(_providers["hangs"].Requests);
        // Losing is no failure, and nobody waits any more
        Assert.Empty(_suspended);
        await UntilAsync(() => _table.Active(Quotes)!.All(candidate => candidate.Link.Pending.Count == 0));
    }

    /// <summary>S9c-2. The ends arrive in the order in which they stand.</summary>
    [Fact, Parity("KP-INV-08")]
    public async Task A_failure_never_beats_an_answer_that_still_comes()
    {
        var gates = new ConcurrentDictionary<string, TaskCompletionSource<Outcome>>();
        foreach (var host in (string[])["h0", "h1", "h2"])
        {
            Provide(host, delay: async () => await EndAsync(await gates[host].Task));
        }

        // A refusal is not repeated
        var client = Client((Span, "3"), (RetryTime, "0"));
        var ends = Enum.GetValues<Outcome>();
        foreach (var order in from first in ends from second in ends from third in ends select (Outcome[])[first, second, third])
        {
            for (var i = 0; i < 3; i++)
            {
                gates[$"h{i}"] = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _asked.Clear();
            var call = client.QuoteAsync("x", Cancel);
            await UntilAsync(() => _asked.Count == 3);
            var winner = Array.FindIndex(order, end => end is Outcome.Answer or Outcome.Declared);
            for (var i = 0; i < 3; i++)
            {
                Assert.True(winner >= 0 && winner < i || !call.IsCompleted, $"{string.Join(", ", order)} ended before {i}");
                gates[$"h{i}"].SetResult(order[i]);
                if (i == winner)
                {
                    await ((Task)call).WaitAsync(TimeSpan.FromSeconds(5), Cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                }

                await Task.Delay(5, Cancel);
            }

            if (winner >= 0 && order[winner] == Outcome.Answer)
            {
                Assert.Equal($"h{winner}", await call);
            }
            else if (winner >= 0)
            {
                await Assert.ThrowsAsync<SoldOutException>(() => call);
            }
            else
            {
                Assert.Equal(order.Contains(Outcome.Failure) ? FailureCode.Internal : FailureCode.ResourceExhausted, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
            }
        }

        static Task EndAsync(Outcome end) => end switch
        {
            Outcome.Answer => Task.CompletedTask,
            Outcome.Declared => throw new SoldOutException("none left"),
            Outcome.Failure => throw new KeplerException(FailureCode.Internal, "broken"),
            _ => throw new KeplerException(FailureCode.ResourceExhausted, "busy"),
        };
    }

    /// <summary>S9c-3, with instances that come and go and fail.</summary>
    [Theory, Parity("KP-INV-08")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Two_branches_never_go_to_the_same_instance(int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < 5; i++)
        {
            var fails = i % 2 == 1;
            // So long that all branches of a call have begun
            Provide($"h{i}", delay: async () =>
            {
                await Task.Delay(10, Cancel);
                if (fails)
                {
                    throw new KeplerException(FailureCode.ResourceExhausted, "busy");
                }
            });
        }

        var client = Client((Demotion, "2"));
        for (var i = 0; i < 40; i++)
        {
            await client.QuoteAsync($"{i}", Cancel);
            if (random.Next(4) == 0)
            {
                _table.Update(Quotes, [.. _instances.Where(_ => random.Next(3) > 0).DefaultIfEmpty(_instances[0])]);
            }
        }

        // One branch may ask its own again after a refusal. So nobody has two at the same time
        Assert.Equal(0, _collisions);
    }

    [Fact, Parity("KP-INV-08")]
    public async Task No_more_instances_are_asked_than_there_are_and_than_the_span_says()
    {
        for (var i = 0; i < 4; i++)
        {
            Provide($"h{i}", delay: () => Task.Delay(30, Cancel));
        }

        async Task AssertAsync(int expected, Func<IQuotes, Task> call, params (string Key, string Value)[] settings)
        {
            _asked.Clear();
            await call(Client(settings));
            await UntilAsync(() => _asked.Count >= expected);
            // One more would be here by then
            await Task.Delay(30, Cancel);
            Assert.Equal((expected, expected), (_asked.Count, _asked.Distinct().Count()));
        }

        await AssertAsync(2, client => client.QuoteAsync("x", Cancel));
        await AssertAsync(3, client => client.WideAsync("x"));
        await AssertAsync(3, client => client.QuoteAsync("x", Cancel), (Span, "3"));
        await AssertAsync(1, client => client.QuoteAsync("x", Cancel), (Span, "1"));
        await AssertAsync(4, client => client.QuoteAsync("x", Cancel), (Span, "9"));
        // The same result, so nobody has to know
        await AssertAsync(1, client => client.QuoteAsync("x", Cancel), (IsOn, "false"));
        using var one = new CallContext { Instance = "h2" }.Use();
        await AssertAsync(1, client => client.QuoteAsync("x", Cancel));
        Assert.Equal(["h2"], _asked);
    }

    /// <summary>A trial version gets none of the calls that could get to another, and the other way round.</summary>
    [Fact]
    public async Task Only_instances_compete_that_the_call_could_get_to_by_itself()
    {
        Provide("trial", tag: "trial");
        Provide("other");
        Provide("another");
        Provide("spare", weight: 0);
        var client = Client((Span, "9"));

        for (var i = 0; i < 5; i++)
        {
            await client.QuoteAsync("x", Cancel);
        }

        await UntilAsync(() => _asked.Count == 10);
        Assert.Equal(["another", "other"], _asked.Distinct().Order());
        _asked.Clear();
        using var tagged = new CallContext { Tag = "trial" }.Use();
        await client.QuoteAsync("x", Cancel);
        Assert.Equal(["trial"], _asked);
    }

    /// <summary>Losing at the very end of the time looks like running out of it. A test that waits for real would hit that moment only by chance.</summary>
    [Fact, Parity("KP-INV-08")]
    public async Task Losing_at_the_last_moment_is_no_failure_either()
    {
        var time = new ManualTime();
        await using var table = new InstanceTable(new ConnectionSettings(_network, _ => _codec, new Backoff(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2)), time, Random.Shared, new Observer(_suspended)));
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Provide("a", delay: () => answer.Task);
        Provide("b", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        table.Update(Quotes, [.. _instances]);
        await UntilAsync(() => table.Active(Quotes)!.Count == 2);
        var connections = new ConnectionSettings(_network, _ => _codec, new Backoff(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(2)), time, Random.Shared, new Observer(_suspended));

        var call = Client(table, connections, (Demotion, "1"), (CallTimeout, "1000")).QuoteAsync("x", Cancel);
        await UntilAsync(() => _asked.Count == 2);
        time.Advance(TimeSpan.FromMilliseconds(990));
        answer.SetResult();

        Assert.Equal("a", await call);
        await UntilAsync(() => table.Active(Quotes)!.All(candidate => candidate.Link.Pending.Count == 0));
        await Task.Delay(50, Cancel);
        Assert.Empty(_suspended);
    }

    /// <summary>
    /// An ordinary call waits until an instance is back, and then goes there once more. This one is no worse, whichever is back: one branch gives up, and
    /// the other may go to both.
    /// </summary>
    [Theory, Parity("KP-INV-08")]
    [InlineData("a")]
    [InlineData("b")]
    public async Task It_survives_the_loss_of_all_connections_like_any_call(string back)
    {
        var isDown = true;
        foreach (var host in (string[])["a", "b"])
        {
            Provide(host, delay: () => Volatile.Read(ref isDown) ? Task.Delay(Timeout.Infinite, Cancel) : Task.CompletedTask);
        }

        var call = Client((RetryTime, "20000")).QuoteAsync("x", Cancel);
        await UntilAsync(() => _asked.Count == 2);
        await LoseAsync("a", "b");
        Volatile.Write(ref isDown, false);
        _network.Listen(back, _providers[back]);

        Assert.Equal(back, await call.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact, Parity("KP-INV-08")]
    public async Task The_last_branch_waits_for_its_instance()
    {
        var isDown = true;
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Provide("a", delay: () => failure.Task);
        Provide("b", delay: () => Volatile.Read(ref isDown) ? Task.Delay(Timeout.Infinite, Cancel) : Task.CompletedTask);
        var call = Client((RetryTime, "20000")).QuoteAsync("x", Cancel);
        await UntilAsync(() => _asked.Count == 2);

        failure.SetException(new KeplerException(FailureCode.Internal, "broken"));
        await UntilAsync(() => _table.Active(Quotes)!.Sum(candidate => candidate.Link.Pending.Count) == 1);
        await Task.Delay(50, Cancel);
        await LoseAsync("b");
        Volatile.Write(ref isDown, false);
        _network.Listen("b", _providers["b"]);

        Assert.Equal("b", await call.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact, Parity("KP-INV-08")]
    public async Task A_branch_that_finds_nobody_does_not_hold_up_the_failure_of_the_others()
    {
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Provide("a", delay: () => failure.Task);
        Provide("b", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        var call = Client((RetryTime, "60000")).QuoteAsync("x", Cancel);
        await UntilAsync(() => _asked.Count == 2);

        await LoseAsync("b");
        failure.SetException(new KeplerException(FailureCode.Internal, "broken"));

        // The first of two after which something may have run
        Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), Cancel))).Code);
    }

    /// <summary>By itself, because with real calls the moment between the two is too short to hit.</summary>
    [Fact, Parity("KP-INV-08")]
    public void Only_one_of_two_can_give_up_and_leaves_what_it_had()
    {
        var claims = new Claims(2);
        var (one, two) = (new Branch((Deadline?)null) { Claims = claims }, new Branch((Deadline?)null) { Claims = claims });
        var instance = new InstanceId("a", 1, "1", "a");
        Assert.True(claims.TryTake(instance, one));
        Assert.False(claims.TryTake(instance, two));

        Assert.True(claims.TryGiveUp(one));
        Assert.False(claims.TryGiveUp(two));

        Assert.True(claims.TryTake(instance, two));
    }

    [Fact]
    public async Task Of_two_equal_failures_the_first_counts()
    {
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Provide("a", delay: () => late.Task);
        Provide("b", delay: () => throw new KeplerException(FailureCode.Internal, "first"));
        var call = Client().QuoteAsync("x", Cancel);
        await UntilAsync(() => _asked.Count == 2 && _table.Active(Quotes)!.Sum(candidate => candidate.Link.Pending.Count) == 1);
        await Task.Delay(50, Cancel);

        late.SetException(new KeplerException(FailureCode.Internal, "second"));

        Assert.Contains("first", (await Assert.ThrowsAsync<KeplerException>(() => call)).Message, StringComparison.Ordinal);
    }

    /// <summary>Unlike losing.</summary>
    [Fact, Parity("KP-INV-08")]
    public async Task Running_out_of_time_still_counts_against_the_instances()
    {
        Provide("a", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b", delay: () => Task.Delay(Timeout.Infinite, Cancel));

        await Assert.ThrowsAsync<KeplerException>(() => Client((Demotion, "1"), (CallTimeout, "300")).QuoteAsync("x", Cancel));

        await UntilAsync(() => _suspended.Count == 2);
        Assert.Equal(["a", "b"], _suspended.Order());
    }

    [Theory, Parity("KP-INV-08")]
    [InlineData("roundrobin")]
    [InlineData("default")]
    public async Task Every_instance_gets_its_share(string routing)
    {
        foreach (var host in (string[])["a", "b", "c"])
        {
            Provide(host, delay: () => Task.Delay(3, Cancel), weight: 1);
        }

        var client = Client(("com.kepler.host.impl.defaulthostcontext.routing", routing));
        for (var i = 0; i < 120; i++)
        {
            await client.QuoteAsync("x", Cancel);
        }

        // 80 each on average. If every branch used a turn, one instance would get all 120
        await UntilAsync(() => _asked.Count == 240);
        Assert.All(_asked.GroupBy(host => host), asked => Assert.InRange(asked.Count(), 58, 102));
    }

    [Fact, Parity("KP-INV-08")]
    public async Task What_one_branch_has_left_open_outlasts_every_refusal()
    {
        var isFirst = 1;
        Provide("a", delay: () => throw new KeplerException(Interlocked.Exchange(ref isFirst, 0) == 1 ? FailureCode.ConnectionLost : FailureCode.ResourceExhausted, "no"));
        Provide("b", delay: () => throw new KeplerException(FailureCode.ResourceExhausted, "busy"));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((RetryTime, "1000")).QuoteAsync("x", Cancel));

        Assert.Equal(FailureCode.ConnectionLost, failure.Code);
        Assert.True(_asked.Count(host => host == "a") > 1);
    }

    /// <summary>Only then does a fallback answer, so it must not depend on who is first.</summary>
    [Theory]
    [InlineData(0, 30)]
    [InlineData(30, 0)]
    public async Task Of_two_that_have_not_run_the_unavailable_one_counts(int unavailable, int busy)
    {
        Provide("a", delay: () => FailAsync(unavailable, FailureCode.Unavailable));
        Provide("b", delay: () => FailAsync(busy, FailureCode.ResourceExhausted));

        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => Client((RetryTime, "0")).QuoteAsync("x", Cancel))).Code);

        static async Task FailAsync(int delay, FailureCode code)
        {
            await Task.Delay(delay, Cancel);
            throw new KeplerException(code, "no");
        }
    }

    [Fact, Parity("KP-INV-08")]
    public async Task One_that_is_suspended_does_not_compete()
    {
        Provide("a", delay: () => Task.Delay(30, Cancel));
        Provide("b", delay: () => Task.Delay(30, Cancel));
        Provide("lost", delay: () => throw new KeplerException(FailureCode.ConnectionLost, "gone"));
        var client = Client((Demotion, "1"), (Span, "3"));

        // Its branch goes nowhere else, because the others have the rest
        await client.QuoteAsync("x", Cancel);
        await UntilAsync(() => !_suspended.IsEmpty && _table.Active(Quotes)!.All(candidate => candidate.Link.Pending.Count == 0));
        await Task.Delay(30, Cancel);
        _asked.Clear();
        // A branch without an instance would show there as a call that failed
        var measured = 0;
        using var listener = new MeterListener { InstrumentPublished = (instrument, self) =>
        {
            if (ReferenceEquals(instrument.Meter, _meter) && instrument.Name == "rpc.client.call.duration")
            {
                self.EnableMeasurementEvents(instrument);
            }
        } };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => Interlocked.Increment(ref measured));
        listener.Start();
        await client.QuoteAsync("x", Cancel);

        await UntilAsync(() => _asked.Count >= 2);
        await Task.Delay(30, Cancel);
        Assert.Equal(["a", "b"], _asked.Order());
        await UntilAsync(() => Volatile.Read(ref measured) >= 2);
        await Task.Delay(30, Cancel);
        Assert.Equal(2, measured);
    }

    /// <summary>A provider that was killed and is back is listed twice for a while.</summary>
    [Fact, Parity("KP-INV-08")]
    public async Task Two_entries_of_one_process_do_not_compete()
    {
        Provide("a", delay: () => Task.Delay(5, Cancel));
        _instances.Add(new Instance(Quotes, new InstanceId("a", 9876, "1", "before")) { Weight = 5 });
        Provide("b", delay: () => Task.Delay(5, Cancel));
        var client = Client();

        for (var i = 0; i < 20; i++)
        {
            await client.QuoteAsync($"{i}", Cancel);
        }

        await UntilAsync(() => _asked.Count == 40);
        Assert.Equal(20, _asked.Count(host => host == "a"));
        Assert.Equal(0, _collisions);
    }

    [Fact, Parity("KP-INV-08")]
    public async Task One_process_with_two_entries_is_asked_once()
    {
        Provide("a", delay: () => throw new KeplerException(FailureCode.ResourceExhausted, "busy"));
        _instances.Add(new Instance(Quotes, new InstanceId("a", 9876, "1", "before")) { Weight = 5 });
        _table.Update(Quotes, [.. _instances]);

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((RetryTime, "0")).QuoteAsync("x", Cancel));

        Assert.Equal((FailureCode.ResourceExhausted, 1), (failure.Code, _asked.Count));
    }

    /// <summary>Neither does one whose instances are all asked already.</summary>
    [Fact]
    public async Task No_failure_opens_the_way_to_instances_with_a_tag_that_suits_less()
    {
        Provide("a", tag: "a", delay: () => throw new KeplerException(FailureCode.ConnectionLost, "gone"));
        Provide("b", tag: "a", delay: () => throw new KeplerException(FailureCode.Internal, "broken"));
        Provide("untagged");
        var client = Client((HostTag, "a"), (RetryTime, "5000"), ("com.kepler.invoker.impl.actualinvoker.interval", "20"));
        using var tagged = new CallContext { Tag = "a" }.Use();

        var started = Stopwatch.StartNew();
        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.QuoteAsync("x", Cancel));

        Assert.NotEqual(FailureCode.Unavailable, failure.Code);
        Assert.InRange(started.ElapsedMilliseconds, 0, 3000);
        Assert.DoesNotContain("untagged", _asked);
    }

    [Fact]
    public async Task It_waits_for_a_first_instance_like_any_call()
    {
        var call = Client((RetryTime, "5000")).QuoteAsync("x", Cancel);
        await Task.Delay(50, Cancel);
        Provide("late");

        Assert.Equal("late", await call);
        Assert.Single(_asked);
    }

    [Fact]
    public async Task One_deadline_covers_everything()
    {
        Provide("a", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b", delay: () => Task.Delay(Timeout.Infinite, Cancel));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => Client((CallTimeout, "200")).QuoteAsync("x", Cancel));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
    }

    [Fact]
    public async Task A_caller_can_cancel()
    {
        Provide("a", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        Provide("b", delay: () => Task.Delay(Timeout.Infinite, Cancel));
        using var caller = new CancellationTokenSource();
        var call = Client().QuoteAsync("x", caller.Token);
        await UntilAsync(() => _asked.Count == 2);

        await caller.CancelAsync();

        var ended = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        // Its own, and not one that it has never seen
        Assert.Equal(caller.Token, ended.CancellationToken);
        await UntilAsync(() => _table.Active(Quotes)!.All(candidate => candidate.Link.Pending.Count == 0));
    }

    [KeplerService("a.Unsafe")]
    public interface IUnsafe
    {
        [KeplerCompete(Span = 2)]
        Task DoAsync();
    }

    [KeplerService("a.Silent")]
    public interface ISilent
    {
        [KeplerCompete(Span = 2), KeplerIdempotent, KeplerOneWay]
        Task DoAsync();
    }

    [KeplerService("a.Both")]
    public interface IBoth
    {
        [KeplerCompete(Span = 2), KeplerIdempotent, KeplerBroadcast]
        Task DoAsync();
    }

    [KeplerService("a.Joined")]
    public interface IJoined
    {
        [KeplerCompete(Span = 2), KeplerIdempotent, KeplerForkJoin]
        Task<string[]> DoAsync();
    }

    [KeplerService("a.None")]
    public interface INone
    {
        [KeplerCompete(Span = 0), KeplerIdempotent]
        Task DoAsync();
    }

    [Theory]
    [InlineData(typeof(IUnsafe), "must be idempotent")]
    [InlineData(typeof(ISilent), "one-way")]
    [InlineData(typeof(IBoth), "cannot compete and")]
    [InlineData(typeof(IJoined), "cannot compete and")]
    [InlineData(typeof(INone), "one instance at least")]
    public void What_cannot_work_is_refused_at_the_start(Type contract, string expected) =>
        Assert.Contains(expected, Assert.Throws<ContractException>(() => new ServiceCatalogue([contract])).Message, StringComparison.Ordinal);

    [Fact]
    public void A_span_below_zero_is_refused() =>
        Assert.Equal(Span, Assert.Throws<InvalidSettingException>(() => CallRules.From(new Settings([KeyValuePair.Create(Span, "-1")]), null, Random.Shared)).Key);

    private int _collisions;

    private void Provide(string host, string tag = "", Func<Task>? delay = null, int weight = 5)
    {
        var running = new ConcurrentDictionary<string, bool>();
        _providers[host] = _network.Listen(host, new FakeProvider(_ => _codec, async (_, _, payload) =>
        {
            var text = (string)_codec.ReadArguments(payload, [_catalogue.Types.Shape(typeof(string))])[0]!;
            _asked.Enqueue(host);
            var isAlone = running.TryAdd(text, true);
            if (!isAlone)
            {
                Interlocked.Increment(ref _collisions);
            }

            try
            {
                await (delay?.Invoke() ?? Task.CompletedTask);
            }
            catch (SoldOutException none)
            {
                return new FakeReply((codec, output, correlation) => codec.WriteFailure(output, correlation, new RemoteFailure("a.SoldOut", none.Message, null) { Fault = none }));
            }
            catch (KeplerException failure)
            {
                return FakeReply.Failure(new RemoteFailure(RemoteFailure.KeplerRemoteException, failure.Message, failure.Code.ToWire()));
            }
            finally
            {
                running.TryRemove(text, out _);
            }

            return FakeReply.Result(_catalogue.Types.Shape(typeof(string)), host);
        }));
        _instances.Add(new Instance(Quotes, new InstanceId(host, 9876, "1", host)) { Weight = weight, Tag = tag });
        _table.Update(Quotes, [.. _instances]);
    }

    /// <summary>For so long that whoever only waits a moment has noticed.</summary>
    private async Task LoseAsync(params string[] hosts)
    {
        foreach (var host in hosts)
        {
            _network.Refuse(host);
            _providers[host].Break();
        }

        await UntilAsync(() => !_table.Active(Quotes)!.Any(candidate => hosts.Contains(candidate.Instance.Id.Host)));
        await Task.Delay(300, Cancel);
    }

    private IQuotes Client(params (string Key, string Value)[] settings)
    {
        // Until every connection is up, there are fewer to compete
        Assert.True(SpinWait.SpinUntil(() => _table.Active(Quotes)!.Count == _instances.Count, TimeSpan.FromSeconds(10)));
        return Client(_table, _connections, settings);
    }

    private IQuotes Client(InstanceTable table, ConnectionSettings connections, params (string Key, string Value)[] settings)
    {
        var rules = new CallRulesOfServices(
            new CurrentSettings(new Settings(((string Key, string Value)[])
            [
                (IsOn, "true"), ("com.kepler.invoker.impl.actualinvoker.interval", "50"), (RetryTime, "300"), .. settings,
            ] is var all ? all.GroupBy(entry => entry.Key).Select(same => KeyValuePair.Create(same.Key, same.Last().Value)) : [])),
            _ => null,
            new Random(1));
        return (IQuotes)ServiceProxy.Create(_catalogue.Contracts.Single(), new CompetingInvoker(new CallInvoker(table, _codec, connections, rules, new NodeTelemetry(_meter)), rules, connections.Time));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(2, Cancel);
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
}
