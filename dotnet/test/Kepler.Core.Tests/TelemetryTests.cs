using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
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
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>
/// What nodes report, heard as OpenTelemetry hears it. Runs alone: a listener hears the whole process, and makes every node in it
/// send trace headers.
/// </summary>
[CollectionDefinition(nameof(TelemetryTests), DisableParallelization = true), Collection(nameof(TelemetryTests))]
public sealed class TelemetryTests : IAsyncDisposable
{
    private const string Made = "rpc.client.call.duration";
    private const string Served = "rpc.server.call.duration";

    private readonly MemoryTransport _transport = new();
    private readonly InMemoryRegistry.Store _store = new();
    private readonly List<ServiceProvider> _nodes = [];
    private readonly Log _log = new();

    [KeplerService("a.Probe", Version = "1")]
    public interface IProbe
    {
        /// <summary>The headers that the service has for its own calls.</summary>
        Task<Dictionary<string, string?>> HeadersAsync();

        [KeplerFault(typeof(MissingException)), KeplerFault(typeof(BrokenException)), KeplerExpected(typeof(TimeoutException))]
        Task<string> EndAsync([MinLength(1)] string how, CancellationToken cancellationToken = default);

        [KeplerOneWay, KeplerExpected(typeof(TimeoutException))]
        Task NoteAsync(string text);
    }

    [KeplerService("a.Relay", Version = "1")]
    public interface IRelay
    {
        Task<Dictionary<string, string?>> HeadersAsync();
    }

    [KeplerType("a.Missing"), KeplerExpected]
    public class MissingException(string? message) : Exception(message);

    [KeplerType("a.Broken")]
    public class BrokenException(string? message) : Exception(message);

    private sealed class DerivedException : TimeoutException;

    private sealed class Probe(TaskCompletionSource? held = null) : IProbe
    {
        private TaskCompletionSource Held { get; } = held ?? new();

        public Task<Dictionary<string, string?>> HeadersAsync() => Task.FromResult(CallContext.Current.Headers.ToDictionary());

        public async Task<string> EndAsync(string how, CancellationToken cancellationToken)
        {
            switch (how)
            {
                case "missing": throw new MissingException("no such thing");
                case "broken": throw new BrokenException("it is broken");
                case "expected": throw new DerivedException();
                case "unexpected": throw new InvalidOperationException("secret");
                case "wait": await Task.Delay(Timeout.Infinite, cancellationToken); break;
                case "hold": await Held.Task; throw new DerivedException();
            }

            return how;
        }

        public async Task NoteAsync(string text) => await EndAsync(text, CancellationToken.None);
    }

    private sealed class Relay(IProbe probe) : IRelay
    {
        public Task<Dictionary<string, string?>> HeadersAsync() => probe.HeadersAsync();
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ServiceKey Key => new("a.Probe", "1");

    public async ValueTask DisposeAsync()
    {
        foreach (var node in Enumerable.Reverse(_nodes))
        {
            await node.DisposeAsync();
        }
    }

    [Fact, Parity("KP-OBS-01")]
    public async Task One_trace_covers_a_call_and_the_calls_that_it_causes()
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        await StartAsync(kepler => kepler.Serve<IRelay, Relay>().AddClient<IProbe>());
        var client = await StartAsync(kepler => kepler.AddClient<IRelay>());
        using var page = new Activity("page").Start();

        await client.GetRequiredService<IRelay>().HeadersAsync();

        await UntilAsync(() => recorder.Spans.Count == 4);
        Assert.Same(page, Activity.Current);
        var spans = Chain(recorder);
        Assert.Equal(
            [("a.Relay/headers", ActivityKind.Client), ("a.Relay/headers", ActivityKind.Server), ("a.Probe/headers", ActivityKind.Client), ("a.Probe/headers", ActivityKind.Server)],
            spans.Select(span => (span.DisplayName, span.Kind)));
        Assert.Equal(page.SpanId, spans[0].ParentSpanId);
        Assert.All(spans, span => Assert.Equal((page.TraceId, ActivityStatusCode.Unset), (span.TraceId, span.Status)));
        Assert.All(spans, span => Assert.Equal(("kepler", span.DisplayName), (span.GetTagItem("rpc.system.name"), span.GetTagItem("rpc.method"))));
        Assert.Equal(("127.0.0.1", true), (spans[2].GetTagItem("server.address"), spans[2].GetTagItem("server.port") is int));
        Assert.Null(spans[3].GetTagItem("kepler.trace"));
    }

    /// <summary>A node that records nothing must not cut the trace in two.</summary>
    [Fact, Parity("KP-OBS-01")]
    public async Task A_node_without_a_listener_passes_the_trace_on()
    {
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        await StartAsync(kepler => kepler.Serve<IRelay, Relay>().AddClient<IProbe>());
        var client = await StartAsync(kepler => kepler.AddClient<IRelay>());
        var headers = new CallContext().With("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01").With("tracestate", "a=b").With("trace", "T");

        using (headers.Use())
        {
            var seen = await client.GetRequiredService<IRelay>().HeadersAsync();

            Assert.Equal(headers.Headers.OrderBy(header => header.Key), seen.OrderBy(header => header.Key));
        }
    }

