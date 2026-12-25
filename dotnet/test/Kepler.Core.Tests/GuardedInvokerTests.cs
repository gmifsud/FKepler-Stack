using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Serving;
using Kepler.Telemetry;

namespace Kepler.Core.Tests;

public sealed class GuardedInvokerTests : IDisposable
{
    private const string LimitIsOn = "com.kepler.invoker.impl.maininvoker.threshold_enabled";
    private const string Limit = "com.kepler.invoker.impl.maininvoker.threshold";
    private const string Mock = "com.kepler.mock.impl.defaultmockercontext.mock";
    private const string DemoteIsOn = "com.kepler.invoker.impl.demoteinvoker.actived";
    private const string Demote = "com.kepler.invoker.impl.demoteinvoker.demote";

    private readonly TelemetryRecorder _recorder = new(sampling: null);
    private readonly ServiceCatalogue _catalogue = new([typeof(IStock)], GenericClient.WireTypes);
    private readonly Remote _remote = new();
    private CallContext? _seen;

    [KeplerService("a.Stock", Version = "1")]
    public interface IStock
    {
        Task<string> FindAsync(string item, CancellationToken cancellationToken = default);
    }

    private sealed class LocalStock(GuardedInvokerTests test) : IStock
    {
        public Task<string> FindAsync(string item, CancellationToken cancellationToken)
        {
            test._seen = CallContext.Current;
            return item == "fail" ? throw new InvalidOperationException("local") : Task.FromResult($"local {item}");
        }
    }

    /// <summary>All other nodes.</summary>
    private sealed class Remote() : RuledInvoker(new CallRulesOfServices(new CurrentSettings(new Settings([])), _ => null, new Random(1)))
    {
        private int _running;

        public int Calls;

        public int Most;

        public Func<CancellationToken, Task<object?>> Answer { get; set; } = _ => Task.FromResult<object?>("remote");

        internal override async Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            var running = Interlocked.Increment(ref _running);
            for (var most = Most; running > most; most = Most)
            {
                Interlocked.CompareExchange(ref Most, running, most);
            }

