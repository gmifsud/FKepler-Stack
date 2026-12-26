using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hosting;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Serving;
using Kepler.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>Nodes as an application builds them, on a transport and a registry within the process.</summary>
public sealed class ServingNodeTests : IAsyncDisposable
{
    private const string TokenIsOn = "com.kepler.token.impl.accesstokencontext.enabled";
    private const string Token = "com.kepler.token.impl.accesstokencontext.token_profile";
    private const string ConnectTokenIsOn = "com.kepler.token.impl.connecttokencontext.enabled";

    private readonly MemoryTransport _transport = new();
    private readonly InMemoryRegistry.Store _store = new();
    private readonly List<Node> _nodes = [];

    [KeplerService("a.Greeter", Version = "1")]
    public interface IGreeter
    {
        Task<string?> GreetAsync(string? name, CancellationToken cancellationToken = default);

        Task<Card> SignAsync(Card card);

        [KeplerFault(typeof(ShyException))]
        Task<string> FailAsync(string how);

        Task<string> WaitAsync(string value, CancellationToken cancellationToken = default);

        Task<string> BlockAsync();

        [KeplerOneWay]
        Task NoteAsync(string how);
    }

    [KeplerService("a.Reader", Version = "1")]
    public interface IReader
    {
        Task<string> ReadAsync();
    }

    [KeplerType("a.Card")]
    public class Card
    {
        public string? Text { get; set; }
    }

    [KeplerType("a.Shy")]
    public class ShyException(string? message) : Exception(message);

    private sealed class Reader : IReader
    {
        public Task<string> ReadAsync() => Task.FromResult("read");
    }

    [KeplerQueue(Max = 2, Queue = 1)]
    private sealed class SlowReader(Book book) : IReader
    {
        public async Task<string> ReadAsync()
        {
            Interlocked.Increment(ref book.Reading);
            await book.Finish.Task;
            return "slow";
        }
    }

    [KeplerQueue]
    private sealed class QueuedReader(Book book) : IReader
    {
        public Task<string> ReadAsync() => new SlowReader(book).ReadAsync();
    }

    [KeplerQueue(Max = 1, Queue = 1)]
    private sealed class BusyGreeter(Book book) : Greeter(book);

    private sealed class LocalReader(Book book) : IReader, IDisposable
    {
        public Task<string> ReadAsync() => Task.FromResult("local");

        public void Dispose() => Interlocked.Increment(ref book.Disposed);
    }

    /// <summary>What the instances of <see cref="Greeter"/> within one node share.</summary>
    private sealed class Book
    {
        public ConcurrentQueue<CallContext> Contexts { get; } = new();

        public ManualResetEventSlim Gate { get; } = new();

        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Reading;

        public int Created;

        public int Disposed;

        public int Waiting;

        public int Noted;
    }

    private class Greeter : IGreeter, IAsyncDisposable
    {
        private readonly Book _book;

        public Greeter(Book book)
        {
            _book = book;
            Interlocked.Increment(ref book.Created);
        }

        public Task<string?> GreetAsync(string? name, CancellationToken cancellationToken)
        {
            _book.Contexts.Enqueue(CallContext.Current);
            return Task.FromResult(name);
        }

        public Task<Card> SignAsync(Card card)
        {
            card.Text = "signed";
            return Task.FromResult(card);
        }

        public Task<string> FailAsync(string how) => throw (how == "declared" ? new ShyException("no") : new InvalidOperationException("secret"));

        public async Task<string> WaitAsync(string value, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _book.Waiting);
            while (!_book.Gate.IsSet)
            {
                await Task.Delay(5, cancellationToken);
            }

            return value;
        }

        public Task<string> BlockAsync()
        {
            _book.Gate.Wait();
            return Task.FromResult("free");
        }

        public Task NoteAsync(string how)
        {
            _book.Gate.Wait();
            Interlocked.Increment(ref _book.Noted);
            return how == "fail" ? throw new InvalidOperationException() : Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _book.Disposed);
            return ValueTask.CompletedTask;
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ServiceKey Key => new("a.Greeter", "1");

    public async ValueTask DisposeAsync()
    {
        foreach (var node in _nodes)
        {
            await node.DisposeAsync();
        }
    }

    [Fact]
    public async Task Each_call_has_its_own_scope()
    {
        var provider = await StartAsync(Provide);
        var client = await StartAsync(Call);

        Assert.Equal("a", await client.Get<IGreeter>().GreetAsync("a", Cancel));
        Assert.Equal("b", await client.Get<IGreeter>().GreetAsync("b", Cancel));

        Assert.Equal((2, 2), (provider.Get<Book>().Created, provider.Get<Book>().Disposed));
    }

    /// <summary>A client must never find a node that cannot answer yet.</summary>
    [Fact, Parity("KP-SRV-07")]
    public async Task A_service_is_published_once_the_whole_application_has_started_and_not_earlier()
    {
        var node = Create(Provide);
        var seen = await ObserveAsync();

        await node.Service.StartingAsync(Cancel);
        await node.Service.StartAsync(Cancel);
        Assert.Empty(seen());
        var port = ((IChannelListener)_transport.Listen()).Port - 1;
        await using var early = await _transport.ConnectAsync("any", port, Cancel);

        await node.Service.StartedAsync(Cancel);

        Assert.Equal(port, Assert.Single(seen()).Id.Port);
    }

