using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Hosting;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>Whether the time that a caller has reaches the services that work for it, however many nodes lie between.</summary>
public sealed class DeadlineTests : IAsyncDisposable
{
    private readonly MemoryTransport _transport = new();
    private readonly InMemoryRegistry.Store _store = new();
    private readonly ManualTime _time = new();
    private readonly List<ServiceProvider> _nodes = [];
    private readonly Journal _journal = new();

    [KeplerService("a.First", Version = "1")]
    public interface IFirst
    {
        Task<string> RunAsync(string how, CancellationToken cancellationToken = default);
    }

    [KeplerService("a.Second", Version = "1")]
    public interface ISecond
    {
        Task<string> RunAsync(string how, CancellationToken cancellationToken = default);
    }

    [KeplerService("a.Third", Version = "1")]
    public interface IThird
    {
        Task<string> RunAsync(string how, CancellationToken cancellationToken = default);

        [KeplerOneWay]
        Task NoteAsync(string how, CancellationToken cancellationToken = default);
    }

    /// <summary>What the services have seen. Shared by all nodes of a test.</summary>
    private sealed class Journal : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(string Service, TimeSpan? Left)> Started { get; } = new();

        public ConcurrentQueue<string> Cancelled { get; } = new();

        public ConcurrentQueue<string> Ended { get; } = new();

        public ConcurrentQueue<Exception> Failures { get; } = new();

        /// <summary>What a service does before it calls the next one: how much time passes, and how much it allows for the call.</summary>
        public ConcurrentQueue<(TimeSpan Passes, TimeSpan Allows)> Steps { get; } = new();