    /// <summary>The application traces its own work, but not Kepler's.</summary>
    [Fact, Parity("KP-OBS-01")]
    public async Task An_activity_of_the_application_is_the_parent_if_nobody_listens_to_Kepler()
    {
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>());
        using var page = new Activity("page") { TraceStateString = "a=b" }.Start();

        var seen = await client.GetRequiredService<IProbe>().HeadersAsync();

        Assert.Equal((page.Id, "a=b"), (seen["traceparent"], seen["tracestate"]));

        // The state belongs to the parent, so another one must go
        page.TraceStateString = null;
        using (CallContext.Empty.With("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01").With("tracestate", "of=another").Use())
        {
            Assert.Equal(new Dictionary<string, string?> { ["traceparent"] = page.Id }, await client.GetRequiredService<IProbe>().HeadersAsync());
        }
    }

    /// <summary>A call that never leaves its caller counts too, or nobody would see why an application fails.</summary>
    [Theory, Parity("KP-INV-15", "KP-OBS-02")]
    [InlineData(ValidatedCalls.Made, 0)]
    [InlineData(ValidatedCalls.Served, 1)]
    public async Task An_invalid_call_is_measured_where_it_is_refused(ValidatedCalls calls, int served)
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>().AddValidation(calls & ValidatedCalls.Served), recorder);
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>().AddValidation(calls & ValidatedCalls.Made), recorder);

        await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<IProbe>().EndAsync("", Cancel));

        await UntilAsync(() => recorder.Of(Served).Count() == served);
        Assert.Equal([.. Enumerable.Repeat("INVALID_ARGUMENT", served + 1)], recorder.Of(Made).Concat(recorder.Of(Served)).Select(measured => measured.Tags["error.type"]));
    }

    [Fact, Parity("KP-INV-15", "KP-OBS-02")]
    public async Task A_call_that_is_cancelled_during_its_own_check_is_measured()
    {
        using var recorder = new TelemetryRecorder();
        using var given = new CancellationTokenSource();
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>().AddValidation(ValidatedCalls.Made).Services.AddSingleton<IRequestValidator>(new Canceller(given)), recorder);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetRequiredService<IProbe>().EndAsync("x", given.Token));

        Assert.Equal("CANCELLED", Assert.Single(recorder.Of(Made)).Tags["error.type"]);
    }

    private sealed class Canceller(CancellationTokenSource given) : IRequestValidator
    {
        public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
        {
            given.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }
    }

    [Theory, Parity("KP-OBS-01")]
    // From GuidGenerator, with a span of the same kind
    [InlineData("0123456789ABCDEF01234567", "FEDCBA9876543210FEDCBA98", "000000000123456789abcdef01234567", "76543210fedcba98")]
    // From TraceContext
    [InlineData("9f1c2a3b-4d5e-6f70-8192-a3b4c5d6e7f8", null, "9f1c2a3b4d5e6f708192a3b4c5d6e7f8", null)]
    // From another .NET node
    [InlineData("0af7651916cd43dd8448eb211c80319c", null, "0af7651916cd43dd8448eb211c80319c", null)]
    [InlineData("7", "xyz", "00000000000000000000000000000007", null)]
    // Hashes
    [InlineData("order 7", "0000000000000000", "0fc89f8ae19394b48debd6353bb9ad33", null)]
    [InlineData("0", null, "5feceb66ffc86f38d952786c6d696c79", null)]
    public async Task A_trace_that_Java_began_goes_on_under_its_own_ID(string trace, string? span, string traceId, string? parent)
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());

        var reply = await SendAsync("a.Probe", "headers", new() { ["trace"] = trace, ["span"] = span, ["start_time"] = "1" });

        var server = Assert.Single(recorder.Spans);
        Assert.Equal(traceId, server.TraceId.ToHexString());
        Assert.Equal(trace == traceId ? null : trace, server.GetTagItem("kepler.trace"));
        Assert.Equal(parent ?? "0000000000000000", server.ParentSpanId.ToHexString());
        Assert.True(server.Recorded);
        // The calls that the service makes are other spans, but the same trace
        Assert.Equal(new Dictionary<string, string?> { ["trace"] = trace }, reply);
    }

    [Fact, Parity("KP-OBS-01")]
    public async Task The_W3C_header_wins_over_Javas()
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());

        await SendAsync("a.Probe", "headers", new() { ["trace"] = "7", ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" });

        var server = Assert.Single(recorder.Spans);
        Assert.Equal(("0af7651916cd43dd8448eb211c80319c", "b7ad6b7169203331", "7"), (server.TraceId.ToHexString(), server.ParentSpanId.ToHexString(), server.GetTagItem("kepler.trace")));
    }

    [Fact, Parity("KP-OBS-01")]
    public void An_ID_that_NET_creates_for_Java_comes_back_as_itself()
    {
        for (var round = 0; round < 1000; round++)
        {
            var id = ActivityTraceId.CreateRandom();

            Assert.Equal(id, TraceHeaders.TraceIdOf(id.ToHexString()));
            Assert.Equal(TraceHeaders.TraceIdOf($"order {round}"), TraceHeaders.TraceIdOf($"order {round}"));
        }

        Assert.NotEqual(TraceHeaders.TraceIdOf("order 1"), TraceHeaders.TraceIdOf("order 2"));
        // Java has no word for a trace that is not recorded
        Assert.Equal(ActivityTraceFlags.Recorded, TraceHeaders.Parent(new Dictionary<string, string?> { ["trace"] = "order 1" }).TraceFlags);
        // Neither has an ID that a trace can have
        Assert.NotEqual(default, TraceHeaders.TraceIdOf(new string('0', 32)));
        Assert.NotEqual(default, TraceHeaders.TraceIdOf(new string('f', 100_000)));
    }

    [Theory, Parity("KP-OBS-01")]
    [InlineData(null, null, null)]
    [InlineData("T", "C", "T")]
    [InlineData("", "C", "C")]
    public async Task With_Javas_setting_a_call_carries_what_Java_nodes_trace_by(string? trace, string? cover, string? expected)
    {
        var time = new ManualTime();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), time: time, settings: (KeplerKeys.Trace.Name, "true"));
        using var page = new Activity("page").Start();
        var context = trace is null ? new CallContext() : new CallContext().With("trace", trace);
        context = cover is null ? context : context.With("trace_to_cover", cover);

        var sent = TraceHeaders.Write(context.Headers, forJava: true, time);

        Assert.Equal(expected ?? page.TraceId.ToHexString(), sent["trace"]);
        Assert.Equal((page.SpanId.ToHexString(), time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)), (sent["span"], sent["start_time"]));
        using (context.Use())
        {
            // The service itself does not see what concerns one hop
            var seen = await client.GetRequiredService<IProbe>().HeadersAsync();
            Assert.Equal(sent["trace"], seen["trace"]);
            Assert.DoesNotContain("span", seen.Keys);
            Assert.DoesNotContain("start_time", seen.Keys);
        }
    }

    [Theory, Parity("KP-OBS-01")]
    [InlineData(512, 'x', true)]
    [InlineData(513, 'x', false)]
    [InlineData(20, '\n', false)]
    public async Task A_peer_cannot_fill_a_span_with_its_trace_state(int length, char last, bool isKept)
    {
        const string Parent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";
        var state = "k=" + new string('v', length - 3) + last;
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder);

        Assert.NotNull(await SendAsync("a.Probe", "headers", new() { ["traceparent"] = Parent, ["tracestate"] = state }));

        await UntilAsync(() => !recorder.Spans.IsEmpty);
        var span = Assert.Single(recorder.Spans);
        Assert.Equal(("0af7651916cd43dd8448eb211c80319c", isKept ? state : null), (span.TraceId.ToHexString(), span.TraceStateString));
    }

    /// <summary>Such as a node that does not sample the request, or an application that has kept the headers of an earlier one.</summary>
    [Fact, Parity("KP-OBS-01")]
    public async Task A_call_belongs_to_the_trace_in_its_headers_if_there_is_no_activity()
    {
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>());
        using var recorder = new TelemetryRecorder();

        using (CallContext.Empty.With("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01").Use())
        {
            await client.GetRequiredService<IProbe>().HeadersAsync();
        }

        await UntilAsync(() => recorder.Spans.Count == 2);
        Assert.All(recorder.Spans, span => Assert.Equal("0af7651916cd43dd8448eb211c80319c", span.TraceId.ToHexString()));
        Assert.Equal("b7ad6b7169203331", Chain(recorder)[0].ParentSpanId.ToHexString());
    }

    [Fact, Parity("KP-OBS-01")]
    public void Without_any_trace_a_Java_node_gets_a_new_one_each_time()
    {
        var first = TraceHeaders.Write(CallContext.Empty.Headers, forJava: true, TimeProvider.System);
        var second = TraceHeaders.Write(CallContext.Empty.Headers, forJava: true, TimeProvider.System);

        Assert.NotEqual(first["trace"], second["trace"]);
        Assert.NotEqual(first["span"], second["span"]);
        Assert.DoesNotContain("traceparent", first.Keys);
        Assert.Same(CallContext.Empty.Headers, TraceHeaders.Write(CallContext.Empty.Headers, forJava: false, TimeProvider.System));
    }

    [Fact, Parity("KP-OBS-01")]
    public async Task A_request_does_not_belong_to_what_the_node_did_when_it_started()
    {
        using var recorder = new TelemetryRecorder();
        using (var start = new Activity("start").Start())
        {
            await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        }

        await SendAsync("a.Probe", "headers", []);

        Assert.Equal(default, Assert.Single(recorder.Spans).ParentSpanId);
    }

    /// <summary>S7-3: whatever happens to them, no call is missed and none counts twice.</summary>
    [Fact, Parity("KP-OBS-02", "KP-RES-14")]
    public async Task Every_call_is_measured_once_with_its_outcome()
    {
        const string Service = "a.Probe/end";
        const string Exceptions = "Kepler.Core.Tests.TelemetryTests+";
        using var recorder = new TelemetryRecorder();
        var provider = await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder);
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), recorder);
        var service = client.GetRequiredService<IProbe>();
        await service.HeadersAsync();
        recorder.Measurements.Clear();
        var made = new ConcurrentDictionary<(string Method, object? Code, object? Error, object? Expected), int>();
        (string How, string? Code, string? Error, string? Expected)[] ends =
        [
            ("fine", null, null, null),
            ("broken", null, Exceptions + "BrokenException", null),
            ("missing", null, null, Exceptions + "MissingException"),
            ("expected", "INTERNAL", "INTERNAL", null),
            ("unexpected", "INTERNAL", "INTERNAL", null),
            ("cancelled", "CANCELLED", "CANCELLED", null),
            ("cancel", "CANCELLED", "CANCELLED", null),
            ("timeout", "DEADLINE_EXCEEDED", "DEADLINE_EXCEEDED", null),
            ("huge", "RESOURCE_EXHAUSTED", "RESOURCE_EXHAUSTED", null),
            ("one-way", null, null, null),
            ("one-way cancelled", "CANCELLED", "CANCELLED", null),
        ];

        await Task.WhenAll(Enumerable.Range(0, 300).Select(async _ =>
        {
            var (how, code, error, expected) = ends[Random.Shared.Next(ends.Length)];
            made.AddOrUpdate((how.StartsWith("one-way", StringComparison.Ordinal) ? "a.Probe/note" : Service, code, error, expected), 1, (_, count) => count + 1);
            using var cancelled = new CancellationTokenSource();
            using var context = (how == "timeout" ? new CallContext { Timeout = TimeSpan.FromMilliseconds(50) } : CallContext.Empty).Use();
            if (how.EndsWith("cancelled", StringComparison.Ordinal))
            {
                await cancelled.CancelAsync();
            }

            var note = _catalogue.Contracts.Single().Operations.Single(operation => operation.IsOneWay);
            var call = how switch
            {
                "one-way" => service.NoteAsync("x"),
                "one-way cancelled" => client.GetRequiredService<ICallInvoker>().InvokeAsync(new Invocation(note, ["x"], CallContext.Empty), cancelled.Token),
                "huge" => service.EndAsync(new string('x', 2 * 1024 * 1024), Cancel),
                "cancel" or "timeout" => service.EndAsync("wait", cancelled.Token),
                _ => service.EndAsync(how, cancelled.Token),
            };
            if (how == "cancel")
            {
                cancelled.CancelAfter(20);
            }

            await call.ContinueWith(_ => { }, TaskScheduler.Default);
            Assert.Equal(error is null && expected is null, call.IsCompletedSuccessfully);
        }));

        Assert.Equal(made.OrderBy(entry => $"{entry.Key}"), Tally(recorder, Made).OrderBy(entry => $"{entry.Key}"));
        Assert.All(recorder.Of(Made), measured => Assert.Equal("kepler", measured.Tags["rpc.system.name"]));
        Assert.All(recorder.Of(Made), measured => Assert.InRange(measured.Value, 0, 30));
        // The provider knows better what was expected
        var served = Tally(recorder, Served);
        Assert.Equal(made.GetValueOrDefault((Service, "INTERNAL", "INTERNAL", null)), served.Where(entry => entry.Key.Code is "INTERNAL").Sum(entry => entry.Value));
        Assert.Equal(["Kepler.Core.Tests.TelemetryTests+DerivedException", null], served.Keys.Where(key => key.Code is "INTERNAL").Select(key => key.Expected).OrderByDescending(expected => expected));
        foreach (var end in made.Where(end => end.Key.Method == Service && end.Key.Code is null))
        {
            Assert.Equal(end.Value, served.GetValueOrDefault(end.Key));
        }

        // Those that ended before they were sent never reached it, and it learns nothing of a cancellation
        await DisposeAsync(client);
        await UntilAsync(() => provider.GetRequiredService<Admission>().Requests == 0);
        // Its services were told when the connection ended
        Assert.NotEqual(0, Tally(recorder, Served).GetValueOrDefault((Service, "CANCELLED", "CANCELLED", null)));
        // One call was made before the measurements began
        Assert.Equal(recorder.Spans.Count(span => span.Kind == ActivityKind.Server), recorder.Of(Served).Count() + 1);
        Assert.Equal(300 + 1, recorder.Spans.Count(span => span.Kind == ActivityKind.Client));
        Assert.All(recorder.Spans, span => Assert.Equal(span.GetTagItem("error.type") is null ? ActivityStatusCode.Unset : ActivityStatusCode.Error, span.Status));
    }

    [Fact, Parity("KP-OBS-02")]
    public async Task The_time_of_a_call_is_that_of_the_clock()
    {
        using var recorder = new TelemetryRecorder(sampling: null);
        var time = new ManualTime();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder, time);
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), recorder, time);
        await client.GetRequiredService<IProbe>().HeadersAsync();
        Assert.Single(recorder.Of(Served));
        recorder.Measurements.Clear();
        using var enough = new CancellationTokenSource();

        var call = client.GetRequiredService<IProbe>().EndAsync("wait", enough.Token);
        await UntilAsync(() => recorder.Now("kepler.server.requests").Single().Value == 1);
        time.Advance(TimeSpan.FromSeconds(2));
        await enough.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(2, Assert.Single(recorder.Of(Made)).Value);
        Assert.Empty(recorder.Spans);
    }

    /// <summary>S7-4: otherwise anyone who reaches the port could fill the memory of the metrics store.</summary>
    [Fact, Parity("KP-OBS-02")]
    public async Task What_a_peer_invents_never_becomes_a_tag()
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder);

        for (var round = 0; round < 50; round++)
        {
            await SendAsync($"s{round}", "headers", []);
            await SendAsync("a.Probe", $"o{round}\n", []);
            await SendAsync("a.Probe", "headers", new() { [$"h{round}"] = "x", ["trace"] = $"t{round}" });
        }

        var tags = recorder.Of(Served).Select(measured => string.Join(' ', measured.Tags.OrderBy(tag => tag.Key).Select(tag => $"{tag.Key}={tag.Value}"))).GroupBy(all => all).ToDictionary(same => same.Key, same => same.Count());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["error.type=NOT_FOUND rpc.method=_OTHER rpc.status_code=NOT_FOUND rpc.system.name=kepler"] = 100,
                ["rpc.method=a.Probe/headers rpc.system.name=kepler"] = 50,
            },
            tags);
        // A trace may say it, because it is a single event
        var unknown = recorder.Spans.Where(span => span.DisplayName == "kepler").Select(span => span.GetTagItem("rpc.method_original")).ToList();
        Assert.Equal(100, unknown.Count);
        Assert.Contains("a.Probe/o7?", unknown);
    }

    [Fact, Parity("KP-OBS-02")]
    public async Task A_generic_call_can_have_any_name_and_so_is_not_told_apart()
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddGenericClient(Key), recorder);

        await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<GenericClient>().InvokeAsync(Key, "nothing", [], [], Cancel));

        Assert.Equal("_OTHER", Assert.Single(recorder.Of(Made)).Tags["rpc.method"]);
        Assert.Equal("a.Probe/nothing", recorder.Spans.Single(span => span.Kind == ActivityKind.Client).GetTagItem("rpc.method_original"));
    }

    [Fact, Parity("KP-OBS-02")]
    public async Task Further_attempts_are_counted_and_belong_to_the_same_span()
    {
        using var recorder = new TelemetryRecorder();
        using var served = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), served, settings: ("com.kepler.connection.impl.defaultserver.max_requests", "1"));
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), recorder, settings: [(KeplerKeys.RetryInterval.Name, "20"), (KeplerKeys.RetryTime.Name, "500")]);
        using var enough = new CancellationTokenSource();
        var service = client.GetRequiredService<IProbe>();
        await service.HeadersAsync();
        var busy = service.EndAsync("wait", enough.Token);
        await UntilAsync(() => client.GetRequiredService<Routing.InstanceTable>().PendingCalls == 1);

        var second = service.EndAsync("fine", Cancel);
        await UntilAsync(() => recorder.Of("kepler.client.retries").Count() >= 2);
        await enough.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => second);
        await Assert.ThrowsAnyAsync<Exception>(() => busy);

        Assert.All(recorder.Of("kepler.client.retries"), retry => Assert.Equal((1, "a.Probe/end", "RESOURCE_EXHAUSTED"), (retry.Value, retry.Tags["rpc.method"], retry.Tags["error.type"])));
        var span = recorder.Spans.Single(span => span.Kind == ActivityKind.Client && span.Events.Any());
        Assert.Equal(recorder.Of("kepler.client.retries").Count(), span.Events.Count());
        Assert.All(span.Events, retry => Assert.Equal("retry", retry.Name));
        // The provider counts what it refuses. The last attempt has no event, and may not have been refused
        Assert.InRange(Tally(served, Served).GetValueOrDefault(("a.Probe/end", "RESOURCE_EXHAUSTED", "RESOURCE_EXHAUSTED", null)), span.Events.Count(), span.Events.Count() + 1);
        Assert.Equal(new Dictionary<string, object?> { ["error.type"] = "RESOURCE_EXHAUSTED", ["server.address"] = "127.0.0.1", ["server.port"] = span.GetTagItem("server.port") }, span.Events.First().Tags.ToDictionary());
    }

    [Fact, Parity("KP-OBS-02")]
    public async Task A_call_within_the_node_is_measured_once_too()
    {
        using var recorder = new TelemetryRecorder();
        var node = await StartAsync(kepler => kepler.Serve<IProbe, Probe>().AddClient<IProbe>(), recorder);
        var service = node.GetRequiredService<IProbe>();

        var headers = await service.HeadersAsync();
        // Ends after its caller has gone on
        await service.NoteAsync("x");
        await UntilAsync(() => recorder.Of(Made).Count() == 2);
        await Assert.ThrowsAsync<MissingException>(() => service.EndAsync("missing", Cancel));
        await node.GetRequiredService<Admission>().DrainAsync(TimeSpan.Zero, Cancel);
        // Goes to the other nodes now, and there is only this one
        await service.NoteAsync("x").ContinueWith(_ => { }, TaskScheduler.Default);

        Assert.Equal(["a.Probe/headers", "a.Probe/note", "a.Probe/end", "a.Probe/note"], recorder.Of(Made).Select(measured => measured.Tags["rpc.method"]));
        Assert.Equal([false, false, false, true], recorder.Of(Made).Select(measured => measured.Tags.ContainsKey("server.address")));
        Assert.Equal([ActivityKind.Internal, ActivityKind.Internal, ActivityKind.Internal, ActivityKind.Client], recorder.Spans.Where(span => span.Kind != ActivityKind.Server).Select(span => span.Kind));
        Assert.Equal(recorder.Spans.First().Id, headers["traceparent"]);
        Assert.Equal(typeof(MissingException).FullName, recorder.Of(Made).ElementAt(2).Tags["kepler.expected_failure"]);
    }

    [Fact, Parity("KP-OBS-03", "KP-SRV-04")]
    public async Task A_call_within_the_node_that_finds_the_queue_full_is_measured_too()
    {
        var full = new ServiceLimit(running: 1, waiting: 0);
        using var taken = full.TryJoin();
        using var recorder = new TelemetryRecorder();
        var node = await StartAsync(
            kepler => kepler.Serve<IProbe, Probe>().AddClient<IProbe>().Services.AddSingleton(provider => new ServiceExports(
                [new ServiceExport(Key, provider.GetRequiredService<ServiceCatalogue>().Find(Key)!, call => call(new Probe())) { Limit = full }])),
            recorder, null, (KeplerKeys.Import.Name, "false"));

        await Assert.ThrowsAsync<KeplerException>(() => node.GetRequiredService<IProbe>().HeadersAsync());
        await node.GetRequiredService<IProbe>().NoteAsync("x");

        await UntilAsync(() => recorder.Of(Made).Count() == 2);
        Assert.All(recorder.Of(Made), measured => Assert.Equal("RESOURCE_EXHAUSTED", measured.Tags["rpc.status_code"]));
    }

    /// <summary>The caller learns no more than from another node, but this one knows what its service threw.</summary>
    [Theory, Parity("KP-OBS-02", "KP-RES-14")]
    [InlineData("expected", null)]
    [InlineData("unexpected", "INTERNAL")]
    public async Task A_failure_within_the_node_is_measured_as_the_provider_sees_it(string how, string? error)
    {
        using var recorder = new TelemetryRecorder();
        var node = await StartAsync(kepler => kepler.Serve<IProbe, Probe>().AddClient<IProbe>(), recorder);
        var service = node.GetRequiredService<IProbe>();

        var failure = await Assert.ThrowsAsync<KeplerException>(() => service.EndAsync(how, Cancel));
        await service.NoteAsync(how);
        await UntilAsync(() => recorder.Of(Made).Count() == 2);

        Assert.Equal(("The service failed", null), (failure.Message, failure.InnerException));
        Assert.All(recorder.Of(Made), measured => Assert.Equal(
            ("INTERNAL", error, error is null ? typeof(DerivedException).FullName : null),
            (measured.Tags["rpc.status_code"], measured.Tags.GetValueOrDefault("error.type"), measured.Tags.GetValueOrDefault("kepler.expected_failure"))));
    }

    [Fact, Parity("KP-OBS-02", "KP-INV-05")]
    public async Task A_one_way_call_that_was_cancelled_before_it_began_does_not_run()
    {
        using var recorder = new TelemetryRecorder();
        var node = await StartAsync(kepler => kepler.Serve<IProbe, Probe>().AddClient<IProbe>(), recorder);
        var note = node.GetRequiredService<ServiceCatalogue>().Contracts.Single().Operations.Single(operation => operation.IsOneWay);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            node.GetRequiredService<ICallInvoker>().InvokeAsync(new Invocation(note, ["unexpected"], CallContext.Empty), new CancellationToken(canceled: true)));

        await UntilAsync(() => node.GetRequiredService<Admission>().Requests == 0);
        Assert.Equal("CANCELLED", Assert.Single(recorder.Of(Made)).Tags["error.type"]);
        // The service fails if it runs
        Assert.Empty(_log.Failures);
    }

    [Fact, Parity("KP-OBS-02", "KP-RES-14")]
    public async Task An_abandoned_one_way_call_is_measured_with_what_it_threw()
    {
        using var recorder = new TelemetryRecorder();
        var held = new TaskCompletionSource();
        var node = await StartAsync(kepler =>
        {
            kepler.Services.AddSingleton(held);
            kepler.Serve<IProbe, Probe>().AddClient<IProbe>();
        }, recorder);

        await node.GetRequiredService<IProbe>().NoteAsync("hold");
        var admission = node.GetRequiredService<Admission>();
        await admission.DrainAsync(TimeSpan.Zero, Cancel);
        Assert.Empty(recorder.Of(Made));
        held.SetResult();
        await UntilAsync(() => admission.Requests == 0);

        Assert.Equal(typeof(DerivedException).FullName, Assert.Single(recorder.Of(Made)).Tags["kepler.expected_failure"]);
    }

    [Fact, Parity("KP-OBS-03")]
    public async Task A_node_reports_what_it_works_on()
    {
        using var recorder = new TelemetryRecorder(sampling: null);
        var provider = await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder);
        await new InMemoryRegistry(_store).PublishAsync(new Instance(Key, new InstanceId("nowhere", 1, "1", "gone")), Cancel);
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), recorder);
        using var enough = new CancellationTokenSource();
        var service = client.GetRequiredService<IProbe>();
        await service.HeadersAsync();

        var calls = Enumerable.Range(0, 3).Select(_ => service.EndAsync("wait", enough.Token)).ToList();
        await UntilAsync(() => recorder.Now("kepler.server.requests").Single().Value == 3);

        Assert.Equal(3, recorder.Now("kepler.client.pending_calls").Single().Value);
        Assert.Equal(1, recorder.Now("kepler.server.connections").Single().Value);
        Assert.InRange(recorder.Now("kepler.server.request_bytes").Single().Value, 3 * 20, 3 * 1000);
        Assert.Equal(0, recorder.Now("kepler.server.reply_bytes").Single().Value);
        Assert.Equal(
            [("a.Probe/1", "connected", 1), ("a.Probe/1", "disconnected", 1)],
            recorder.Now("kepler.client.instances").Select(measured => (measured.Tags["kepler.service"], measured.Tags["kepler.state"], measured.Value)));

        await enough.CancelAsync();
        await Task.WhenAll(calls).ContinueWith(_ => { }, TaskScheduler.Default);
        await UntilAsync(() => recorder.Now("kepler.client.pending_calls").Single().Value == 0);
        await provider.GetRequiredService<Admission>().DrainAsync(TimeSpan.Zero, Cancel);
        Assert.Equal(3, Assert.Single(recorder.Of("kepler.server.abandoned")).Value);
        await UntilAsync(() => recorder.Now("kepler.server.requests").Single().Value == 0);
        Assert.Equal(0, recorder.Now("kepler.server.request_bytes").Single().Value);
    }

    [Fact, Parity("KP-OBS-03", "KP-SRV-04")]
    public async Task A_node_reports_the_calls_that_wait_for_their_turn()
    {
        using var recorder = new TelemetryRecorder(sampling: null);
        var limit = new ServiceLimit(running: 1, waiting: 2);
        var node = await StartAsync(
            kepler => kepler.Serve<IProbe, Probe>().AddClient<IProbe>().Services.AddSingleton(provider => new ServiceExports(
                [new ServiceExport(Key, provider.GetRequiredService<ServiceCatalogue>().Find(Key)!, call => call(new Probe())) { Limit = limit }])),
            recorder);
        using var enough = new CancellationTokenSource();

        var calls = Enumerable.Range(0, 3).Select(_ => node.GetRequiredService<IProbe>().EndAsync("wait", enough.Token)).ToList();

        await UntilAsync(() => recorder.Now("kepler.server.waiting_calls").Single() is { Value: 2 } waiting && Equals(waiting.Tags["kepler.service"], "a.Probe/1"));
        await enough.CancelAsync();
        await Task.WhenAll(calls).ContinueWith(_ => { }, TaskScheduler.Default);
        await UntilAsync(() => recorder.Now("kepler.server.waiting_calls").Single().Value == 0);
    }

    [Fact, Parity("KP-OBS-03")]
    public async Task Calls_on_an_instance_that_has_left_the_registry_still_count()
    {
        using var recorder = new TelemetryRecorder(sampling: null);
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>(), recorder);
        using var enough = new CancellationTokenSource();
        var call = client.GetRequiredService<IProbe>().EndAsync("wait", enough.Token);
        await UntilAsync(() => recorder.Now("kepler.client.pending_calls").Single().Value == 1);

        client.GetRequiredService<Routing.InstanceTable>().Update(Key, []);

        Assert.Equal(1, recorder.Now("kepler.client.pending_calls").Single().Value);
        await enough.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await UntilAsync(() => recorder.Now("kepler.client.pending_calls").Single().Value == 0);
    }

    [Fact, Parity("KP-OBS-03")]
    public async Task Requests_that_cannot_be_answered_are_counted()
    {
        using var recorder = new TelemetryRecorder();
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>(), recorder);
        await using var peer = await _transport.ConnectAsync("127.0.0.1", await PortAsync(), Cancel);

        await peer.SendAsync(new Frame(1, new byte[] { 1, 2, 3 }), Cancel);

        await UntilAsync(() => recorder.Of("kepler.server.lost").Count() == 1);
        Assert.Empty(recorder.Of(Served));
    }

    [Fact, Parity("KP-RES-14")]
    public async Task An_expected_failure_is_logged_for_debugging_only()
    {
        await StartAsync(kepler => kepler.Serve<IProbe, Probe>());
        var client = await StartAsync(kepler => kepler.AddClient<IProbe>());

        foreach (var how in (string[])["expected", "unexpected"])
        {
            // The caller sees no difference
            var failure = await Assert.ThrowsAsync<KeplerException>(() => client.GetRequiredService<IProbe>().EndAsync(how, Cancel));
            Assert.Equal((FailureCode.Internal, "The service failed"), (failure.Code, failure.Message));
        }

        Assert.Equal([(LogLevel.Debug, typeof(DerivedException)), (LogLevel.Error, typeof(InvalidOperationException))], _log.Failures);
    }

    [KeplerService("a.Vague")]
    private interface IVague
    {
        [KeplerExpected]
        Task NothingAsync();

        [KeplerExpected(typeof(string))]
        Task TextAsync();

        [KeplerExpected(typeof(TimeoutException))]
        Task FineAsync();
    }

    [Fact, Parity("KP-RES-14")]
    public void An_operation_must_name_the_exceptions_that_it_expects()
    {
        var problems = Assert.Throws<ContractException>(() => new ServiceCatalogue([typeof(IVague)])).Message;

        Assert.Contains("NothingAsync must name", problems, StringComparison.Ordinal);
        Assert.Contains("TextAsync must name", problems, StringComparison.Ordinal);
        Assert.DoesNotContain("FineAsync", problems, StringComparison.Ordinal);
    }

    /// <summary>S7-5.</summary>
    [Fact, Parity("KP-OBS-02")]
    public void Without_a_listener_telemetry_costs_no_memory()
    {
        using var telemetry = new NodeTelemetry(new Meter("test"));
        var head = new RequestHead(Key, "headers", new byte[4], CallContext.Empty.Headers);
        Observe();
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var round = 0; round < 1000; round++)
        {
            Observe();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Observe()
        {
            Assert.False(telemetry.ObservesCalls);
            Assert.Null(telemetry.Receive(head, "a.Probe/headers", TimeProvider.System));
            Assert.Same(head.Headers, TraceHeaders.Write(CallContext.Empty.Headers, forJava: false, TimeProvider.System));
            telemetry.Retried("a.Probe/headers", FailureCode.Unavailable);
        }
    }

    private readonly ServiceCatalogue _catalogue = new([typeof(IProbe)]);

    private static Dictionary<(string Method, object? Code, object? Error, object? Expected), int> Tally(TelemetryRecorder recorder, string instrument) => recorder.Of(instrument)
        .GroupBy(measured => ((string)measured.Tags["rpc.method"]!, measured.Tags.GetValueOrDefault("rpc.status_code"), measured.Tags.GetValueOrDefault("error.type"), measured.Tags.GetValueOrDefault("kepler.expected_failure")))
        .ToDictionary(same => same.Key, same => same.Count());

    /// <summary>From the outermost span to the innermost. Fails unless each is the parent of the next.</summary>
    private static List<Activity> Chain(TelemetryRecorder recorder)
    {
        var all = recorder.Spans.ToList();
        var chain = new List<Activity> { all.Single(span => all.TrueForAll(other => other.SpanId != span.ParentSpanId)) };
        while (chain.Count < all.Count)
        {
            chain.Add(all.Single(span => span.ParentSpanId == chain[^1].SpanId));
        }

        return chain;
    }

    /// <summary>Sends a request as a Java node would.</summary>
    /// <returns>Null if it failed.</returns>
    private async Task<Dictionary<string, string?>?> SendAsync(string service, string operation, Dictionary<string, string?> headers)
    {
        await using var peer = await _transport.ConnectAsync("127.0.0.1", await PortAsync(), Cancel);
        var codec = new HessianCodec(HessianVersion.Hessian1, _catalogue.Types);
        var output = new ArrayBufferWriter<byte>();
        codec.WriteRequest(output, new RequestHead(new ServiceKey(service, "1"), operation, new byte[4], headers), [], []);
        await peer.SendAsync(new Frame(codec.SerialId, output.WrittenMemory), Cancel);
        var reply = Assert.NotNull(await peer.ReceiveAsync(Cancel));
        return codec.ScanReply(reply.Payload).Succeeded
            ? (Dictionary<string, string?>?)codec.ReadResult(reply.Payload, _catalogue.Contracts.Single().Operations.Single(each => each.Name == "headers").Result)
            : null;
    }

    private async Task<int> PortAsync()
    {
        IReadOnlyList<Instance> found = [];
        await new InMemoryRegistry(_store).ObserveAsync(Key, instances => found = instances, Cancel);
        return Assert.Single(found).Id.Port;
    }

    private async Task<ServiceProvider> StartAsync(Action<KeplerBuilder> configure, TelemetryRecorder? recorder = null, TimeProvider? time = null, params (string Key, string Value)[] settings)
    {
        (string, string)[] all = [(KeplerKeys.AddressCheck.Name, "false"), (KeplerKeys.AddressPattern.Name, "lo.*"), (KeplerKeys.WithdrawalGrace.Name, "0"), .. settings];
        var services = new ServiceCollection().AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(_log))
            .AddSingleton<IServiceRegistry>(new InMemoryRegistry(_store)).AddSingleton(time ?? TimeProvider.System)
            .AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(all.Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build());
        if (recorder is not null)
        {
            services.AddSingleton<IMeterFactory>(recorder);
        }

        var node = services.AddKepler(configure).BuildServiceProvider();
        _nodes.Add(node);
        var service = (IHostedLifecycleService)node.GetRequiredService<IHostedService>();
        await service.StartAsync(Cancel);
        await service.StartedAsync(Cancel);
        return node;
    }

    private async Task DisposeAsync(ServiceProvider node)
    {
        _nodes.Remove(node);
        await node.DisposeAsync();
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(5, Cancel);
        }
    }

    /// <summary>Keeps the failures of services.</summary>
    private sealed class Log : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(LogLevel Level, Type Failure)> Failures { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                Failures.Enqueue((logLevel, exception.GetType()));
            }
        }

        public void Dispose()
        {
        }
    }
}