    /// <summary>With ten thousand callers, what suits a client would be ten gigabytes.</summary>
    [Fact, Parity("KP-SRV-05")]
    public void Little_may_wait_to_be_sent_to_each_caller() =>
        Assert.Equal(64 * 1024, KeplerServices.ListenerOptionsFrom(new Settings([])).Connections.MaxUnsent);

    [Fact, Parity("KP-SRV-08")]
    public async Task A_node_leaves_the_registry_first_then_still_serves_then_finishes_what_it_has_begun()
    {
        var time = new ManualTime();
        var provider = Create(Provide, time: time);
        await provider.StartAsync();
        var seen = await ObserveAsync();
        // A client that does not notice what happens in the registry
        var stale = new InMemoryRegistry(new InMemoryRegistry.Store());
        await stale.PublishAsync(Assert.Single(seen()), Cancel);
        var client = Create(Call, stale, settings: (KeplerKeys.RetryTime.Name, "50"));
        await client.StartAsync();
        var old = client.Get<IGreeter>().WaitAsync("old", Cancel);
        await UntilAsync(() => provider.Get<Book>().Waiting == 1);

        var stopping = provider.Service.StoppingAsync(Cancel);
        Assert.Empty(seen());
        // Besides the deadline of the call
        await UntilAsync(() => time.Waiting == 2);
        Assert.Null(await CodeAsync(client));
        time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.Null(await CodeAsync(client));
        time.Advance(TimeSpan.FromMilliseconds(1));
        await UntilAsync(async () => await CodeAsync(client) == FailureCode.Unavailable);
        Assert.False(stopping.IsCompleted);
        provider.Get<Book>().Gate.Set();

        Assert.Equal("old", await old);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    [Fact, Parity("KP-SRV-08")]
    public async Task Replacing_a_node_under_load_fails_no_call()
    {
        var old = await StartAsync(Provide, (KeplerKeys.WithdrawalGrace.Name, "50"));
        var client = await StartAsync(Call);
        using var enough = new CancellationTokenSource();
        var callers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            var calls = 0;
            for (; !enough.IsCancellationRequested; calls++)
            {
                Assert.Equal("x", await client.Get<IGreeter>().GreetAsync("x", Cancel));
            }

            return calls;
        }, Cancel)).ToList();

        for (var round = 0; round < 5; round++)
        {
            var next = await StartAsync(Provide, (KeplerKeys.WithdrawalGrace.Name, "50"));
            await Task.Delay(50, Cancel);
            await old.StopAsync();
            old = next;
        }

        await enough.CancelAsync();
        Assert.All(await Task.WhenAll(callers), calls => Assert.NotEqual(0, calls));
    }

    /// <summary>The host gives its services only so much time to stop.</summary>
    [Fact, Parity("KP-SRV-08")]
    public async Task A_host_that_cannot_wait_any_longer_ends_the_calls_at_once()
    {
        var provider = await StartAsync(Provide, (KeplerKeys.WithdrawalGrace.Name, "60000"), (KeplerKeys.DrainTimeout.Name, "60000"));
        var client = await StartAsync(Call);
        var call = client.Get<IGreeter>().WaitAsync("x", Cancel);
        await UntilAsync(() => provider.Get<Book>().Waiting == 1);
        using var enough = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await provider.Service.StoppingAsync(enough.Token).WaitAsync(TimeSpan.FromSeconds(5), Cancel);

        Assert.Equal(FailureCode.Internal, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        // It did as it was told
        Assert.Empty(provider.Get<Failures>().Seen);
    }

    /// <summary>For example because ZooKeeper is down.</summary>
    [Fact, Parity("KP-SRV-08")]
    public async Task A_node_that_cannot_leave_the_registry_still_finishes_its_calls()
    {
        var time = new ManualTime();
        var provider = Create(Provide, new Stuck(new InMemoryRegistry(_store)), time, (KeplerKeys.WithdrawalGrace.Name, "0"));
        await provider.StartAsync();
        var client = await StartAsync(Call);
        var call = client.Get<IGreeter>().WaitAsync("x", Cancel);
        await UntilAsync(() => provider.Get<Book>().Waiting == 1);

        var stopping = provider.StopAsync();
        // Besides the deadline of the call
        await UntilAsync(() => time.Waiting == 2);
        Assert.Null(await CodeAsync(client));
        time.Advance(TimeSpan.FromSeconds(3));
        await UntilAsync(async () => await CodeAsync(client) == FailureCode.Unavailable);
        provider.Get<Book>().Gate.Set();

        Assert.Equal("x", await call);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    /// <summary>For example because another part of the application failed when it had already been published.</summary>
    [Fact, Parity("KP-SRV-08")]
    public async Task A_node_that_ends_without_having_been_stopped_leaves_the_registry_and_finishes_its_calls()
    {
        var provider = await StartAsync(Provide);
        var client = await StartAsync(Call, (KeplerKeys.RetryTime.Name, "50"));
        var seen = await ObserveAsync();
        var call = client.Get<IGreeter>().WaitAsync("x", Cancel);
        await UntilAsync(() => provider.Get<Book>().Waiting == 1);
        var book = provider.Get<Book>();

        var ending = provider.EndAsync();
        await UntilAsync(() => seen().Count == 0);
        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => client.Get<IGreeter>().GreetAsync("x", Cancel))).Code);
        Assert.False(ending.IsCompleted);
        book.Gate.Set();

        Assert.Equal("x", await call);
        await ending.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    [Theory, Parity("KP-SRV-08", "KP-INV-05")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_stop_waits_for_the_one_way_calls_that_the_node_has_made_to_itself(string local)
    {
        var node = await StartAsync(Both, (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.WithdrawalGrace.Name, "0"));
        await node.Get<IGreeter>().NoteAsync("note");
        await UntilAsync(() => node.Get<Book>().Created == 1);

        var stopping = node.StopAsync();
        await Task.Delay(50, Cancel);
        Assert.False(stopping.IsCompleted);
        node.Get<Book>().Gate.Set();

        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        Assert.Equal(1, node.Get<Book>().Noted);
    }

    [Fact, Parity("KP-REG-13")]
    public async Task Versions_and_aliases_can_be_combined()
    {
        await StartAsync(kepler => kepler.Serve<IGreeter, Greeter>(versions: ["1", "2"], aliases: ["a.Old"]), (KeplerKeys.AliasVersion.Name, "0"), (KeplerKeys.AliasCatalog.Name, "legacy"));

        foreach (var key in (ServiceKey[])[Key, new("a.Greeter", "2"), new("a.Old", "0", "legacy")])
        {
            Assert.Single((await ObserveAsync(key))());
        }
    }

    [Theory, Parity("KP-SEC-01")]
    [InlineData("s3cret", null)]
    [InlineData("wrong", FailureCode.Unauthenticated)]
    [InlineData(null, FailureCode.Unauthenticated)]
    public async Task A_service_with_an_access_token_answers_only_who_sends_it(string? token, FailureCode? expected)
    {
        await StartAsync(Provide, (TokenIsOn, "true"), (Token, "s3cret"));
        var client = await StartAsync(Call, token is null ? [] : [(TokenIsOn, "true"), (Token, token)]);

        Assert.Equal(expected, await CodeAsync(client));
    }

    [Fact, Parity("KP-SEC-01")]
    public async Task Each_profile_has_its_own_access_token()
    {
        (string, string)[] settings = [(KeplerKeys.ProfilesEnabled.Name, "true"), (TokenIsOn, "true"), ("one." + Token, "1"), ("two." + Token, "2")];
        await StartAsync(kepler => kepler.Serve<IGreeter, Greeter>("one").Serve<IReader, Reader>("two"), settings);
        var client = await StartAsync(kepler => kepler.AddClient<IGreeter>("one").AddClient<IReader>("one"), settings);

        Assert.Null(await CodeAsync(client));
        Assert.Equal(FailureCode.Unauthenticated, (await Assert.ThrowsAsync<KeplerException>(() => client.Get<IReader>().ReadAsync())).Code);
    }

    /// <summary>Java lets everybody in then.</summary>
    [Theory, Parity("KP-SEC-01")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_node_with_access_tokens_and_no_secret_does_not_start(bool provides) =>
        Assert.Equal(Token, (await Assert.ThrowsAsync<InvalidSettingException>(() => StartAsync(provides ? Provide : Call, (TokenIsOn, "true")))).Key);

    [Theory, Parity("KP-SEC-02")]
    [InlineData(true, true, null)]
    [InlineData(true, false, FailureCode.Unauthenticated)]
    [InlineData(false, false, null)]
    [InlineData(false, true, null)]
    public async Task The_connect_token_is_checked_if_callers_can_know_it(bool published, bool sent, FailureCode? expected)
    {
        await StartAsync(Provide, (ConnectTokenIsOn, "true"), (KeplerKeys.PublishToken.Name, $"{published}"));
        var client = await StartAsync(Call, (ConnectTokenIsOn, $"{sent}"));

        Assert.Equal(expected, await CodeAsync(client));
    }

    [Theory, Parity("KP-SEC-03")]
    [InlineData("service", "true", "", FailureCode.PermissionDenied)]
    [InlineData("service", "false", "", null)]
    [InlineData("complex", "false", "10.0.0.0/8", null)]
    [InlineData("default", "true", "", null)]
    public async Task A_rule_can_refuse_a_service_to_its_callers(string rule, string service, string addresses, FailureCode? expected)
    {
        await StartAsync(
            Provide,
            (KeplerKeys.RejectEnabled.Name, "true"), (KeplerKeys.RejectRule.Name, rule), (KeplerKeys.RejectService.Name, service), (KeplerKeys.RejectAddress.Name, addresses));
        var client = await StartAsync(Call);

        Assert.Equal(expected, await CodeAsync(client));
    }

    /// <summary>The fake transport gives no address, so every address rule applies to it.</summary>
    [Theory, Parity("KP-SEC-03")]
    [InlineData("address", FailureCode.Unavailable, FailureCode.ConnectionLost)]
    [InlineData("default", FailureCode.PermissionDenied)]
    public async Task An_address_is_refused_a_connection_only_if_no_service_is_left_for_it(string readerRule, params FailureCode[] expected)
    {
        await StartAsync(
            kepler => kepler.Serve<IGreeter, Greeter>().Serve<IReader, Reader>("reader"),
            (KeplerKeys.ProfilesEnabled.Name, "true"), (KeplerKeys.RejectEnabled.Name, "true"), (KeplerKeys.RejectRule.Name, "address"), (KeplerKeys.RejectAddress.Name, "10.0.0.0/8"),
            ("reader." + KeplerKeys.RejectRule.Name, readerRule));
        var client = await StartAsync(kepler => kepler.AddClient<IGreeter>().AddClient<IReader>(), (KeplerKeys.RetryTime.Name, "100"));

        Assert.Contains(Assert.NotNull(await CodeAsync(client)), expected);
        if (readerRule == "default")
        {
            Assert.Equal("read", await client.Get<IReader>().ReadAsync());
        }
    }

    [Theory, Parity("KP-SEC-03")]
    [InlineData("10.0.0.0/8", "11.0.0.0/8", false)]
    [InlineData("10.0.0.0/8", "10.0.0.1", true)]
    public void A_peer_that_some_service_accepts_may_connect(string greeter, string reader, bool isRefused)
    {
        var node = Create(
            kepler => kepler.Serve<IGreeter, Greeter>().Serve<IReader, Reader>("reader"), null, null,
            (KeplerKeys.ProfilesEnabled.Name, "true"), (KeplerKeys.RejectEnabled.Name, "true"), (KeplerKeys.RejectRule.Name, "address"),
            (KeplerKeys.RejectAddress.Name, greeter), ("reader." + KeplerKeys.RejectAddress.Name, reader));

        Assert.Equal(isRefused, node.Get<Exports>().RefusesConnection()!("10.0.0.1:5000"));
    }

    [Theory]
    [InlineData("com.kepler.connection.impl.defaultserver.binding", "example.org")]
    [InlineData("com.kepler.host.impl.serverhost.port", "70000")]
    [InlineData("com.kepler.host.impl.serverhost.range", "0")]
    [InlineData("com.kepler.connection.impl.resourcehandler.resources", "0")]
    [InlineData("com.kepler.connection.impl.defaultserver.max_requests", "0")]
    [InlineData("com.kepler.connection.impl.defaultserver.max_buffered", "1000")]
    [InlineData("com.kepler.connection.impl.defaultserver.frame_timeout", "0")]
    [InlineData("com.kepler.main.impl.start.demote_waiting", "-1")]
    [InlineData("com.kepler.main.impl.start.drain_timeout", "-1")]
    [InlineData("com.kepler.connection.reject.defaultrejectcontext.reject", "mine")]
    public async Task A_setting_that_cannot_work_is_named_when_the_node_starts(string key, string value)
    {
        var node = Create(Provide, null, null, realNetwork: true, (KeplerKeys.RejectEnabled.Name, "true"), (key, value));

        Assert.Equal(key, (await Assert.ThrowsAsync<InvalidSettingException>(node.StartAsync)).Key);
    }

    [Fact, Parity("KP-INV-05")]
    public async Task A_call_to_a_service_of_the_same_node_needs_no_other_node()
    {
        var node = await StartAsync(Both, (KeplerKeys.Import.Name, "false"));
        var card = new Card();

        // Neither is copied, as in Java
        Assert.Same(card, await node.Get<IGreeter>().SignAsync(card));
        Assert.Equal((1, 1), (node.Get<Book>().Created, node.Get<Book>().Disposed));
    }

    [Theory, Parity("KP-INV-12", "KP-INV-13")]
    [InlineData("true", "false", "false", "read")]
    [InlineData("false", "false", "false", null)]
    [InlineData("false", "true", "false", "local")]
    // Although the node could answer them itself
    [InlineData("true", "false", "true", "local")]
    public async Task A_fallback_of_the_application_answers_if_the_settings_say_so(string isThere, string mock, string demote, string? expected)
    {
        var node = await StartAsync(
            kepler => (isThere == "true" ? kepler.Serve<IReader, Reader>() : kepler).AddClient<IReader>().AddFallback<IReader, LocalReader>(),
            (KeplerKeys.FallbackEnabled.Name, mock), (KeplerKeys.DemoteEnabled.Name, "true"), (KeplerKeys.Demote.Name, demote),
            // The call's own time ends first, and still nothing has run
            (KeplerKeys.CallTimeout.Name, isThere == "true" ? "10000" : "100"), (KeplerKeys.RetryTime.Name, "5000"));

        var failure = await Record.ExceptionAsync(async () => Assert.Equal(expected, await node.Get<IReader>().ReadAsync()));

        Assert.Equal(expected is null ? FailureCode.Unavailable : null, (failure as KeplerException)?.Code);
        // Each call has its own scope, as for a service
        Assert.Equal(expected == "local" ? 1 : 0, node.Get<Book>().Disposed);
    }

    [Fact, Parity("KP-INV-12")]
    public async Task A_fallback_that_cannot_work_stops_the_node_from_starting()
    {
        Assert.Contains("a.Reader/1 has a fallback but no client", (await Assert.ThrowsAsync<ContractException>(() => StartAsync(kepler => kepler.Serve<IReader, Reader>().AddFallback<IReader, LocalReader>()))).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ContractException>(() => StartAsync(kepler => kepler.AddClient<IReader>().AddFallback<IReader, LocalReader>().AddFallback<IReader, Reader>()));
    }

    /// <summary>S5c-1, with calls from other nodes and from the same one.</summary>
    [Theory, Parity("KP-SRV-04")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_service_that_is_full_refuses_nothing_of_another(bool isLocal)
    {
        var server = await StartAsync(
            kepler => kepler.Serve<IReader, SlowReader>().Serve<IGreeter, Greeter>().AddClient<IReader>().AddClient<IGreeter>(),
            (KeplerKeys.QueueEnabled.Name, "true"), (KeplerKeys.RetryTime.Name, "1"));
        var client = isLocal ? server : await StartAsync(kepler => kepler.AddClient<IReader>().AddClient<IGreeter>(), (KeplerKeys.RetryTime.Name, "1"), (KeplerKeys.RetryInterval.Name, "10"));
        await UntilAsync(async () => await Record.ExceptionAsync(() => client.Get<IGreeter>().GreetAsync("x", Cancel)) is null);
        // A call that finds the queue of its own node full goes there, too
        await UntilAsync(() => client.Get<InstanceTable>().Active(new ServiceKey("a.Reader", "1")) is { Count: 1 });
        var reading = Enumerable.Range(0, 3).Select(_ => client.Get<IReader>().ReadAsync()).ToList();
        var full = server.Get<ServiceExports>().Find(new ServiceKey("a.Reader", "1"))!.Limit!;
        await UntilAsync(() => server.Get<Book>().Reading == 2 && full.Waiting == 1);

        for (var call = 0; call < 20; call++)
        {
            Assert.Equal(FailureCode.ResourceExhausted, (await Assert.ThrowsAsync<KeplerException>(() => client.Get<IReader>().ReadAsync())).Code);
            Assert.NotNull(await client.Get<IGreeter>().GreetAsync("x", Cancel));
        }

        server.Get<Book>().Finish.SetResult();
        Assert.Equal(["slow", "slow", "slow"], await Task.WhenAll(reading));
        Assert.Equal((3, 0), (server.Get<Book>().Reading, full.Waiting));
        Assert.Equal("slow", await client.Get<IReader>().ReadAsync());
    }

    /// <summary>The attribute comes first, then the setting. Null for no limit at all.</summary>
    [Theory, Parity("KP-SRV-04")]
    [InlineData(typeof(SlowReader), "true", "7", "8", 2 + 1)]
    [InlineData(typeof(QueuedReader), "true", "2", "3", 2 + 3)]
    [InlineData(typeof(QueuedReader), "true", "1", "0", 1)]
    [InlineData(typeof(Reader), "true", "2", "3", null)]
    [InlineData(typeof(SlowReader), "false", "2", "3", null)]
    public async Task The_attribute_or_the_settings_say_how_many_calls_a_service_takes(Type reader, string isEnabled, string max, string queue, int? expected)
    {
        var node = Create(
            kepler => _ = reader == typeof(SlowReader) ? kepler.Serve<IReader, SlowReader>("orders") : reader == typeof(QueuedReader) ? kepler.Serve<IReader, QueuedReader>("orders") : kepler.Serve<IReader, Reader>("orders"),
            null, null,
            (KeplerKeys.ProfilesEnabled.Name, "true"), (KeplerKeys.QueueEnabled.Name, isEnabled), ("orders." + KeplerKeys.QueueRunning.Name, max), ("orders." + KeplerKeys.QueueWaiting.Name, queue));

        var limit = node.Get<ServiceExports>().All.Single().Limit;

        var places = 0;
        while (limit?.TryJoin() is not null)
        {
            places++;
        }

        Assert.Equal(expected, limit is null ? null : places);
    }

    [Theory, Parity("KP-SRV-04")]
    [InlineData("max", "0")]
    [InlineData("queue", "-1")]
    public async Task A_queue_that_cannot_work_stops_the_node_from_starting(string setting, string value) =>
        Assert.Contains($"queueexecutorimpl.{setting}", (await Assert.ThrowsAsync<InvalidSettingException>(() => StartAsync(
            kepler => kepler.Serve<IReader, QueuedReader>(),
            (KeplerKeys.QueueEnabled.Name, "true"), ($"com.kepler.queue.impl.queueexecutorimpl.{setting}", value)))).Message, StringComparison.Ordinal);

    /// <summary>S5a-4: the node does not answer what is meant for another one.</summary>
    [Fact, Parity("KP-INV-05", "KP-RES-05")]
    public async Task A_call_for_one_instance_reaches_that_one_even_from_a_node_that_serves_it_too()
    {
        var other = await StartAsync(Provide, (KeplerKeys.HostSid.Name, "other"));
        var node = await StartAsync(Both, (KeplerKeys.HostSid.Name, "node"), (KeplerKeys.RetryTime.Name, "2000"));
        async Task<(int Own, int Other)> CallAsync(string sid)
        {
            using var context = new CallContext { Instance = sid }.Use();
            await node.Get<IGreeter>().GreetAsync("x", Cancel);
            return (node.Get<Book>().Contexts.Count, other.Get<Book>().Contexts.Count);
        }

        Assert.Equal((0, 1), await CallAsync("other"));
        Assert.Equal((1, 1), await CallAsync("node"));
        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => CallAsync("nobody"))).Code);
        Assert.All(other.Get<Book>().Contexts, context => Assert.Null(context.Instance));
    }

    [Fact, Parity("KP-INV-05")]
    public async Task Local_calls_can_be_switched_off()
    {
        var node = await StartAsync(Both, (KeplerKeys.LocalCalls.Name, "false"));
        var card = new Card();

        var signed = await node.Get<IGreeter>().SignAsync(card);

        Assert.Equal(("signed", null), (signed.Text, card.Text));
    }

    [Theory, Parity("KP-INV-05", "KP-SRV-02")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_failure_is_the_same_whether_the_call_is_local_or_not(string local)
    {
        var node = await StartAsync(Both, (KeplerKeys.LocalCalls.Name, local));

        Assert.Equal("no", (await Assert.ThrowsAsync<ShyException>(() => node.Get<IGreeter>().FailAsync("declared"))).Message);
        var failure = await Assert.ThrowsAsync<KeplerException>(() => node.Get<IGreeter>().FailAsync("undeclared"));
        Assert.Equal((FailureCode.Internal, "The service failed", "com.kepler.KeplerRemoteException"), (failure.Code, failure.Message, failure.RemoteType));
        Assert.Null(failure.InnerException);
        // The caller does not learn it, so the log must
        Assert.Equal("secret", Assert.Single(node.Get<Failures>().Seen).Message);
    }

    /// <summary>It has no contract that the service would know, so it goes the way of all generic calls.</summary>
    [Fact, Parity("KP-INV-05", "KP-INV-10")]
    public async Task A_generic_call_does_not_stay_local()
    {
        var node = await StartAsync(kepler => kepler.Serve<IGreeter, Greeter>().AddGenericClient(Key), (KeplerKeys.GenericAutomatic.Name, "true"));

        var signed = await node.Get<GenericClient>().InvokeAsync(Key, "sign", new Dictionary<string, object?> { ["text"] = "x" }, Cancel);

        Assert.Equal("signed", Assert.IsType<Card>(signed).Text);
    }

    [Theory, Parity("KP-INV-10")]
    [InlineData("true", "true", true)]
    [InlineData("false", "true", false)]
    [InlineData("true", "false", false)]
    public async Task A_node_whose_operations_are_all_open_says_so(string enabled, string automatic, bool says)
    {
        var journal = new Written();
        var node = await StartAsync(kepler => kepler.Serve<IGreeter, Greeter>().AddGenericClient(Key).Services.AddLogging(logging => logging.AddProvider(journal)), (KeplerKeys.GenericEnabled.Name, enabled), (KeplerKeys.GenericAutomatic.Name, automatic));

        Assert.Equal(says, journal.Texts.Any(text => text.Contains(KeplerKeys.GenericAutomatic.Name, StringComparison.Ordinal)));
        var call = node.Get<GenericClient>().InvokeAsync(Key, "greet", ["java.lang.String"], ["x"], Cancel);
        Assert.Equal(says ? null : FailureCode.PermissionDenied, (await Record.ExceptionAsync(() => call) as KeplerException)?.Code);
    }

    [Theory, Parity("KP-INV-05")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task The_deadline_is_the_same_whether_the_call_is_local_or_not(string local)
    {
        var node = await StartAsync(Both, (KeplerKeys.LocalCalls.Name, local), (KeplerKeys.CallTimeout.Name, "200"));

        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => node.Get<IGreeter>().BlockAsync())).Code);
    }

    [Theory, Parity("KP-INV-05", "KP-RES-13")]
    [InlineData("true")]
    [InlineData("false")]
    public async Task The_context_is_the_same_whether_the_call_is_local_or_not(string local)
    {
        var node = await StartAsync(Both, (KeplerKeys.LocalCalls.Name, local), (TokenIsOn, "true"), (Token, "s3cret"), (KeplerKeys.HostTag.Name, "blue"));
        using (new CallContext { Timeout = TimeSpan.FromSeconds(9) }.With("user", "kim").Use())
        {
            await node.Get<IGreeter>().GreetAsync("x", Cancel);
        }

        var context = Assert.Single(node.Get<Book>().Contexts);
        Assert.Equal(("kim", 1, "blue", null), (context.Headers["user"], context.Headers.Count, context.Tag, context.Timeout));
    }

    [Theory, Parity("KP-INV-05", "KP-RES-03")]
    [InlineData("", "", true)]
    [InlineData("blue", "blue", true)]
    [InlineData("green,blue", "blue", true)]
    [InlineData("", "blue", false)]
    [InlineData("blue", "", false)]
    [InlineData("blue", "green,blue", false)]
    public async Task A_call_stays_local_only_if_no_other_node_could_suit_it_better(string own, string wanted, bool isLocal)
    {
        var other = await StartAsync(Provide, (KeplerKeys.HostTag.Name, wanted.Split(',')[0]));
        var node = await StartAsync(Both, (KeplerKeys.HostTag.Name, own));

        using (new CallContext { Tag = wanted }.Use())
        {
            await node.Get<IGreeter>().GreetAsync("x", Cancel);
            // Until the other node is connected, the second choice is the best one
            for (var started = Stopwatch.StartNew(); !isLocal && other.Get<Book>().Created == 0 && started.Elapsed.TotalSeconds < 5;)
            {
                await node.Get<IGreeter>().GreetAsync("x", Cancel);
            }
        }

        Assert.Equal(isLocal ? 0 : 1, other.Get<Book>().Created);
    }

    [Theory, Parity("KP-INV-05")]
    [InlineData("note")]
    [InlineData("fail")]
    public async Task A_local_one_way_call_does_not_wait_either(string how)
    {
        var node = await StartAsync(Both);

        await node.Get<IGreeter>().NoteAsync(how).WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        Assert.Equal(0, node.Get<Book>().Noted);

        node.Get<Book>().Gate.Set();
        await UntilAsync(() => node.Get<Book>() is { Noted: 1, Disposed: 1 });
    }

    /// <summary>As any other call that is refused.</summary>
    [Fact, Parity("KP-SRV-04", "KP-INV-05")]
    public async Task A_local_call_that_finds_the_queue_full_goes_to_another_node()
    {
        var other = await StartAsync(kepler => kepler.Serve<IReader, SlowReader>());
        var node = await StartAsync(
            kepler => kepler.Serve<IReader, SlowReader>().AddClient<IReader>(),
            (KeplerKeys.QueueEnabled.Name, "true"), (KeplerKeys.RetryInterval.Name, "10"));

        var reading = Enumerable.Range(0, 4).Select(_ => node.Get<IReader>().ReadAsync()).ToList();

        await UntilAsync(() => (node.Get<Book>().Reading, other.Get<Book>().Reading) == (2, 1));
        other.Get<Book>().Finish.SetResult();
        node.Get<Book>().Finish.SetResult();
        Assert.Equal(["slow", "slow", "slow", "slow"], await Task.WhenAll(reading));
        Assert.Equal((3, 1), (node.Get<Book>().Reading, other.Get<Book>().Reading));
    }

    /// <summary>Its caller does not learn of it, as with another node. So somebody else must.</summary>
    [Fact, Parity("KP-SRV-04")]
    public async Task A_local_one_way_call_that_finds_the_queue_full_is_reported()
    {
        var node = await StartAsync(kepler => kepler.Serve<IGreeter, BusyGreeter>().AddClient<IGreeter>(), (KeplerKeys.QueueEnabled.Name, "true"));

        for (var call = 0; call < 3; call++)
        {
            await node.Get<IGreeter>().NoteAsync("note").WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        }

        await UntilAsync(() => node.Get<Failures>().Refused.SequenceEqual([FailureCode.ResourceExhausted]));
        node.Get<Book>().Gate.Set();
        await UntilAsync(() => node.Get<Book>().Noted == 2 && node.Get<Admission>().Requests == 0);
        Assert.Empty(node.Get<Failures>().Seen);
    }

    [Fact, Parity("KP-SRV-04")]
    public async Task A_local_call_that_waits_leaves_when_its_time_is_up()
    {
        var node = await StartAsync(kepler => kepler.Serve<IReader, SlowReader>().AddClient<IReader>(), (KeplerKeys.QueueEnabled.Name, "true"));
        var limit = node.Get<ServiceExports>().All.Single().Limit!;
        var reading = new[] { node.Get<IReader>().ReadAsync(), node.Get<IReader>().ReadAsync() };
        await UntilAsync(() => node.Get<Book>().Reading == 2);
        using (new CallContext { Timeout = TimeSpan.FromSeconds(1) }.Use())
        {
            var waits = node.Get<IReader>().ReadAsync();
            await UntilAsync(() => limit.Waiting == 1);
            Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => waits)).Code);
        }

        await UntilAsync(() => limit.Waiting == 0);
        node.Get<Book>().Finish.SetResult();
        await Task.WhenAll(reading);
        Assert.Equal(2, node.Get<Book>().Reading);
    }

    [Fact]
    public void What_a_stranger_sends_neither_fills_the_log_nor_forges_a_line_of_it()
    {
        Assert.Equal("a?b?c", PeerText.Shown("a\nb\rc"));
        Assert.Equal(300, PeerText.Shown(new string('x', 5000)).Length);

        var written = new Written();
        var log = new ServerLog(written);
        var strange = "x\nERROR forged" + new string('x', 5000);
        var head = new RequestHead(new ServiceKey(strange, strange), strange, default, new Dictionary<string, string?>());
        log.RequestRefused("peer", head, FailureCode.NotFound, "reason", null);
        log.RequestRefused("peer", head, FailureCode.InvalidArgument, "reason", new PayloadException($"{strange} is not registered"));
        log.RequestLost("peer", new PayloadException(strange));

        Assert.Equal(3, written.Texts.Count);
        Assert.All(written.Texts, text => Assert.DoesNotContain("\nERROR", text, StringComparison.Ordinal));
        // Two texts of 300 characters at most, and what the log says itself
        Assert.All(written.Texts, text => Assert.InRange(text.Length, 1, 800));
    }

    [Fact, Parity("KP-SRV-04", "KP-INV-05")]
    public async Task A_local_call_that_finds_the_queue_full_fails_if_there_is_nowhere_else()
    {
        var node = await StartAsync(kepler => kepler.Serve<IGreeter, BusyGreeter>().AddClient<IGreeter>(), (KeplerKeys.QueueEnabled.Name, "true"), (KeplerKeys.Import.Name, "false"));
        var taken = new[] { node.Get<IGreeter>().NoteAsync("note"), node.Get<IGreeter>().NoteAsync("note") };
        await Task.WhenAll(taken);

        Assert.Equal(FailureCode.ResourceExhausted, (await Assert.ThrowsAsync<KeplerException>(() => node.Get<IGreeter>().GreetAsync("x", Cancel))).Code);
        await node.Get<IGreeter>().NoteAsync("note");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => node.Get<IGreeter>().GreetAsync("x", new CancellationToken(true)));

        Assert.Equal(FailureCode.ResourceExhausted, Assert.IsType<KeplerException>(Assert.Single(node.Get<Failures>().Seen)).Code);
        node.Get<Book>().Gate.Set();
    }

    [Fact, Parity("KP-SRV-04")]
    public async Task A_local_one_way_call_that_a_stopping_node_refuses_keeps_no_place()
    {
        var node = await StartAsync(kepler => kepler.Serve<IGreeter, BusyGreeter>().AddClient<IGreeter>(), (KeplerKeys.QueueEnabled.Name, "true"), (KeplerKeys.RetryTime.Name, "1"));
        await node.Get<Admission>().DrainAsync(TimeSpan.Zero, Cancel);

        await Record.ExceptionAsync(() => node.Get<IGreeter>().NoteAsync("note"));

        Assert.Equal(2, PlacesOf(node.Get<ServiceExports>().All.Single().Limit!));
    }

    private static int PlacesOf(ServiceLimit limit)
    {
        var free = new List<ServiceLimit.Place>();
        while (limit.TryJoin() is { } place)
        {
            free.Add(place);
        }

        free.ForEach(place => place.Dispose());
        return free.Count;
    }

    /// <summary>A caller that gives up does not make room: the service is still at work.</summary>
    [Fact, Parity("KP-SRV-04")]
    public async Task A_local_call_keeps_its_place_until_the_service_has_finished()
    {
        var node = await StartAsync(kepler => kepler.Serve<IReader, SlowReader>().AddClient<IReader>(), (KeplerKeys.QueueEnabled.Name, "true"));
        var limit = node.Get<ServiceExports>().All.Single().Limit!;
        using (new CallContext { Timeout = TimeSpan.FromSeconds(1) }.Use())
        {
            await Assert.ThrowsAsync<KeplerException>(() => node.Get<IReader>().ReadAsync());
        }

        using (new CallContext { Deadline = new Deadline(TimeSpan.Zero, TimeProvider.System) }.Use())
        {
            await Assert.ThrowsAsync<KeplerException>(() => node.Get<IReader>().ReadAsync());
        }

        Assert.Equal(2, PlacesOf(limit));
        node.Get<Book>().Finish.SetResult();
        await UntilAsync(() => PlacesOf(limit) == 3);
    }

    private static void Provide(KeplerBuilder kepler) => kepler.Serve<IGreeter, Greeter>();

    private static void Call(KeplerBuilder kepler) => kepler.AddClient<IGreeter>();

    private static void Both(KeplerBuilder kepler) => kepler.Serve<IGreeter, Greeter>().AddClient<IGreeter>();

    private static async Task<FailureCode?> CodeAsync(Node client)
    {
        try
        {
            Assert.Equal("x", await client.Get<IGreeter>().GreetAsync("x", Cancel));
            return null;
        }
        catch (KeplerException failure)
        {
            return failure.Code;
        }
    }

    private async Task<Node> StartAsync(Action<KeplerBuilder> configure, params (string Key, string Value)[] settings)
    {
        var node = Create(configure, null, null, settings);
        await node.StartAsync();
        return node;
    }

    private Node Create(Action<KeplerBuilder> configure, IServiceRegistry? registry = null, TimeProvider? time = null, params (string Key, string Value)[] settings) => Create(configure, registry, time, realNetwork: false, settings);

    private Node Create(Action<KeplerBuilder> configure, IServiceRegistry? registry, TimeProvider? time, bool realNetwork, params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<Book>().AddSingleton<Failures>().AddSingleton<IServerObserver>(provider => provider.GetRequiredService<Failures>()).AddSingleton(registry ?? new InMemoryRegistry(_store)).AddSingleton(time ?? TimeProvider.System)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                settings.Prepend((KeplerKeys.AddressCheck.Name, "false")).Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build());
        if (!realNetwork)
        {
            services.AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport);
        }

        var node = new Node(services.AddKepler(configure).BuildServiceProvider());
        _nodes.Add(node);
        return node;
    }

    private async Task<Func<IReadOnlyList<Instance>>> ObserveAsync(ServiceKey? key = null)
    {
        IReadOnlyList<Instance> latest = [];
        await new InMemoryRegistry(_store).ObserveAsync(key ?? Key, instances => latest = instances, Cancel);
        return () => latest;
    }

    private static Task UntilAsync(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        for (var started = Stopwatch.StartNew(); !await condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(5, Cancel);
        }
    }

    private sealed class Node(ServiceProvider services) : IAsyncDisposable
    {
        public IHostedLifecycleService Service => Assert.IsAssignableFrom<IHostedLifecycleService>(Assert.Single(services.GetServices<IHostedService>()));

        public T Get<T>() where T : notnull => services.GetRequiredService<T>();

        public async Task StartAsync()
        {
            await Service.StartingAsync(Cancel);
            await Service.StartAsync(Cancel);
            await Service.StartedAsync(Cancel);
        }

        public async Task StopAsync()
        {
            await Service.StoppingAsync(Cancel);
            await Service.StopAsync(Cancel);
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            {
                _book.Gate.Set();
                return services.DisposeAsync();
            }

            return ValueTask.CompletedTask;
        }

        /// <summary>Without letting the calls that wait go on.</summary>
        public Task EndAsync()
        {
            _isDisposed = 1;
            return services.DisposeAsync().AsTask();
        }

        private readonly Book _book = services.GetRequiredService<Book>();
        private int _isDisposed;
    }

    private sealed class Written : ILogger<ServerLog>, ILoggerProvider
    {
        public ConcurrentQueue<string> Texts { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Texts.Enqueue($"{formatter(state, exception)} {exception}");
    }

    private sealed class Failures : IServerObserver
    {
        public ConcurrentQueue<Exception> Seen { get; } = new();

        public ConcurrentQueue<FailureCode> Refused { get; } = new();

        public void OperationFailed(Operation operation, Exception failure) => Seen.Enqueue(failure);

        public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause) => Refused.Enqueue(code);

        public void RequestLost(string peer, PayloadException failure)
        {
        }

        public void ConnectionRefused(string peer, string reason)
        {
        }

        public void ConnectionFailed(string peer, Exception failure)
        {
        }

        public void AcceptFailed(Exception failure)
        {
        }

        public void CancellationFailed(Exception failure)
        {
        }

        public void CallsAbandoned(int count)
        {
        }
    }

    private sealed class Stuck(IServiceRegistry registry) : IServiceRegistry
    {
        public Task PublishAsync(Instance instance, CancellationToken cancellationToken = default) => registry.PublishAsync(instance, cancellationToken);

        public Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default) => Task.Delay(Timeout.Infinite, cancellationToken);

        public Task ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, CancellationToken cancellationToken = default) => registry.ObserveAsync(service, observer, cancellationToken);

        public ValueTask DisposeAsync() => registry.DisposeAsync();
    }
}