        public async Task<string> RunAsync(string service, Func<Task<string>> work, CancellationToken cancellationToken)
        {
            Started.Enqueue((service, CallContext.Current.Deadline?.Left));
            using var registration = cancellationToken.Register(() => Cancelled.Enqueue(service));
            try
            {
                return await work();
            }
            finally
            {
                Ended.Enqueue(service);
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                Failures.Enqueue(exception);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class First(Journal journal, ManualTime time, ISecond next) : IFirst
    {
        // The token does not go on: the deadline must reach the others without it
        public Task<string> RunAsync(string how, CancellationToken cancellationToken) => journal.RunAsync("first", () => NextAsync(journal, time, () => next.RunAsync(how, CancellationToken.None)), cancellationToken);
    }

    private sealed class Second(Journal journal, ManualTime time, IThird next) : ISecond
    {
        public Task<string> RunAsync(string how, CancellationToken cancellationToken) => journal.RunAsync("second", () => NextAsync(journal, time, () => next.RunAsync(how, CancellationToken.None)), cancellationToken);
    }

    private sealed class Third(Journal journal) : IThird
    {
        public Task<string> RunAsync(string how, CancellationToken cancellationToken) => journal.RunAsync(
            "third",
            async () =>
            {
                switch (how)
                {
                    case "wait": await Task.Delay(Timeout.Infinite, cancellationToken); break;
                    case "too late": throw new KeplerException(FailureCode.DeadlineExceeded, "another call");
                    case "fail late":
                        await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
                        throw new InvalidOperationException("secret");
                    case "finish late": await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default); break;
                }

                return how;
            },
            cancellationToken);

        public Task NoteAsync(string how, CancellationToken cancellationToken) => RunAsync(how, cancellationToken);
    }

    /// <summary>Has time left only for as long as its caller has.</summary>
    private sealed class Cleaner(Journal journal, IThird next) : ISecond
    {
        public async Task<string> RunAsync(string how, CancellationToken cancellationToken)
        {
            var waiting = Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            journal.Started.Enqueue(("cleaner", CallContext.Current.Deadline?.Left));
            await waiting;
            var tooLate = await Assert.ThrowsAsync<KeplerException>(() => next.RunAsync("no", CancellationToken.None));
            using (CallContext.Current.WithoutDeadline().Use())
            {
                await next.RunAsync($"{tooLate.Code}", CancellationToken.None);
            }

            journal.Started.Enqueue(("cleaned", null));
            return how;
        }
    }

    private static async Task<string> NextAsync(Journal journal, ManualTime time, Func<Task<string>> call)
    {
        if (!journal.Steps.TryDequeue(out var step))
        {
            return await call();
        }

        time.Advance(step.Passes);
        using (new CallContext { Timeout = step.Allows }.Use())
        {
            return await call();
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var node in Enumerable.Reverse(_nodes))
        {
            await node.DisposeAsync();
        }
    }

    /// <summary>S5a-1, and the exit test of the slice.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_the_first_caller_has_no_time_left_everybody_stops(bool withinOneNode)
    {
        var client = await ChainAsync(withinOneNode);

        Task<string> call;
        using (new CallContext { Timeout = TimeSpan.FromSeconds(10) }.Use())
        {
            call = client.GetRequiredService<IFirst>().RunAsync("wait", Cancel);
        }

        await UntilAsync(() => _journal.Started.Count == 3);
        _time.Advance(TimeSpan.FromMilliseconds(9_999));
        await Task.Delay(50, Cancel);
        Assert.Empty(_journal.Ended);
        Assert.False(call.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => call)).Code);
        await UntilAsync(() => _journal.Ended.Count == 3);
        Assert.Contains("third", _journal.Cancelled);
        Assert.Equal([("first", TimeSpan.FromSeconds(10)), ("second", TimeSpan.FromSeconds(10)), ("third", TimeSpan.FromSeconds(10))], _journal.Started.Select(each => (each.Service, each.Left!.Value)));
        // Nobody did anything wrong
        Assert.Empty(_journal.Failures);
    }

    /// <summary>S5a-1: down the calls, the time can only become less.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_never_has_more_time_than_the_request_that_caused_it(bool withinOneNode)
    {
        var first = (await ChainAsync(withinOneNode)).GetRequiredService<IFirst>();
        var random = new Random(1);
        for (var round = 0; round < 100; round++)
        {
            _journal.Started.Clear();
            var left = TimeSpan.FromMilliseconds(random.Next(1000, 5000));
            var expected = new List<TimeSpan?> { left };
            using var context = new CallContext { Timeout = left }.Use();
            for (var step = 0; step < 2; step++)
            {
                var (passes, allows) = (TimeSpan.FromMilliseconds(random.Next(0, 400)), TimeSpan.FromMilliseconds(random.Next(500, 5000)));
                _journal.Steps.Enqueue((passes, allows));
                left = left - passes < allows ? left - passes : allows;
                expected.Add(left);
            }

            await first.RunAsync("ok", Cancel);

            Assert.Equal(expected, _journal.Started.Select(each => each.Left));
        }
    }

    /// <summary>S5a-2: what a Java node has passed on is for another node. The rest is for nobody.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData("10;me", 10.0)]
    [InlineData("9223372036854775807;me", 2147483647.0)]
    [InlineData("10;another", null)]
    [InlineData("10;me too", null)]
    [InlineData("10;", null)]
    [InlineData("10", null)]
    [InlineData(";me", null)]
    [InlineData("-10;me", null)]
    [InlineData("+10;me", null)]
    [InlineData(" 10;me", null)]
    [InlineData("1.5;me", null)]
    [InlineData("99999999999999999999;me", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task Only_a_budget_for_this_node_counts(string? budget, double? left)
    {
        await ProviderAsync();

        Assert.Equal("ok", await AskAsync("run", "ok", budget));

        Assert.Equal(left, Assert.Single(_journal.Started).Left?.TotalMilliseconds);
    }

    /// <summary>Otherwise each request would take up memory until its deadline.</summary>
    [Fact, Parity("KP-RES-08")]
    public async Task Nothing_is_left_of_the_budget_when_the_service_has_finished()
    {
        await ProviderAsync();
        var before = _time.Waiting;

        Assert.Equal("ok", await AskAsync("run", "ok", "1000;me"));

        await UntilAsync(() => _time.Waiting == before);
    }

    /// <summary>So that the caller is the first to know, and a call with little time is not one without any.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData(0, "0;me")]
    [InlineData(1, "1;me")]
    [InlineData(10_000, "1;me")]
    [InlineData(10_001, "2;me")]
    public void A_budget_is_rounded_up(long ticks, string expected) =>
        Assert.Equal(expected, Budget.For(new InstanceId("h", 1, "1", "me"), new Deadline(TimeSpan.FromTicks(ticks), _time)));

    [Theory, Parity("KP-RES-08")]
    [InlineData("wait", "DEADLINE_EXCEEDED", null)]
    // From a call that it has made
    [InlineData("too late", "DEADLINE_EXCEEDED", null)]
    [InlineData("fail late", "INTERNAL", typeof(InvalidOperationException))]
    [InlineData("finish late", "finish late", null)]
    public async Task A_service_whose_time_is_up_still_answers(string how, string expected, Type? logged)
    {
        await ProviderAsync();

        var reply = AskAsync("run", how, "40;me");
        await UntilAsync(() => _journal.Started.Count == 1);
        _time.Advance(TimeSpan.FromMilliseconds(40));

        Assert.Equal(expected, await reply);
        Assert.Equal(logged is null ? [] : [logged], _journal.Failures.Select(failure => failure.GetType()));
    }

    [Theory, Parity("KP-RES-08")]
    [InlineData("1000;me")]
    [InlineData(null)]
    public async Task A_service_that_has_time_left_cannot_blame_the_deadline(string? budget)
    {
        await ProviderAsync();

        Assert.Equal("INTERNAL", await AskAsync("run", "too late", budget));
        Assert.Single(_journal.Failures);
    }

    [Fact, Parity("KP-RES-08")]
    public async Task A_request_without_any_time_does_not_run()
    {
        await ProviderAsync();

        Assert.Equal("DEADLINE_EXCEEDED", await AskAsync("run", "ok", "0;me"));
        Assert.Empty(_journal.Started);
    }

    [Theory, Parity("KP-RES-08")]
    // Nobody waits for it
    [InlineData("note", "true")]
    // Switched off (D9)
    [InlineData("run", "false")]
    public async Task Some_calls_go_on_after_the_deadline_of_their_caller(string operation, string enabled)
    {
        await ProviderAsync((KeplerKeys.Budget.Name, enabled));

        _ = AskAsync(operation, "wait", "10;me");
        await UntilAsync(() => _journal.Started.Count == 1);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50, Cancel);

        Assert.Null(Assert.Single(_journal.Started).Left);
        Assert.Empty(_journal.Cancelled);
        Assert.Empty(_journal.Ended);
    }

    /// <summary>The same within a node, where the context of the caller is at hand.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task Some_local_calls_go_on_after_the_deadline_of_their_caller(bool isOneWay, string enabled)
    {
        var node = await StartAsync(kepler => kepler.Serve<IThird, Third>().AddClient<IThird>(), (KeplerKeys.Budget.Name, enabled));
        var third = node.GetRequiredService<IThird>();

        using (new CallContext { Deadline = new Deadline(TimeSpan.FromSeconds(1), _time) }.Use())
        {
            await (isOneWay ? third.NoteAsync("ok", Cancel) : third.RunAsync("ok", Cancel));
        }

        await UntilAsync(() => _journal.Ended.Count == 1);
        Assert.Equal([("third", null)], _journal.Started);
    }

    [Theory, Parity("KP-RES-08")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_call_begins_after_the_deadline_of_its_caller(bool isLocal)
    {
        var node = await StartAsync(kepler => (isLocal ? kepler.Serve<IThird, Third>() : kepler).AddClient<IThird>());
        if (!isLocal)
        {
            await StartAsync(kepler => kepler.Serve<IThird, Third>());
        }

        var third = node.GetRequiredService<IThird>();
        using var context = new CallContext { Deadline = new Deadline(TimeSpan.Zero, _time) }.Use();

        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => third.NoteAsync("ok", Cancel))).Code);
        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => third.RunAsync("ok", Cancel))).Code);
        await Task.Delay(50, Cancel);
        Assert.Empty(_journal.Started);
    }

    /// <summary>The clock of the provider is ahead by more than the time of the call.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData("1000;me", "ok")]
    [InlineData("1000;another", "DEADLINE_EXCEEDED")]
    [InlineData(null, "DEADLINE_EXCEEDED")]
    public async Task A_budget_counts_more_than_the_clock_of_the_caller(string? budget, string expected)
    {
        await ProviderAsync();

        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(expected, await AskAsync("run", "ok", budget, _time.GetUtcNow().AddMinutes(-2)));
    }

    [Fact, Parity("KP-RES-08")]
    public void A_context_of_its_own_does_not_free_a_service_from_the_deadline()
    {
        var (sooner, later) = (new Deadline(TimeSpan.FromSeconds(1), _time), new Deadline(TimeSpan.FromSeconds(2), _time));
        using var context = new CallContext { Deadline = sooner }.Use();

        Assert.Equal(sooner, Within(CallContext.Empty));
        Assert.Equal(sooner, Within(CallContext.Current.With("user", "x") with { Tag = "x" }));
        Assert.Equal(sooner, Within(new CallContext { Deadline = later }));
        Assert.Null(Within(CallContext.Current.WithoutDeadline()));
        Assert.Null(Within(CallContext.Empty.WithoutDeadline().With("user", "x")));
        using (CallContext.Current.WithoutDeadline().Use())
        {
            Assert.Null(Within(CallContext.Empty));
        }

        Assert.Equal(sooner, CallContext.Current.Deadline);

        static Deadline? Within(CallContext other)
        {
            using (other.Use())
            {
                return CallContext.Current.Deadline;
            }
        }
    }

    [Theory, Parity("KP-RES-08")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Work_that_outlasts_the_request_must_say_so(bool withinOneNode)
    {
        var node = await StartAsync(kepler => (withinOneNode ? kepler.Serve<ISecond, Cleaner>().Serve<IThird, Third>().AddClient<ISecond>() : kepler.Serve<IThird, Third>()).AddClient<IThird>());
        if (!withinOneNode)
        {
            await StartAsync(kepler => kepler.Serve<ISecond, Cleaner>().AddClient<IThird>());
            node = await StartAsync(kepler => kepler.AddClient<ISecond>());
        }

        using (new CallContext { Timeout = TimeSpan.FromSeconds(1) }.Use())
        {
            var call = node.GetRequiredService<ISecond>().RunAsync("x", Cancel);
            await UntilAsync(() => _journal.Started.Count == 1);
            _time.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<KeplerException>(() => call);
        }

        await UntilAsync(() => _journal.Started.Count == 3);
        // Only the call without the deadline has arrived. It has its own
        Assert.Equal([("cleaner", TimeSpan.FromSeconds(1)), ("third", TimeSpan.FromSeconds(60)), ("cleaned", null)], _journal.Started);
    }

    private async Task<ServiceProvider> ChainAsync(bool withinOneNode)
    {
        if (withinOneNode)
        {
            return await StartAsync(kepler => kepler.Serve<IFirst, First>().Serve<ISecond, Second>().Serve<IThird, Third>().AddClient<IFirst>().AddClient<ISecond>().AddClient<IThird>());
        }

        await StartAsync(kepler => kepler.Serve<IThird, Third>());
        await StartAsync(kepler => kepler.Serve<ISecond, Second>().AddClient<IThird>());
        await StartAsync(kepler => kepler.Serve<IFirst, First>().AddClient<ISecond>());
        return await StartAsync(kepler => kepler.AddClient<IFirst>());
    }

    private Task ProviderAsync(params (string Key, string Value)[] settings) =>
        StartAsync(kepler => kepler.Serve<IThird, Third>(), [(KeplerKeys.HostSid.Name, "me"), .. settings]);

    /// <summary>Sends a request to the third service as another node would.</summary>
    /// <returns>The result, or the code of the failure.</returns>
    private async Task<string> AskAsync(string operation, string how, string? budget, DateTimeOffset? javaDeadline = null)
    {
        IReadOnlyList<Instance> found = [];
        await new InMemoryRegistry(_store).ObserveAsync(new ServiceKey("a.Third", "1"), instances => found = instances, Cancel);
        await using var peer = await _transport.ConnectAsync("127.0.0.1", Assert.Single(found).Id.Port, Cancel);
        var catalogue = new ServiceCatalogue([typeof(IThird)]);
        var codec = new HessianCodec(HessianVersion.Hessian1, catalogue.Types);
        var called = catalogue.Contracts.Single().Operations.Single(each => each.Name == operation);
        var output = new ArrayBufferWriter<byte>();
        codec.WriteRequest(output, new RequestHead(new ServiceKey("a.Third", "1"), operation, new byte[4], new Dictionary<string, string?> { ["kepler.budget"] = budget, [CallContext.JavaDeadline] = javaDeadline?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) }), called.Parameters, [how]);
        await peer.SendAsync(new Frame(codec.SerialId, output.WrittenMemory), Cancel);
        var reply = Assert.NotNull(await peer.ReceiveAsync(Cancel));
        return codec.ScanReply(reply.Payload).Succeeded ? (string)codec.ReadResult(reply.Payload, called.Result)! : codec.ReadFailure(reply.Payload, []).Code!;
    }

    private async Task<ServiceProvider> StartAsync(Action<KeplerBuilder> configure, params (string Key, string Value)[] settings)
    {
        (string, string)[] all = [(KeplerKeys.AddressCheck.Name, "false"), (KeplerKeys.AddressPattern.Name, "lo.*"), (KeplerKeys.WithdrawalGrace.Name, "0"), .. settings];
        var node = new ServiceCollection().AddLogging(logging => logging.AddProvider(_journal))
            .AddSingleton(_journal).AddSingleton(_time).AddSingleton<TimeProvider>(_time)
            .AddSingleton<IServiceRegistry>(new InMemoryRegistry(_store))
            .AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(all.Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build())
            .AddKepler(configure).BuildServiceProvider();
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
