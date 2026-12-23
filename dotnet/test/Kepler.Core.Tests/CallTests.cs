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
using Kepler.Transport;

namespace Kepler.Core.Tests;

/// <summary>The client from the typed proxy down to the channel, against providers within the process.</summary>
public sealed class CallTests : IAsyncDisposable
{
    private const int RetryInterval = 100;
    private const int RetryTime = 1000;

    private readonly FakeNetwork _network = new();
    private readonly ConcurrentQueue<(InstanceId Instance, Exception Failure)> _failures = new();
    private readonly ConcurrentQueue<InstanceId> _recoveries = new();
    private volatile bool _observerFails;
    private readonly HessianCodec _codec;
    private readonly ServiceCatalogue _catalogue = new([typeof(IShop)]);
    private readonly ConnectionSettings _connections;
    private readonly InstanceTable _table;
    private readonly IShop _shop;

    public CallTests()
    {
        _codec = new HessianCodec(HessianVersion.Hessian1, _catalogue.Types);
        _connections = new ConnectionSettings(
            _network,
            serial => serial == _codec.SerialId ? _codec : throw new PayloadException($"No format {serial}"),
            new Backoff(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(80)),
            TimeProvider.System,
            Random.Shared,
            new Observer(this));
        _table = new InstanceTable(_connections);
        _shop = Client();
    }

    [KeplerService("a.Shop", Version = "1")]
    public interface IShop
    {
        Task<string?> EchoAsync(string? value, CancellationToken cancellationToken = default);

        [KeplerIdempotent]
        Task<string> ReadAsync(string value);

        Task<int> CountAsync();

        [KeplerFault(typeof(SoldOutException))]
        Task BuyAsync(string item);

        [KeplerOneWay]
        Task LogAsync(string line);
    }

    [KeplerType("a.SoldOut")]
    public sealed class SoldOutException(string? message) : Exception(message);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _table.DisposeAsync();

    [Fact, Parity("KP-INV-01", "KP-INV-03")]
    public async Task A_proxy_calls_the_operation_and_returns_its_result()
    {
        var provider = Provide("h1");

        Assert.Equal("hi", await _shop.EchoAsync("hi", Cancel));
        Assert.Null(await _shop.EchoAsync(null, Cancel));
        Assert.Equal(7, await _shop.CountAsync());
        await _shop.BuyAsync("tea");

        var head = provider.Requests.First().Head;
        Assert.Equal((new ServiceKey("a.Shop", "1"), "echo"), (head.Service, head.Operation));
        Assert.Equal(["kepler.budget"], head.Headers.Keys);
    }

    [Fact, Parity("KP-WIRE-14")]
    public async Task Replies_in_any_order_reach_their_callers()
    {
        var provider = Provide("h1", (request, text) => Task.Delay(Random.Shared.Next(30), Cancel).ContinueWith(_ => Text(text), TaskScheduler.Default)!);

        var replies = await Task.WhenAll(Enumerable.Range(0, 500).Select(number => _shop.EchoAsync($"{number}", Cancel)));

        Assert.Equal(Enumerable.Range(0, 500).Select(number => $"{number}"), replies);
        Assert.All(provider.Requests, request => Assert.Equal(4, request.Head.Correlation.Length));
    }

