using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.Metrics;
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
using Kepler.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kepler.Core.Tests;

/// <summary>Arguments are checked before they leave the caller, or before the service sees them.</summary>
public sealed class ValidationTests : IAsyncDisposable
{
    private static readonly ServiceKey Key = new("a.Travel", "1");
    private static readonly ServiceCatalogue Catalogue = new([typeof(ITravel)], [typeof(Express)]);

    private readonly MemoryTransport _transport = new();
    private readonly InMemoryRegistry.Store _store = new();
    private readonly List<ServiceProvider> _nodes = [];
    private readonly Book _book = new();

    [KeplerService("a.Travel", Version = "1")]
    public interface ITravel
    {
        [KeplerGeneric]
        Task<string> BookAsync(Trip? trip, [Range(1, 9)] int seats);

        Task<string> FindAsync([Required, KeplerName("text")] string? query, [StringLength(3, ErrorMessage = "is too long")] string? code, CancellationToken cancellationToken = default);

        [KeplerOneWay]
        Task NoteAsync(Trip trip);

        Task<string> BreakAsync(Broken broken);

        Task<string> KeepAsync(object? value);
    }

    [KeplerType("a.Trip")]
    public class Trip
    {
        [Required(ErrorMessage = "is missing"), KeplerName("title")]
        public string? Name { get; set; } = "x";

        [Range(0, 10, ErrorMessage = "is out of range")]
        public int Days { get; set; }

        public Trip? Next { get; set; }

        public List<Trip?>? Stops { get; set; }

        public Dictionary<string, Trip?>? Named { get; set; }

        public IReadOnlyDictionary<string, Trip?>? Listed { get; set; }

        public IEnumerable<int>? Numbers { get; set; }

        public object? Extra { get; set; }
    }

    [KeplerType("a.Express")]
    public sealed class Express : Trip, IValidatableObject
    {
        public int From { get; set; }

        public int To { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
            From <= To ? [] : [new ValidationResult("ends before it begins", [nameof(From), nameof(To)]), new ValidationResult("is wrong")];
    }

    [KeplerType("a.Broken")]
    public sealed class Broken
    {
        [Unusable]
        public string? Text { get; set; }
    }

    [AttributeUsage(AttributeTargets.Property)]
    private sealed class UnusableAttribute : ValidationAttribute
    {
        public override bool IsValid(object? value) => throw new InvalidOperationException("secret");
    }

    /// <summary>A map that only its declared type shows to be one.</summary>
    private sealed class Listing(Trip trip) : IReadOnlyDictionary<string, Trip?>
    {
        public Trip? this[string key] => trip;

        public IEnumerable<string> Keys => ["key"];

        public IEnumerable<Trip?> Values => [trip];

        public int Count => 1;

        public bool ContainsKey(string key) => key == "key";

        public IEnumerator<KeyValuePair<string, Trip?>> GetEnumerator() => Keys.Select(key => KeyValuePair.Create(key, (Trip?)trip)).GetEnumerator();

        public bool TryGetValue(string key, out Trip? value) => (value = trip) is not null;

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Book
    {
        public ConcurrentQueue<string> Ran { get; } = new();

        /// <summary>Lets <see cref="Slow"/> go on, whatever its token says.</summary>
        public ManualResetEventSlim Release { get; } = new();

        /// <summary>Completes when <see cref="Slow"/> has finished.</summary>
        public TaskCompletionSource Checked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [KeplerQueue(Max = 1, Queue = 1)]
    private sealed class QueuedTravel(Book book) : Travel(book);

    private class Travel(Book book) : ITravel
    {
        public Task<string> BookAsync(Trip? trip, int seats) => RunAsync($"book {trip?.Name} {seats}");

        public Task<string> FindAsync(string? query, string? code, CancellationToken cancellationToken) => RunAsync($"find {query}");

        public Task NoteAsync(Trip trip) => RunAsync("note");

        public Task<string> BreakAsync(Broken broken) => RunAsync("break");

        public Task<string> KeepAsync(object? value) => RunAsync("keep");

        private Task<string> RunAsync(string what)
        {
            book.Ran.Enqueue(what);
            return Task.FromResult(what);
        }
    }

    /// <summary>A check that takes very long for two seats.</summary>
    private sealed class Slow(Book book, bool looksAtToken) : IRequestValidator
    {
        public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
        {
            if (!arguments.Contains(2))
            {
                return [];
            }

            try
            {
                Assert.True(book.Release.Wait(TimeSpan.FromSeconds(20), looksAtToken ? cancellationToken : CancellationToken.None));
                // The provider's clock can be a little behind the caller's
                Assert.True(cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)));
                return [];
            }
            finally
            {
                book.Checked.TrySetResult();
            }
        }
    }