            try
            {
                return await Answer(cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _recorder.Dispose();

    /// <summary>S5b-3, for any ends of any calls: the limit holds, is used in full, and no place is lost.</summary>
    [Theory, Parity("KP-RES-10")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task There_are_never_more_calls_than_allowed_and_no_place_is_lost(int seed)
    {
        const int limit = 5;
        var invoker = Invoker((LimitIsOn, "true"), (Limit, $"{limit}"));
        var stock = Client(invoker);
        _remote.Answer = async cancellationToken =>
        {
            var random = new Random(HashCode.Combine(seed, _remote.Calls));
            await Task.Delay(random.Next(4), cancellationToken);
            return random.Next(3) switch
            {
                0 => throw new KeplerException(FailureCode.DeadlineExceeded, "late"),
                1 => throw new InvalidOperationException(),
                _ => "remote",
            };
        };

        var refused = 0;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(caller => Task.Run(async () =>
        {
            for (var call = 0; call < 100; call++)
            {
                using var enough = new CancellationTokenSource(TimeSpan.FromMilliseconds((call + caller) % 7));
                try
                {
                    await stock.FindAsync("x", enough.Token);
                }
                catch (KeplerException failure) when (failure.Code == FailureCode.ResourceExhausted)
                {
                    Interlocked.Increment(ref refused);
                    await Task.Yield();
                }
                catch (Exception failure) when (failure is OperationCanceledException or KeplerException or InvalidOperationException)
                {
                }
            }
        }, Cancel)));

        Assert.Equal(limit, _remote.Most);
        Assert.InRange(refused, 1, int.MaxValue);
        var gate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _remote.Answer = _ => gate.Task;
        var calls = Enumerable.Range(0, limit).Select(_ => stock.FindAsync("x", Cancel)).ToList();
        var failure = await Assert.ThrowsAsync<KeplerException>(() => stock.FindAsync("x", Cancel));
        Assert.Equal(FailureCode.ResourceExhausted, failure.Code);
        Assert.Contains(Limit, failure.Message, StringComparison.Ordinal);
        gate.SetResult("remote");
        Assert.All(await Task.WhenAll(calls), answer => Assert.Equal("remote", answer));
    }

    /// <summary>Measuring takes a while, and another call can end meanwhile. The place is free then.</summary>
    [Fact, Parity("KP-RES-10")]
    public async Task A_refused_call_takes_no_place()
    {
        var first = new TaskCompletionSource<object?>();
        _remote.Answer = _ => first.Task;
        var stock = Client(Invoker((LimitIsOn, "true"), (Limit, "1")));
        var running = stock.FindAsync("x", Cancel);
        Task<string>? next = null;
        var hasEnded = false;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Scope == _recorder && instrument.Name == "rpc.client.call.duration")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((_, _, _, _) =>
        {
            if (!hasEnded)
            {
                hasEnded = true;
                _remote.Answer = _ => Task.FromResult<object?>("remote");
                first.SetResult("remote");
                next = stock.FindAsync("x", Cancel);
            }
        });
        listener.Start();

        await Assert.ThrowsAsync<KeplerException>(() => stock.FindAsync("x", Cancel));

        Assert.Equal("remote", await running);
        Assert.Equal("remote", await next!);
    }

    /// <summary>The caller asked for that instance of this service, and not of those that the fallback calls.</summary>
    [Fact, Parity("KP-INV-12")]
    public async Task The_calls_of_a_fallback_are_free_to_go_anywhere()
    {
        _remote.Answer = _ => throw new KeplerException(FailureCode.Unavailable, "no");
        var context = new CallContext { Instance = "one", Timeout = TimeSpan.FromSeconds(1), Tag = "trial", Deadline = new Deadline(TimeSpan.FromSeconds(5), TimeProvider.System) }.With("a", "b");
        using var use = context.Use();

        await Client(Invoker((Mock, "true"))).FindAsync("x", Cancel);

        // The time that the caller allows still holds, but once, and not for every call again
        Assert.InRange(_seen!.Deadline!.Value.Left, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(1));
        Assert.Equal(context with { Instance = null, Timeout = null, Deadline = _seen.Deadline }, _seen);
        Assert.Equal(context, CallContext.Current);
    }

    /// <summary>S5b-4. The other codes mean that the call may have run, or that asking somebody else is no help.</summary>
    [Theory, Parity("KP-INV-12")]
    [InlineData(FailureCode.Unavailable, true)]
    [InlineData(FailureCode.Unknown, false)]
    [InlineData(FailureCode.ResourceExhausted, false)]
    [InlineData(FailureCode.DeadlineExceeded, false)]
    [InlineData(FailureCode.Cancelled, false)]
    [InlineData(FailureCode.Unauthenticated, false)]
    [InlineData(FailureCode.PermissionDenied, false)]
    [InlineData(FailureCode.NotFound, false)]
    [InlineData(FailureCode.InvalidArgument, false)]
    [InlineData(FailureCode.ConnectionLost, false)]
    [InlineData(FailureCode.Internal, false)]
    public async Task The_fallback_answers_only_what_nobody_has_run(FailureCode code, bool answers)
    {
        _remote.Answer = _ => throw new KeplerException(code, "no");
        var stock = Client(Invoker((Mock, "true")));

        if (answers)
        {
            Assert.Equal("local x", await stock.FindAsync("x", Cancel));
        }
        else
        {
            Assert.Equal(code, (await Assert.ThrowsAsync<KeplerException>(() => stock.FindAsync("x", Cancel))).Code);
        }

        Assert.Equal(1, _remote.Calls);
        Assert.Equal(answers ? 1 : 0, _recorder.Of("kepler.client.fallbacks").Count());
    }

    [Fact, Parity("KP-INV-12")]
    public async Task What_the_fallback_throws_reaches_the_caller()
    {
        _remote.Answer = _ => throw new KeplerException(FailureCode.Unavailable, "no");

        Assert.Equal("local", (await Assert.ThrowsAsync<InvalidOperationException>(() => Client(Invoker((Mock, "true"))).FindAsync("fail", Cancel))).Message);
    }

    [Theory, Parity("KP-INV-12", "KP-INV-13", "KP-RES-10")]
    // Off unless the settings say so, one way or the other
    [InlineData("com.kepler.x", "true", false)]
    [InlineData(Mock, "true", true)]
    [InlineData(Limit, "0", false)]
    [InlineData(LimitIsOn, "true", false)]
    [InlineData(Demote, "true", false)]
    public async Task Nothing_changes_without_the_settings(string key, string value, bool fallsBack)
    {
        var stock = Client(Invoker(key == LimitIsOn ? [(key, value), (Limit, "7")] : [(key, value)]));

        Assert.Equal("remote", await stock.FindAsync("x", Cancel));
        _remote.Answer = _ => throw new KeplerException(FailureCode.Unavailable, "no");
        Assert.Equal(fallsBack, await Record.ExceptionAsync(() => stock.FindAsync("x", Cancel)) is null);
        Assert.Equal(2, _remote.Calls);
    }

    [Theory, Parity("KP-INV-13")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Calls_that_are_switched_off_never_leave_the_node(bool hasFallback)
    {
        var stock = Client(Invoker(hasFallback, (DemoteIsOn, "true"), ("orders." + Demote, "true"), ("com.kepler.config.profile.enabled", "true")));

        var failure = await Record.ExceptionAsync(async () => Assert.Equal("local x", await stock.FindAsync("x", Cancel)));

        Assert.Equal(hasFallback ? null : FailureCode.Unavailable, (failure as KeplerException)?.Code);
        Assert.Equal(0, _remote.Calls);
        // Also if there is a fallback: the service itself has not answered
        Assert.Equal("UNAVAILABLE", Assert.Single(_recorder.Of("rpc.client.call.duration")).Tags["error.type"]);
        Assert.Equal(hasFallback ? 1 : 0, _recorder.Of("kepler.client.fallbacks").Count());
    }

    /// <summary>Such a call has no contract, so there is nothing that could implement it.</summary>
    [Fact, Parity("KP-INV-12")]
    public async Task A_generic_call_has_no_fallback()
    {
        _remote.Answer = _ => throw new KeplerException(FailureCode.Unavailable, "no");

        await Assert.ThrowsAsync<KeplerException>(() => new GenericClient(Invoker((Mock, "true")), _catalogue.Types).InvokeAsync(new ServiceKey("a.Stock", "1"), "find", ["java.lang.String"], ["x"], Cancel));
    }

    /// <summary>Otherwise the application would fail, and no number would say why.</summary>
    [Fact, Parity("KP-RES-10")]
    public async Task A_call_that_is_refused_here_is_measured()
    {
        var gate = new TaskCompletionSource<object?>();
        _remote.Answer = _ => gate.Task;
        var stock = Client(Invoker((LimitIsOn, "true"), (Limit, "1")));
        var first = stock.FindAsync("x", Cancel);

        await Assert.ThrowsAsync<KeplerException>(() => stock.FindAsync("x", Cancel));

        gate.SetResult("remote");
        await first;
        // The other one is up to the invoker that makes it
        Assert.Equal("RESOURCE_EXHAUSTED", Assert.Single(_recorder.Of("rpc.client.call.duration")).Tags["error.type"]);
    }

    private GuardedInvoker Invoker(params (string Key, string Value)[] settings) => Invoker(hasFallback: true, settings);

    private GuardedInvoker Invoker(bool hasFallback, params (string Key, string Value)[] settings) => new(
        _remote,
        new ServiceExports(hasFallback ? [new ServiceExport(new ServiceKey("a.Stock", "1"), _catalogue.Contracts.Single(), call => call(new LocalStock(this)))] : []),
        new CallRulesOfServices(new CurrentSettings(new Settings(settings.Select(entry => KeyValuePair.Create(entry.Key, entry.Value)))), _ => "orders", new Random(1)),
        TimeProvider.System,
        new NodeTelemetry(_recorder.Create(new(NodeTelemetry.Name))));

    private IStock Client(ICallInvoker invoker) => (IStock)ServiceProxy.Create(_catalogue.Contracts.Single(), invoker);
}