    [Fact, Parity("KP-RES-07")]
    public async Task One_deadline_covers_the_call_and_a_late_reply_is_ignored()
    {
        var gate = new TaskCompletionSource();
        Provide("h1", async (_, text) =>
        {
            if (text == "slow")
            {
                await gate.Task;
            }

            return Text(text);
        });
        var client = Client(("com.kepler.ack.impl.ackfuture.timeout", "1000"));
        var started = Stopwatch.StartNew();

        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.EchoAsync("slow", Cancel));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
        // Java can take twice the time
        Assert.InRange(started.ElapsedMilliseconds, 990, 1900);
        gate.SetResult();
        Assert.Equal("next", await client.EchoAsync("next", Cancel));
        Assert.Equal(0, Pending());
    }

    [Fact, Parity("KP-RES-07")]
    public async Task A_call_can_have_its_own_deadline()
    {
        Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);

        using (new CallContext { Timeout = TimeSpan.FromMilliseconds(100) }.Use())
        {
            Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel))).Code);
        }

        Assert.Null(CallContext.Current.Timeout);
    }

    [Fact, Parity("KP-INV-04")]
    public async Task A_caller_can_cancel()
    {
        Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);
        using var source = new CancellationTokenSource();
        var call = _shop.EchoAsync("x", source.Token);
        await UntilAsync(() => Pending() == 1);

        await source.CancelAsync();

        Assert.Equal(source.Token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call)).CancellationToken);
        Assert.Equal(0, Pending());
    }

    [Fact, Parity("KP-INV-04")]
    public async Task A_one_way_call_does_not_wait_for_a_reply()
    {
        var provider = Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);

        await _shop.LogAsync("line").WaitAsync(TimeSpan.FromSeconds(5), Cancel);

        await UntilAsync(() => provider.Requests.Count == 1);
        Assert.Equal(0, Pending());
    }

    [Fact, Parity("KP-RES-12")]
    public async Task The_end_of_a_connection_fails_its_calls_at_once()
    {
        var provider = Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);
        var calls = Enumerable.Range(0, 20).Select(_ => _shop.EchoAsync("x", Cancel)).ToList();
        await UntilAsync(() => provider.Requests.Count == 20);
        var started = Stopwatch.StartNew();

        provider.Break();

        foreach (var call in calls)
        {
            Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        }

        Assert.InRange(started.ElapsedMilliseconds, 0, 1000);
        // Not repeated, because they may have run
        Assert.Equal(20, provider.Requests.Count);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task An_idempotent_call_is_repeated_once_after_the_connection_was_lost()
    {
        FakeProvider? poisoned = null;
        poisoned = Provide("h1", (_, _) =>
        {
            poisoned!.Break();
            return Task.FromResult<FakeReply?>(null);
        });

        Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => _shop.ReadAsync("x"))).Code);
        Assert.Equal(2, poisoned.Requests.Count);

        var healthy = Provide("h2", others: ["h1"]);
        await UntilAsync(() => healthy.Connections == 1 && poisoned.Connections == 1);
        for (var round = 0; round < 10; round++)
        {
            Assert.Equal("x", await _shop.ReadAsync("x"));
        }
    }

    /// <summary>UNAVAILABLE would claim that nothing ran.</summary>
    [Theory, Parity("KP-RES-06")]
    [InlineData(null)]
    [InlineData(FailureCode.Unavailable)]
    [InlineData(FailureCode.ResourceExhausted)]
    public async Task A_call_that_may_have_run_says_so_whatever_happens_to_the_repetition(FailureCode? second)
    {
        FakeProvider? provider = null;
        provider = Provide("h1", (_, _) =>
        {
            if (provider!.Requests.Count > 1)
            {
                return Failure(second!.Value);
            }

            if (second is null)
            {
                _network.Refuse("h1");
            }

            provider.Break();
            return Task.FromResult<FakeReply?>(null);
        });

        Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => _shop.ReadAsync("x"))).Code);
    }

    [Theory, Parity("KP-RES-06")]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task A_provider_that_ran_out_of_time_is_asked_again_once_if_that_does_no_harm(bool idempotent, int requests)
    {
        var provider = Provide("h1", (_, _) => Failure(FailureCode.DeadlineExceeded));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => idempotent ? _shop.ReadAsync("x") : (Task)_shop.EchoAsync("x", Cancel));

        Assert.Equal((FailureCode.DeadlineExceeded, requests), (failure.Code, provider.Requests.Count));
    }

    [Fact, Parity("KP-RES-07")]
    public async Task The_deadline_ends_further_attempts_too()
    {
        Provide("h1", (_, _) => Failure(FailureCode.Unavailable));
        using var scope = new CallContext { Timeout = TimeSpan.FromMilliseconds(RetryTime / 4) }.Use();
        var started = Stopwatch.StartNew();

        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel))).Code);

        Assert.InRange(started.ElapsedMilliseconds, 0, RetryTime * 0.8);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task A_provider_that_did_not_run_the_call_is_replaced_by_another_at_once()
    {
        var draining = Provide("h1", (_, _) => Failure(FailureCode.Unavailable));
        var healthy = Provide("h2", others: ["h1"]);
        await UntilAsync(() => draining.Connections == 1 && healthy.Connections == 1);
        var started = Stopwatch.StartNew();

        for (var round = 0; round < 20; round++)
        {
            Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
        }

        Assert.NotEmpty(draining.Requests);
        Assert.InRange(started.ElapsedMilliseconds, 0, RetryInterval * 5);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task A_busy_provider_is_asked_again_after_a_pause()
    {
        var busy = 3;
        var provider = Provide("h1", (_, text) => Interlocked.Decrement(ref busy) >= 0 ? Failure(FailureCode.ResourceExhausted) : Task.FromResult<FakeReply?>(Text(text)));
        var started = Stopwatch.StartNew();

        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));

        Assert.Equal(4, provider.Requests.Count);
        Assert.InRange(started.ElapsedMilliseconds, 3 * RetryInterval * 0.9, RetryTime);
    }

    [Theory, Parity("KP-RES-06")]
    [InlineData(FailureCode.ResourceExhausted)]
    [InlineData(FailureCode.Unavailable)]
    public async Task A_provider_that_keeps_refusing_is_asked_at_intervals_until_the_time_for_attempts_is_over(FailureCode code)
    {
        var provider = Provide("h1", (_, _) => Failure(code));
        var started = Stopwatch.StartNew();

        Assert.Equal(code, (await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel))).Code);

        Assert.InRange(started.ElapsedMilliseconds, RetryTime * 0.8, RetryTime * 1.5);
        Assert.InRange(provider.Requests.Count, 2, (RetryTime / RetryInterval) + 1);
    }

    /// <summary>When one is overloaded, the others are likely to be. Going to them at once would only pass the load on.</summary>
    [Fact, Parity("KP-RES-06")]
    public async Task After_a_busy_provider_the_next_one_is_asked_after_a_pause_too()
    {
        var busy = 2;
        Task<FakeReply?> Answer(ScannedRequest request, string? text) => Interlocked.Decrement(ref busy) >= 0 ? Failure(FailureCode.ResourceExhausted) : Task.FromResult<FakeReply?>(Text(text));
        var first = Provide("h1", Answer);
        var second = Provide("h2", Answer, others: ["h1"]);
        await UntilAsync(() => first.Connections == 1 && second.Connections == 1);
        var started = Stopwatch.StartNew();

        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));

        Assert.InRange(started.ElapsedMilliseconds, 2 * RetryInterval * 0.9, RetryTime);
    }

    [Theory, Parity("KP-RES-06")]
    [InlineData(null, FailureCode.Unknown)]
    [InlineData("INTERNAL", FailureCode.Internal)]
    [InlineData("NOT_FOUND", FailureCode.NotFound)]
    [InlineData("FROM_THE_FUTURE", FailureCode.Unknown)]
    public async Task A_failure_that_says_nothing_about_what_ran_is_final(string? code, FailureCode expected)
    {
        var provider = Provide("h1", (_, _) => Task.FromResult<FakeReply?>(FakeReply.Failure(new RemoteFailure(code is null ? "java.lang.IllegalStateException" : RemoteFailure.KeplerRemoteException, "bad", code))));

        // Even if the operation is idempotent
        var failure = await Assert.ThrowsAsync<KeplerException>(() => _shop.ReadAsync("x"));

        Assert.Equal(expected, failure.Code);
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task A_declared_exception_arrives_as_itself_and_any_other_is_described()
    {
        Provide("h1", (_, text) => Task.FromResult<FakeReply?>(FakeReply.Failure(text == "tea"
            ? new RemoteFailure("a.SoldOut", "none", Fault: new SoldOutException("none"))
            : new RemoteFailure("java.lang.IllegalStateException", "bad"))));

        Assert.Equal("none", (await Assert.ThrowsAsync<SoldOutException>(() => _shop.BuyAsync("tea"))).Message);
        var other = await Assert.ThrowsAsync<KeplerException>(() => _shop.BuyAsync("milk"));
        Assert.Equal("bad", other.Message);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task A_send_that_was_refused_is_repeated()
    {
        var provider = Provide("h1");
        provider.BreakSends(1);

        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));

        Assert.Single(provider.Requests);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task A_call_waits_for_an_instance_and_not_longer_than_it_takes()
    {
        Know("h1");
        var started = Stopwatch.StartNew();
        var call = _shop.EchoAsync("x", Cancel);
        await Task.Delay(300, Cancel);
        _network.Listen("h1", Provider());

        Assert.Equal("x", await call);

        Assert.InRange(started.ElapsedMilliseconds, 290, RetryTime);
    }

    [Fact, Parity("KP-RES-06")]
    public async Task Without_an_instance_the_call_fails_and_says_why()
    {
        Know("h1");
        var started = Stopwatch.StartNew();

        var failure = await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel));

        Assert.Equal(FailureCode.Unavailable, failure.Code);
        Assert.Contains("h1:9876", failure.InnerException?.Message, StringComparison.Ordinal);
        Assert.InRange(started.ElapsedMilliseconds, RetryTime * 0.9, RetryTime * 1.5);
    }

    [Fact]
    public async Task A_service_that_the_node_does_not_follow_is_a_mistake() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.EchoAsync("x", Cancel));

    [Fact, Parity("KP-RES-03")]
    public async Task A_tag_selects_providers_and_travels_with_the_call()
    {
        var (plain, canary) = (Provider(), Provider());
        _network.Listen("h1", plain);
        _network.Listen("h2", canary);
        _table.Update(Shop, [Instance("h1"), Instance("h2") with { Tag = "canary" }]);
        await UntilAsync(() => plain.Connections == 1 && canary.Connections == 1);

        for (var round = 0; round < 20; round++)
        {
            await _shop.EchoAsync("x", Cancel);
        }

        Assert.Empty(canary.Requests);
        using (new CallContext { Tag = "canary" }.Use())
        {
            await _shop.EchoAsync("x", Cancel);
        }

        await Client(("com.kepler.host.host.tag", "canary")).EchoAsync("x", Cancel);
        Assert.Equal(20, plain.Requests.Count);
        Assert.Equal(["canary", "canary"], canary.Requests.Select(request => request.Head.Headers["com.kepler.host.host.tag"]));
    }

    /// <summary>Code that comes from Java may set the header itself.</summary>
    [Fact, Parity("KP-RES-03")]
    public async Task The_tag_can_be_given_as_a_header()
    {
        var canary = _network.Listen("h1", Provider());
        _table.Update(Shop, [Instance("h1") with { Tag = "canary" }]);

        using (CallContext.Current.With("com.kepler.host.host.tag", "canary").Use())
        {
            await Client(("com.kepler.host.host.tag", "other")).EchoAsync("x", Cancel);
        }

        Assert.Equal("canary", Assert.Single(canary.Requests).Head.Headers["com.kepler.host.host.tag"]);
    }

    [Fact, Parity("KP-RES-03")]
    public async Task An_empty_tag_takes_the_place_of_any_other()
    {
        var plain = Provide("h1");
        using (new CallContext { Tag = "" }.With("com.kepler.host.host.tag", "canary").Use())
        {
            await Client(("com.kepler.host.host.tag", "other")).EchoAsync("x", Cancel);
        }

        Assert.False(Assert.Single(plain.Requests).Head.Headers.ContainsKey("com.kepler.host.host.tag"));
    }

    /// <summary>A node that is about to stop has no weight.</summary>
    [Fact, Parity("KP-RES-01")]
    public async Task An_instance_without_weight_gets_no_repeated_calls_either()
    {
        var (busy, idle) = (_network.Listen("h1", Provider((_, _) => Failure(FailureCode.Unavailable))), _network.Listen("h2", Provider()));
        _table.Update(Shop, [Instance("h1"), Instance("h2") with { Weight = 0 }]);
        await UntilAsync(() => busy.Connections == 1 && idle.Connections == 1);

        await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel));

        Assert.Empty(idle.Requests);
    }

    /// <summary>The provider has seen nothing of it, so nothing speaks against another one.</summary>
    [Fact, Parity("KP-RES-12", "KP-RES-06")]
    public async Task A_call_that_still_waits_to_be_sent_goes_elsewhere_when_its_connection_ends()
    {
        var provider = Provide("h1");
        provider.Block();
        var call = _shop.EchoAsync("x", Cancel);
        await UntilAsync(() => Pending() == 1);
        _network.Refuse("h1");
        var next = Provide("h2", others: ["h1"]);
        await UntilAsync(() => next.Connections == 1);

        provider.Break();

        Assert.Equal("x", await call.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        Assert.Single(next.Requests);
    }

    [Theory, Parity("KP-RES-03", "KP-RES-06")]
    [InlineData("canary")]
    [InlineData("canary,beta")]
    public async Task If_the_instances_with_the_wanted_tag_refuse_the_next_choice_gets_the_call(string tag)
    {
        var (canary, beta, plain) = (_network.Listen("h1", Provider((_, _) => Failure(FailureCode.Unavailable))), _network.Listen("h2", Provider()), _network.Listen("h3", Provider()));
        _table.Update(Shop, [Instance("h1") with { Tag = "canary" }, Instance("h2") with { Tag = "beta" }, Instance("h3")]);
        await UntilAsync(() => canary.Connections + beta.Connections + plain.Connections == 3);

        using (new CallContext { Tag = tag }.Use())
        {
            Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
        }

        Assert.Single(canary.Requests);
        Assert.Single((tag == "canary" ? plain : beta).Requests);
    }

    [Fact, Parity("KP-RES-13")]
    public async Task What_one_call_carries_does_not_reach_another()
    {
        var provider = Provide("h1");

        await Task.WhenAll(Enumerable.Range(0, 50).Select(async number =>
        {
            await Task.Yield();
            using (CallContext.Current.With("user", $"{number}").Use())
            {
                await _shop.EchoAsync($"{number}", Cancel);
            }

            await _shop.EchoAsync("none", Cancel);
        }));

        var requests = provider.Requests.ToList();
        Assert.Equal(50, requests.Count(request => !request.Head.Headers.ContainsKey("user")));
        Assert.Equal(50, requests.Select(request => request.Head.Headers.GetValueOrDefault("user")).OfType<string>().Distinct().Count());
        Assert.Empty(CallContext.Current.Headers);
    }

    [Fact, Parity("KP-WIRE-13")]
    public async Task A_request_over_the_limit_is_refused_before_it_is_sent()
    {
        _network.MaxPayload = 1000;
        var provider = Provide("h1");
        var started = Stopwatch.StartNew();

        var failure = await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync(new string('x', 1000), Cancel));

        Assert.Equal(FailureCode.ResourceExhausted, failure.Code);
        Assert.InRange(started.ElapsedMilliseconds, 0, RetryInterval * 5);
        Assert.Empty(provider.Requests);
        Assert.Equal("small", await _shop.EchoAsync("small", Cancel));
    }

    [Fact, Parity("KP-RES-11")]
    public async Task A_lost_connection_is_replaced_after_growing_pauses()
    {
        var provider = Provide("h1");
        await _shop.EchoAsync("x", Cancel);
        _network.Refuse("h1");
        provider.Break();
        await UntilAsync(() => _network.Attempts.Count >= 8);

        // From 20 ms to 80 ms, of which half is random. BackoffTests check the numbers. The clock of a pause has ticks of some ms
        var pauses = _network.Attempts.Skip(1).Zip(_network.Attempts.Skip(2), (one, next) => (next.At - one.At).TotalMilliseconds).ToList();
        Assert.InRange(pauses.Skip(3).Min(), 30, 1000);

        _network.Listen("h1", provider);
        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
    }

    /// <summary>S5a-3, by Java's setting. Attempts after the first use up no turn, even once every instance has been tried.</summary>
    [Fact, Parity("KP-RES-02")]
    public async Task Calls_take_turns_if_the_setting_says_so()
    {
        var refuses = false;
        var asked = new ConcurrentQueue<string>();
        foreach (var host in (string[])["h1", "h2", "h3"])
        {
            _network.Listen(host, Provider((_, text) =>
            {
                asked.Enqueue(host);
                return refuses ? Failure(FailureCode.ResourceExhausted) : Task.FromResult<FakeReply?>(Text(text));
            }));
        }

        Know("h1", "h2", "h3");
        await UntilAsync(() => _table.Active(Shop)!.Count == 3);
        var shop = Client(("com.kepler.host.impl.defaulthostcontext.routing", "roundrobin"));
        for (var round = 0; round < 3; round++)
        {
            asked.Clear();
            refuses = true;
            await Assert.ThrowsAsync<KeplerException>(() => shop.EchoAsync("x", Cancel));
            refuses = false;
            Assert.InRange(asked.Count, 4, int.MaxValue);
            var turns = asked.Take(1).ToList();
            asked.Clear();
            for (var call = 0; call < 14; call++)
            {
                await shop.EchoAsync("x", Cancel);
            }

            // Each weighs 5, so any 15 turns are 5 for each
            Assert.Equal([5, 5, 5], turns.Concat(asked).CountBy(host => host).Select(host => host.Value));
        }
    }

    /// <summary>S5a-4: neither tags nor weights matter for it, and it belongs to nothing but this call.</summary>
    [Fact, Parity("KP-RES-05")]
    public async Task A_call_for_one_instance_reaches_no_other()
    {
        FakeProvider[] providers = [Provide("h1"), Provide("h2"), Provide("h3")];
        _table.Update(Shop, [Instance("h1"), Instance("h2") with { Weight = 0, Tag = "canary" }, Instance("h3")]);
        await UntilAsync(() => _table.Active(Shop)!.Count == 3);

        using (new CallContext { Instance = "h2", Tag = "other" }.Use())
        {
            for (var call = 0; call < 20; call++)
            {
                await _shop.EchoAsync("x", Cancel);
            }
        }

        Assert.Equal([0, 20, 0], providers.Select(provider => provider.Requests.Count));
        await _shop.EchoAsync("x", Cancel);
        Assert.Equal(20, providers[1].Requests.Count);
    }

    [Theory, Parity("KP-RES-05")]
    [InlineData(null)]
    [InlineData(FailureCode.ResourceExhausted)]
    [InlineData(FailureCode.Unavailable)]
    public async Task A_call_for_an_instance_that_cannot_take_it_goes_nowhere_else(FailureCode? reply)
    {
        var isThere = reply is not null;
        var other = Provide("h1");
        var wanted = Provide("h2", (_, _) => Failure(reply!.Value));
        Know(isThere ? ["h1", "h2"] : ["h1"]);
        await UntilAsync(() => _table.Active(Shop)!.Count == (isThere ? 2 : 1));

        using var context = new CallContext { Instance = "h2" }.Use();
        var failure = await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("x", Cancel));

        Assert.Equal(reply ?? FailureCode.Unavailable, failure.Code);
        Assert.Empty(other.Requests);
        if (isThere)
        {
            Assert.InRange(wanted.Requests.Count, 2, (RetryTime / RetryInterval) + 1);
        }
        else
        {
            Assert.Contains("'h2'", failure.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>S5a-4.</summary>
    [Fact, Parity("KP-REG-14")]
    public async Task A_blocked_instance_gets_no_connection()
    {
        await using var table = new InstanceTable(_connections with { Blocked = new HashSet<string> { "h1" } });
        _network.Listen("h1", Provider());
        _network.Listen("h10", Provider());

        table.Update(Shop, [Instance("h1"), Instance("h10")]);
        await UntilAsync(() => table.Active(Shop) is { Count: > 0 });

        Assert.Equal(["h10"], _network.Attempts.Select(attempt => attempt.Host));
        Assert.Equal([(Shop, 1, 1)], table.Known);
    }

    [Theory, Parity("KP-RES-08")]
    [InlineData("echo", 5000, "true", "true")]
    [InlineData("echo", 5000, "false", "true")]
    [InlineData("echo", 5000, "true", "false")]
    // Java overflows here, and its providers never answer
    [InlineData("echo", 0, "true", "true")]
    // Nobody waits for it
    [InlineData("log", 5000, "true", "true")]
    public async Task A_call_says_how_much_time_it_has(string operation, int timeout, string budget, string forJava)
    {
        var provider = Provide("h1");
        var shop = Client(("com.kepler.ack.impl.ackfuture.timeout", $"{timeout}"), ("com.kepler.ack.impl.ackfuture.budget", budget), ("com.kepler.ack.impl.ackfuture.timeout_propagate", forJava));
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await (operation == "log" ? shop.LogAsync("x") : shop.EchoAsync("x", Cancel));

        await UntilAsync(() => !provider.Requests.IsEmpty);
        var headers = provider.Requests.Single().Head.Headers;
        var isLimited = operation == "echo" && timeout > 0;
        Assert.Equal(isLimited && budget == "true", headers.TryGetValue("kepler.budget", out var sent));
        if (sent is not null)
        {
            Assert.EndsWith(";h1", sent, StringComparison.Ordinal);
            Assert.InRange(int.Parse(sent[..^3], System.Globalization.CultureInfo.InvariantCulture), 1000, 5000);
        }

        Assert.Equal(isLimited && forJava == "true", headers.TryGetValue("com.kepler.ack.impl.ackfuture.timeout_propagate", out var deadline));
        if (deadline is not null)
        {
            Assert.InRange(long.Parse(deadline, System.Globalization.CultureInfo.InvariantCulture), before + 4990, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5010);
        }
    }

    [Fact, Parity("KP-RES-11")]
    public async Task An_instance_that_cannot_be_reached_does_not_delay_the_others()
    {
        foreach (var number in Enumerable.Range(1, 49))
        {
            _network.Silent[$"h{number}"] = true;
        }

        _network.Listen("h50", Provider());
        _table.Update(Shop, [.. Enumerable.Range(1, 50).Select(number => Instance($"h{number}"))]);

        // Fails after RetryTime if the connections are opened one after another
        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
    }

    /// <summary>Such as an operating system that has no more file descriptors.</summary>
    [Fact, Parity("KP-RES-11")]
    public async Task A_failure_that_nobody_expected_does_not_end_the_attempts()
    {
        _network.Broken["h1"] = new InvalidOperationException("no more descriptors");
        Provide("h1");
        await UntilAsync(() => _network.Attempts.Count >= 2);
        Assert.Equal("no more descriptors", _failures.First().Failure.Message);

        _network.Broken.Clear();

        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
    }

    /// <summary>One report for each time it goes away, however many attempts follow.</summary>
    [Fact, Parity("KP-RES-11")]
    public async Task An_instance_that_cannot_be_reached_is_reported_once()
    {
        Know("h1");
        await UntilAsync(() => _network.Attempts.Count >= 5);

        Assert.Equal("h1", Assert.Single(_failures).Instance.Host);
        Assert.Empty(_recoveries);
    }

    [Fact, Parity("KP-RES-11")]
    public async Task Each_recovery_is_reported_and_so_is_each_loss_after_it()
    {
        Know("h1");
        await UntilAsync(() => _failures.Count == 1);
        for (var round = 1; round <= 2; round++)
        {
            var provider = Provide("h1");
            await UntilAsync(() => _recoveries.Count == round);
            _network.Refuse("h1");
            provider.Break();
            await UntilAsync(() => _failures.Count == round + 1);
        }
    }

    /// <summary>Such as a load balancer without anything behind it.</summary>
    [Fact, Parity("KP-RES-11")]
    public async Task A_connection_that_ends_at_once_is_no_recovery()
    {
        _network.Listen("h1", Provider()).HangsUp = true;
        Know("h1");
        await UntilAsync(() => _network.Attempts.Count > 5);

        Assert.Single(_failures);
        Assert.Empty(_recoveries);
    }

    [Fact, Parity("KP-RES-11")]
    public async Task An_observer_that_fails_changes_nothing()
    {
        _observerFails = true;
        Know("h1");
        await UntilAsync(() => _network.Attempts.Count >= 3);

        var provider = Provide("h1");
        await UntilAsync(() => _recoveries.Count == 1);

        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
        Assert.Equal(1, provider.Connections);
    }

    /// <summary>A refusal that takes longer than the longest pause is not a connection that lasted.</summary>
    [Fact, Parity("KP-RES-11")]
    public async Task Pauses_grow_for_an_instance_that_does_not_answer_too()
    {
        _network.RefusalTime = TimeSpan.FromMilliseconds(100);
        Know("h1");
        await UntilAsync(() => _network.Attempts.Count >= 7);

        // At least 40 of the 80 ms, less what timers are early. Without growth, at most 20
        var pauses = _network.Attempts.Skip(3).Zip(_network.Attempts.Skip(4), (one, next) => (next.At - one.At).TotalMilliseconds).ToList();
        Assert.InRange(pauses.Min(), 130, 1000);
    }

    [Fact]
    public async Task An_instance_that_leaves_gets_no_new_calls_and_still_answers_the_old_ones()
    {
        var gate = new TaskCompletionSource();
        var leaving = Provide("h1", async (_, text) =>
        {
            await gate.Task;
            return Text(text);
        });
        var old = _shop.EchoAsync("old", Cancel);
        await UntilAsync(() => leaving.Requests.Count == 1);

        var staying = Provide("h2");
        for (var round = 0; round < 10; round++)
        {
            Assert.Equal("new", await _shop.EchoAsync("new", Cancel));
        }

        Assert.Single(leaving.Requests);
        Assert.Equal((1, 1), (leaving.Connections, staying.Connections));
        gate.SetResult();
        Assert.Equal("old", await old);
        await UntilAsync(() => leaving.Connections == 0);
    }

    [Fact]
    public async Task Two_services_of_one_process_share_a_connection()
    {
        var provider = Provide("h1");
        await _shop.EchoAsync("x", Cancel);

        _table.Update(new ServiceKey("a.Other", "1"), [Instance("h1") with { Service = new("a.Other", "1") }]);
        _table.Update(Shop, []);
        await Task.Delay(100, Cancel);

        Assert.Equal(1, provider.Connections);
        Assert.Single(_network.Attempts);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)9)]
    public async Task A_frame_that_names_no_call_ends_the_connection(byte serial)
    {
        var provider = Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);
        var call = _shop.EchoAsync("x", Cancel);
        await UntilAsync(() => provider.Requests.Count == 1);

        provider.Push(new Frame(serial, new byte[] { 1, 2, 3 }));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => call);
        Assert.Equal(FailureCode.ConnectionLost, failure.Code);
        Assert.IsType<PayloadException>(failure.InnerException);
    }

    [Fact]
    public async Task A_result_of_another_type_fails_that_call_only()
    {
        Provide("h1", (request, text) => Task.FromResult<FakeReply?>(text == "wrong" ? FakeReply.Result(_catalogue.Types.Shape(typeof(int)), 5) : Text(text)));

        Assert.Equal(FailureCode.Internal, (await Assert.ThrowsAsync<KeplerException>(() => _shop.EchoAsync("wrong", Cancel))).Code);
        Assert.Equal("x", await _shop.EchoAsync("x", Cancel));
        Assert.Single(_network.Attempts);
    }

    [Fact]
    public async Task The_end_of_the_node_fails_what_is_still_waiting()
    {
        var provider = Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);
        var call = _shop.EchoAsync("x", Cancel);
        await UntilAsync(() => provider.Requests.Count == 1);

        await _table.DisposeAsync();

        Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        Assert.Equal(0, provider.Connections);
    }

    /// <summary>The provider had left the registry, but its call was still running.</summary>
    [Fact]
    public async Task The_end_of_the_node_does_not_wait_for_an_instance_that_is_leaving()
    {
        var provider = Provide("h1", (_, _) => new TaskCompletionSource<FakeReply?>().Task);
        var call = _shop.EchoAsync("x", Cancel);
        await UntilAsync(() => provider.Requests.Count == 1);
        Know();

        await _table.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Cancel);

        Assert.Equal(FailureCode.ConnectionLost, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        Assert.Equal(0, provider.Connections);
    }

    private static ServiceKey Shop => new("a.Shop", "1");

    private static Instance Instance(string host) => new(Shop, new InstanceId(host, 9876, "1", host)) { Weight = 5 };

    private FakeReply Text(string? value) => FakeReply.Result(_catalogue.Types.Shape(typeof(string)), value);

    private static Task<FakeReply?> Failure(FailureCode code) => Task.FromResult<FakeReply?>(FakeReply.Failure(new RemoteFailure(RemoteFailure.KeplerRemoteException, "no", code.ToWire())));

    private int Pending() => _table.Active(Shop)!.Sum(candidate => candidate.Link.Pending.Count);

    private FakeProvider Provider(Func<ScannedRequest, string?, Task<FakeReply?>>? answer = null) => new(_ => _codec, (_, request, payload) =>
    {
        var parameters = request.ArgumentTypes.Select(_ => _catalogue.Types.Shape(typeof(string))).ToList();
        var text = _codec.ReadArguments(payload, parameters).Cast<string?>().FirstOrDefault();
        return answer?.Invoke(request, text) ?? Task.FromResult<FakeReply?>(request.Head.Operation switch
        {
            "count" => FakeReply.Result(_catalogue.Types.Shape(typeof(int)), 7),
            "buy" => FakeReply.Result(null, null),
            _ => Text(text),
        });
    });

    private FakeProvider Provide(string host, Func<ScannedRequest, string?, Task<FakeReply?>>? answer = null, string[]? others = null)
    {
        var provider = _network.Listen(host, Provider(answer));
        Know([host, .. others ?? []]);
        return provider;
    }

    private void Know(params string[] hosts) => _table.Update(Shop, [.. hosts.Select(Instance)]);

    private IShop Client(params (string Key, string Value)[] settings) => (IShop)ServiceProxy.Create(
        _catalogue.Contracts.Single(),
        new CallInvoker(_table, _codec, _connections, new Settings(((string Key, string Value)[])
        [
            ("com.kepler.invoker.impl.actualinvoker.interval", $"{RetryInterval}"), ("com.kepler.invoker.impl.actualinvoker.timeout", $"{RetryTime}"), .. settings,
        ] is var all ? all.Select(entry => KeyValuePair.Create(entry.Key, entry.Value)) : []), _ => null, new NodeTelemetry(new Meter("test"))));

    private sealed class Observer(CallTests test) : IConnectionObserver
    {
        public void Connected(InstanceId instance)
        {
            test._recoveries.Enqueue(instance);
            MayFail();
        }

        public void Lost(InstanceId instance, Exception failure)
        {
            test._failures.Enqueue((instance, failure));
            MayFail();
        }

        private void MayFail()
        {
            if (test._observerFails)
            {
                throw new InvalidOperationException("The disk is full");
            }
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