    private sealed class Rule(Func<IReadOnlyList<Violation>> check) : IRequestValidator
    {
        public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken) => check();
    }

    /// <summary>Another rule, from the application itself.</summary>
    private sealed class NoSevens : IRequestValidator
    {
        public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken) =>
            arguments.Contains(7) ? [new Violation("*", "seven\nis not allowed")] : [];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var node in _nodes)
        {
            await node.DisposeAsync();
        }
    }

    public static TheoryData<Trip?, string> Trips => new()
    {
        { null, "" },
        { new Trip(), "" },
        { new Trip { Name = null, Days = 11 }, "trip.title=is missing, trip.days=is out of range" },
        { new Trip { Next = new Trip { Next = new Trip { Days = -1 } } }, "trip.next.next.days=is out of range" },
        { new Trip { Stops = [new Trip(), null, new Trip { Days = -1 }] }, "trip.stops[2].days=is out of range" },
        { new Trip { Named = new() { ["secret"] = new Trip { Days = -1 } } }, "trip.named.(value).days=is out of range" },
        { new Trip { Listed = new Listing(new Trip { Days = -1 }) }, "trip.listed.(value).days=is out of range" },
        { new Trip { Extra = new List<object?> { 1, "x", new Trip { Days = -1 } } }, "trip.extra[2].days=is out of range" },
        { new Trip { Extra = new Dictionary<object, object?> { [new Trip { Days = -1 }] = 1 } }, "trip.extra.(key).days=is out of range" },
        // The declared type does not know these rules
        { new Express { From = 2, To = 1 }, "trip.from=ends before it begins, trip.to=ends before it begins, trip=is wrong" },
    };

    [Theory, Parity("KP-INV-15")]
    [MemberData(nameof(Trips), DisableDiscoveryEnumeration = true)]
    public void Everything_that_an_argument_contains_is_checked(Trip? trip, string expected) =>
        Assert.Equal(expected, Validate("book", trip, 1));

    [Theory, Parity("KP-INV-15")]
    [InlineData("x", null, "")]
    [InlineData("x", "abcd", "code=is too long")]
    [InlineData(null, null, "text=The text field is required.")]
    public void The_attributes_of_a_parameter_count(string? query, string? code, string expected) =>
        Assert.Equal(expected, Validate("find", query, code));

    /// <summary>A million numbers have no attributes, so looking at them would only take time.</summary>
    [Fact, Parity("KP-INV-15")]
    public void What_cannot_hold_an_object_is_not_read() =>
        Assert.Equal("", Validate("book", new Trip { Numbers = Enumerable.Range(0, 1).Select<int, int>(_ => throw new InvalidOperationException()) }, 1));

    /// <summary>More would not be told. Here, the next step would fail.</summary>
    [Fact, Parity("KP-INV-15", "KP-WIRE-12")]
    public void The_check_ends_after_enough_violations()
    {
        var trip = new Trip { Stops = [.. Enumerable.Range(0, 100).Select(_ => new Trip { Days = 11 })], Extra = new List<object?> { new List<object?> { new Broken() } } };

        Assert.Equal(51, Validate("book", trip, 1).Split(", ").Length);
    }

    [Fact, Parity("KP-INV-15")]
    public void An_object_is_checked_once_also_if_it_contains_itself()
    {
        var trip = new Trip { Days = 11 };
        (trip.Next, trip.Stops, trip.Extra) = (trip, [trip, trip], new List<object?> { trip });

        Assert.Equal("trip.days=is out of range", Validate("book", trip, 1));
    }

    /// <summary>References can make a chain that is far deeper than a request may nest.</summary>
    [Fact, Parity("KP-INV-15", "KP-WIRE-12")]
    public void A_very_deep_object_does_not_end_the_process()
    {
        var trip = new Trip { Days = 11 };
        for (var depth = 0; depth < 200_000; depth++)
        {
            trip = new Trip { Next = trip };
        }

        Assert.EndsWith(".next.next.days=is out of range", Validate("book", trip, 1), StringComparison.Ordinal);
        Assert.InRange(Validate("book", trip, 1).Length, 0, 400);
    }

    [Theory, Parity("KP-INV-15")]
    [InlineData(ValidatedCalls.Made)]
    [InlineData(ValidatedCalls.Served)]
    [InlineData(ValidatedCalls.All)]
    public async Task An_invalid_call_never_reaches_the_service(ValidatedCalls calls)
    {
        var provider = await StartAsync(kepler => Provide(kepler).AddValidation(calls & ValidatedCalls.Served));
        var client = await StartAsync(kepler => Call(kepler).AddValidation(calls & ValidatedCalls.Made));

        Assert.Equal("book x 9", await client.GetRequiredService<ITravel>().BookAsync(new Trip(), 9));
        var refusal = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BookAsync(new Trip { Name = null }, 10));

        Assert.Equal((FailureCode.InvalidArgument, "[seats=The field seats must be between 1 and 9.][trip.title=is missing]"), (refusal.Code, refusal.Message));
        Assert.Equal(calls.HasFlag(ValidatedCalls.Made) ? null : "com.kepler.KeplerValidateException", refusal.RemoteType);
        Assert.Equal(["book x 9"], _book.Ran);
        Assert.Equal(calls.HasFlag(ValidatedCalls.Made) ? [] : [FailureCode.InvalidArgument], ObserverOf(provider).Refused);
        Assert.Empty(ObserverOf(provider).Failures);
    }

    /// <summary>There is no provider, so a call that got as far as the network would fail in another way.</summary>
    [Fact, Parity("KP-INV-15")]
    public async Task A_caller_that_validates_sends_nothing()
    {
        var client = await StartAsync(kepler => Call(kepler).AddValidation(ValidatedCalls.Made), (KeplerKeys.RetryTime.Name, "1"));
        var travel = client.GetRequiredService<ITravel>();

        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => travel.BookAsync(null, 1))).Code);
        Assert.Equal(FailureCode.InvalidArgument, (await Assert.ThrowsAsync<KeplerException>(() => travel.BookAsync(null, 0))).Code);
        // Even a call for which nobody waits
        Assert.Equal(FailureCode.InvalidArgument, (await Assert.ThrowsAsync<KeplerException>(() => travel.NoteAsync(new Trip { Days = 11 }))).Code);
    }

    [Theory, Parity("KP-INV-15", "KP-INV-10")]
    [InlineData(ValidatedCalls.Made, "[args[0].title=is missing]")]
    [InlineData(ValidatedCalls.Served, "[seats=The field seats must be between 1 and 9.][trip.title=is missing]")]
    public async Task A_generic_call_is_checked_too(ValidatedCalls calls, string expected)
    {
        await StartAsync(kepler => Provide(kepler).AddValidation(calls & ValidatedCalls.Served));
        var client = await StartAsync(kepler => kepler.AddGenericClient(Key).AddType<Trip>().AddValidation(calls & ValidatedCalls.Made));

        var refusal = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<GenericClient>().InvokeAsync(Key, "book", ["a.Trip", "int"], [new Trip { Name = null }, 10], TestContext.Current.CancellationToken));

        Assert.Equal((FailureCode.InvalidArgument, expected), (refusal.Code, refusal.Message));
        Assert.Equal(calls == ValidatedCalls.Made ? null : "com.kepler.KeplerGenericException", refusal.RemoteType);
        Assert.Empty(_book.Ran);
    }

    [Fact, Parity("KP-INV-15")]
    public async Task A_call_within_the_node_is_checked_too()
    {
        var node = await StartAsync(kepler => Call(Provide(kepler)).AddValidation(ValidatedCalls.Served));
        var travel = node.GetRequiredService<ITravel>();

        Assert.Equal("book x 1", await travel.BookAsync(new Trip(), 1));
        var refusal = await Assert.ThrowsAsync<KeplerException>(() => travel.BookAsync(new Trip { Days = 11 }, 1));
        // Its caller does not wait, so the log is the only place that hears of it
        await travel.NoteAsync(new Trip { Days = 11 });
        await UntilAsync(() => !ObserverOf(node).Failures.IsEmpty);

        Assert.Equal((FailureCode.InvalidArgument, "[trip.days=is out of range]", "com.kepler.KeplerValidateException"), (refusal.Code, refusal.Message, refusal.RemoteType));
        Assert.Equal(["book x 1"], _book.Ran);
        Assert.Equal(FailureCode.InvalidArgument, Assert.IsType<KeplerException>(Assert.Single(ObserverOf(node).Failures)).Code);
    }

    [Theory, Parity("KP-INV-15", "KP-SRV-02")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_log_learns_how_a_validator_failed(bool isLocal)
    {
        var provider = await StartAsync(kepler => (isLocal ? Call(Provide(kepler)) : Provide(kepler)).AddValidation(ValidatedCalls.Served));
        var client = isLocal ? provider : await StartAsync(kepler => Call(kepler));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BreakAsync(new Broken()));

        Assert.Equal((FailureCode.Internal, "The service failed", null), (failure.Code, failure.Message, failure.InnerException));
        Assert.Contains("secret", $"{Assert.Single(ObserverOf(provider).Failures)}", StringComparison.Ordinal);
        Assert.Empty(_book.Ran);
    }

    [Fact, Parity("KP-INV-15")]
    public async Task A_caller_sees_how_its_own_validator_failed()
    {
        var client = await StartAsync(kepler => Call(kepler).AddValidation(ValidatedCalls.Made));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BreakAsync(new Broken()));

        Assert.Equal(FailureCode.Internal, failure.Code);
        Assert.Contains("secret", $"{failure.InnerException}", StringComparison.Ordinal);
    }

    [Fact, Parity("KP-INV-15")]
    public async Task All_validators_report_together()
    {
        await StartAsync(kepler => Provide(kepler).AddValidation().Services.AddSingleton<IRequestValidator, NoSevens>());
        var client = await StartAsync(kepler => Call(kepler));

        var refusal = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BookAsync(new Trip { Days = 11 }, 7));

        Assert.Equal("[trip.days=is out of range][*=seven?is not allowed]", refusal.Message);
    }

    /// <summary>A short request can break very many rules, and neither the reply nor the log may grow with them.</summary>
    [Fact, Parity("KP-INV-15", "KP-WIRE-12")]
    public async Task Only_so_many_violations_are_reported()
    {
        var provider = await StartAsync(kepler => Provide(kepler).AddValidation());
        var client = await StartAsync(kepler => Call(kepler));

        var refusal = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BookAsync(new Trip { Stops = [.. Enumerable.Range(0, 1000).Select(_ => new Trip { Days = 11 })] }, 1));

        Assert.Equal(50, refusal.Message.Split("][").Length);
        Assert.EndsWith("[trip.stops[49].days=is out of range] and more", refusal.Message, StringComparison.Ordinal);
        Assert.InRange(Assert.Single(ObserverOf(provider).Reasons).Length, 1, 300);
    }

    /// <summary>An answer shows that the instance is alive. A breaker with a limit of one would keep the next call away.</summary>
    [Fact, Parity("KP-INV-15", "KP-RES-09")]
    public async Task Invalid_calls_say_nothing_about_the_instance()
    {
        var provider = await StartAsync(kepler => Provide(kepler).AddValidation());
        var client = await StartAsync(kepler => Call(kepler), (KeplerKeys.FailureLimit.Name, "1"), (KeplerKeys.RetryTime.Name, "1000"));
        var travel = client.GetRequiredService<ITravel>();

        for (var call = 0; call < 3; call++)
        {
            Assert.Equal(FailureCode.InvalidArgument, (await Assert.ThrowsAsync<KeplerException>(() => travel.BookAsync(null, 0))).Code);
        }

        Assert.Equal("book  1", await travel.BookAsync(null, 1));
        // Nor was any of them repeated
        Assert.Equal(3, ObserverOf(provider).Refused.Count);
    }

    [Fact, Parity("KP-INV-15")]
    public async Task Nothing_is_checked_unless_the_application_asks_for_it()
    {
        await StartAsync(kepler => Provide(kepler).Services.AddSingleton<IRequestValidator, NoSevens>());
        var client = await StartAsync(kepler => Call(kepler));

        Assert.Equal("book  7", await client.GetRequiredService<ITravel>().BookAsync(new Trip { Name = null, Days = 11 }, 7));
        Assert.Null(client.GetRequiredService<Validations>().For(ValidatedCalls.All));
    }

    [Theory, Parity("KP-INV-15", "KP-INV-07")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_service_does_not_start_if_its_call_ends_during_the_check(bool isLocal, bool looksAtToken)
    {
        void Slowly(KeplerBuilder kepler) => Provide(kepler).AddValidation(ValidatedCalls.Served).Services.AddSingleton<IRequestValidator>(new Slow(_book, looksAtToken));
        (string, string) time = (KeplerKeys.CallTimeout.Name, "1000");
        var provider = await StartAsync(kepler => { Slowly(kepler); if (isLocal) { Call(kepler); } }, time);
        var client = isLocal ? provider : await StartAsync(kepler => Call(kepler), time);

        // The first call takes long for other reasons
        await client.GetRequiredService<ITravel>().BookAsync(null, 1);

        // Neither does the check hold up its caller
        Assert.Equal(FailureCode.DeadlineExceeded, (await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BookAsync(null, 2))).Code);
        if (!looksAtToken)
        {
            Assert.False(_book.Checked.Task.IsCompleted);
            _book.Release.Set();
        }

        await _book.Checked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (!isLocal)
        {
            await UntilAsync(() => !ObserverOf(provider).Refused.IsEmpty);
            Assert.Equal([FailureCode.DeadlineExceeded], ObserverOf(provider).Refused);
        }

        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(["book  1"], _book.Ran);
        // The caller has given up, which is not the validator's fault
        Assert.Empty(ObserverOf(provider).Failures);
    }

    /// <summary>Long checks can keep all threads busy, and then the timer that ends the call is late.</summary>
    [Theory, Parity("KP-INV-15", "KP-INV-07")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_service_does_not_start_without_time_even_if_no_timer_says_so(bool isLocal)
    {
        var time = new Timerless();
        var rule = new Rule(() =>
        {
            time.Advance(TimeSpan.FromHours(1));
            return [];
        });
        void Late(KeplerBuilder kepler) => Provide(kepler).AddValidation(ValidatedCalls.Served).Services.AddSingleton<IRequestValidator>(rule).AddSingleton<TimeProvider>(time);
        var provider = await StartAsync(kepler => { Late(kepler); if (isLocal) { Call(kepler); } });
        var client = isLocal ? provider : await StartAsync(kepler => Call(kepler));

        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<ITravel>().BookAsync(null, 1));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
        Assert.Empty(_book.Ran);
        Assert.Empty(ObserverOf(provider).Failures);
    }

    /// <summary>A clock whose timers never fire.</summary>
    private sealed class Timerless : TimeProvider
    {
        private long _ahead;

        public void Advance(TimeSpan time) => Interlocked.Add(ref _ahead, (long)(time.TotalSeconds * TimestampFrequency));

        public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref _ahead);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
    }

    [Fact, Parity("KP-INV-15")]
    public void A_long_check_ends_with_its_call()
    {
        using var ended = new CancellationTokenSource();
        ended.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new DataAnnotationsValidator(Catalogue).Validate(Catalogue.Contracts.Single().Operations.Single(operation => operation.Name == "book"), [new Trip(), 1], ended.Token));
    }

    [Fact, Parity("KP-INV-15")]
    public async Task A_caller_can_cancel_its_own_check()
    {
        using var meter = new Meter("test");
        using var telemetry = new NodeTelemetry(meter);
        using var given = new CancellationTokenSource();
        var invoker = new ValidatingInvoker(new Thrower(), new RequestValidation([new Slow(_book, looksAtToken: true)]), TimeProvider.System, telemetry);

        given.Cancel();
        var call = invoker.InvokeAsync(new Invocation(Catalogue.Contracts.Single().Operations[0], [null, 2], CallContext.Empty), given.Token);

        Assert.Equal(given.Token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call)).CancellationToken);
    }

    /// <summary>Nobody counts the bytes of a refusal, because it is small: see <see cref="Admission"/>.</summary>
    [Theory, Parity("KP-INV-15", "KP-WIRE-12")]
    [InlineData(HessianVersion.Hessian1, "€", 1000)]
    [InlineData(HessianVersion.Hessian2, "€", 1000)]
    // Hessian writes each half of a surrogate pair by itself
    [InlineData(HessianVersion.Hessian1, "😀", 70)]
    [InlineData(HessianVersion.Hessian2, "😀", 70)]
    public void A_refusal_is_small_whatever_the_rules_say(HessianVersion version, string letter, int length)
    {
        var words = string.Concat(Enumerable.Repeat(letter, length));
        var violations = Enumerable.Repeat(new Violation(words, words), 60).ToList();
        var text = Assert.IsType<string>(new RequestValidation([new Rule(() => violations)]).Check(Catalogue.Contracts.Single().Operations[0], [], CancellationToken.None));

        var reply = new ArrayBufferWriter<byte>();
        new HessianCodec(version, Catalogue.Types).WriteFailure(reply, new byte[12], new RemoteFailure(RemoteFailure.KeplerValidateException, text, FailureCode.InvalidArgument.ToWire()));

        Assert.StartsWith($"[{letter}{letter}", text, StringComparison.Ordinal);
        Assert.EndsWith("] and more", text, StringComparison.Ordinal);
        Assert.InRange(reply.WrittenCount, 1000, 4096);
    }

    /// <summary>A fallback stands in for the provider on the caller's side, so the caller's check is the one that counts.</summary>
    [Theory, Parity("KP-INV-15", "KP-INV-13")]
    [InlineData(ValidatedCalls.Made, false)]
    [InlineData(ValidatedCalls.Served, true)]
    public async Task A_fallback_belongs_to_the_calls_that_a_node_makes(ValidatedCalls calls, bool runs)
    {
        var client = await StartAsync(kepler => Call(kepler).AddFallback<ITravel, Travel>().AddValidation(calls), (KeplerKeys.DemoteEnabled.Name, "true"), (KeplerKeys.Demote.Name, "true"));

        var failure = await Record.ExceptionAsync(() => client.GetRequiredService<ITravel>().BookAsync(null, 0));

        Assert.Equal(runs ? null : FailureCode.InvalidArgument, (failure as KeplerException)?.Code);
        Assert.Equal(runs ? ["book  0"] : [], _book.Ran);
    }

    [Theory, Parity("KP-INV-15", "KP-RES-08")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_invalid_call_leaves_its_place_in_the_queue(bool isLocal)
    {
        void Queue(KeplerBuilder kepler) => kepler.Serve<ITravel, QueuedTravel>().AddType<Express>().AddValidation(ValidatedCalls.Served);
        var provider = await StartAsync(kepler => { Queue(kepler); if (isLocal) { Call(kepler); } });
        var travel = (isLocal ? provider : await StartAsync(kepler => Call(kepler))).GetRequiredService<ITravel>();

        for (var call = 0; call < 5; call++)
        {
            Assert.Equal(FailureCode.InvalidArgument, (await Assert.ThrowsAsync<KeplerException>(() => travel.BookAsync(null, 0))).Code);
        }

        Assert.Equal("book  1", await travel.BookAsync(null, 1));
    }

    [Fact, Parity("KP-INV-15")]
    public async Task A_one_way_call_is_checked_too()
    {
        var provider = await StartAsync(kepler => Provide(kepler).AddValidation());
        var client = await StartAsync(kepler => Call(kepler));

        await client.GetRequiredService<ITravel>().NoteAsync(new Trip { Days = 11 });
        await UntilAsync(() => !ObserverOf(provider).Refused.IsEmpty);

        Assert.Equal([FailureCode.InvalidArgument], ObserverOf(provider).Refused);
        Assert.Empty(_book.Ran);
    }

    /// <summary>Whoever reads the failure must not look for it in a validator.</summary>
    [Fact, Parity("KP-INV-15")]
    public void What_the_next_step_throws_is_not_blamed_on_a_validator()
    {
        using var meter = new Meter("test");
        using var telemetry = new NodeTelemetry(meter);
        var invoker = new ValidatingInvoker(new Thrower(), new RequestValidation([]), TimeProvider.System, telemetry);

        Assert.Throws<InvalidSettingException>(() => { _ = invoker.InvokeAsync(new Invocation(Catalogue.Contracts.Single().Operations[0], [null, 1], CallContext.Empty), TestContext.Current.CancellationToken); });
    }

    private sealed class Thrower : ICallInvoker
    {
        public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default) => throw new InvalidSettingException("key", "wrong");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    private static string Validate(string name, params object?[] arguments) => string.Join(
        ", ",
        new DataAnnotationsValidator(Catalogue).Validate(Catalogue.Contracts.Single().Operations.Single(operation => operation.Name == name), arguments, CancellationToken.None).Select(violation => $"{violation.Path}={violation.Message}"));

    private static KeplerBuilder Provide(KeplerBuilder kepler) => kepler.Serve<ITravel, Travel>().AddType<Express>();

    private static KeplerBuilder Call(KeplerBuilder kepler) => kepler.AddClient<ITravel>().AddType<Express>();

    private static Observer ObserverOf(ServiceProvider node) => (Observer)node.GetRequiredService<IServerObserver>();

    private async Task<ServiceProvider> StartAsync(Action<KeplerBuilder> configure, params (string Key, string Value)[] settings)
    {
        var node = new ServiceCollection().AddLogging().AddSingleton(_book).AddSingleton<IServerObserver, Observer>().AddSingleton<IServiceRegistry>(new InMemoryRegistry(_store))
            .AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                settings.Prepend((KeplerKeys.AddressCheck.Name, "false")).Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build())
            .AddKepler(configure).BuildServiceProvider();
        _nodes.Add(node);
        var service = Assert.IsAssignableFrom<IHostedLifecycleService>(Assert.Single(node.GetServices<IHostedService>()));
        await service.StartingAsync(TestContext.Current.CancellationToken);
        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.StartedAsync(TestContext.Current.CancellationToken);
        return node;
    }

    private sealed class Observer : IServerObserver
    {
        public ConcurrentQueue<FailureCode> Refused { get; } = new();

        public ConcurrentQueue<string> Reasons { get; } = new();

        public ConcurrentQueue<Exception> Failures { get; } = new();

        public void OperationFailed(Operation operation, Exception failure) => Failures.Enqueue(failure);

        public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause)
        {
            Refused.Enqueue(code);
            Reasons.Enqueue(reason);
        }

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
}
