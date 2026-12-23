using System.Diagnostics;
using System.Text.RegularExpressions;
using Kepler.Calls;
using Kepler.Hosting;

namespace Kepler.Interop.Tests;

/// <summary>One trace over nodes of both kinds: the exit test of slice S7. The Java nodes are unmodified, with headers and tracing on.</summary>
[CollectionDefinition(nameof(TraceTests), DisableParallelization = true), Collection(nameof(TraceTests))]
public sealed partial class TraceTests(Oracle oracle) : IDisposable
{
    private static readonly (string, string)[] Tracing = [("com.kepler.header.headers.enabled", "true"), ("com.kepler.trace.trace.enabled", "true")];

    private readonly string _root = $"/trace{Guid.NewGuid():N}";
    private readonly TelemetryRecorder _recorder = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _recorder.Dispose();

    [Fact, Parity("KP-OBS-01")]
    public async Task A_trace_that_Java_began_goes_through_NET_to_Java()
    {
        await using var last = await oracle.ServerAsync(_root, Tracing, "hop", "last");
        await using var first = await Node.StartAsync(oracle, _root, kepler => kepler.Serve<IFirstHop, Middle>().AddClient<ILastHop>());
        await using var client = oracle.StartClient(_root, Tracing, "chain");

        var line = (await client.LineAsync("CHAIN ", TimeSpan.FromSeconds(60))).Split(' ', 2);

        var (trace, seen) = (line[0], line[1]);
        Assert.Matches("^[0-9A-F]{24}$", trace);
        var spans = await SpansAsync(2);
        Assert.Equal([ActivityKind.Server, ActivityKind.Client], spans.Select(span => span.Kind));
        Assert.All(spans, span => Assert.Equal($"00000000{trace.ToLowerInvariant()}", span.TraceId.ToHexString()));
        Assert.Equal(trace, spans[0].GetTagItem("kepler.trace"));
        Assert.Equal($"net trace={trace};java trace={trace} traceparent={spans[1].Id};", seen);
    }

    /// <summary>The settings of the .NET nodes do not matter: the W3C header alone holds the trace together.</summary>
    [Theory, Parity("KP-OBS-01")]
    [InlineData("false")]
    [InlineData("true")]
    public async Task A_trace_that_NET_began_goes_through_Java_to_NET(string forJava)
    {
        await using var last = await Node.StartAsync(oracle, _root, kepler => kepler.Serve<ILastHop, End>());
        await using var first = await oracle.ServerAsync(_root, Tracing, "hop", "first");
        await using var client = await Node.StartAsync(oracle, _root, kepler => kepler.AddClient<IFirstHop>(), ("com.kepler.trace.trace.enabled", forJava), ("com.kepler.ack.impl.ackfuture.timeout", "20000"));

        var seen = await SettledAsync(() => client.Get<IFirstHop>().PassAsync(""));

        var spans = await SpansAsync(2);
        Assert.Equal([ActivityKind.Client, ActivityKind.Server], spans.Select(span => span.Kind));
        Assert.Equal((spans[0].TraceId, spans[0].SpanId), (spans[1].TraceId, spans[1].ParentSpanId));
        var trace = SeenPattern().Match(seen);
        Assert.True(trace.Success, seen);
        Assert.Equal(spans[0].Id, trace.Groups["parent"].Value);
        // Without the setting, Java receives none, and creates one for the next node only
        Assert.Equal(forJava == "true" ? spans[0].TraceId.ToHexString() : "null", trace.Groups["first"].Value);
        Assert.Matches(forJava == "true" ? spans[0].TraceId.ToHexString() : "^[0-9A-F]{24}$", trace.Groups["last"].Value);
    }

    /// <summary>Java needs a moment to find the last node. The calls until then fail, and leave spans.</summary>
    private async Task<string> SettledAsync(Func<Task<string>> call)
    {
        for (var started = Stopwatch.StartNew(); ;)
        {
            _recorder.Spans.Clear();
            try
            {
                return await call();
            }
            catch (KeplerException) when (started.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(200, Cancel);
            }
        }
    }

    /// <summary>The spans of the last call, from the outermost to the innermost.</summary>
    private async Task<IReadOnlyList<Activity>> SpansAsync(int count)
    {
        for (var started = Stopwatch.StartNew(); _recorder.Spans.Count < count && started.Elapsed < TimeSpan.FromSeconds(10);)
        {
            await Task.Delay(10, Cancel);
        }

        return [.. _recorder.Spans.OrderByDescending(span => span.StartTimeUtc).Take(count).Reverse()];
    }

    [GeneratedRegex("^java trace=(?<first>[^ ]*) traceparent=(?<parent>[^;]*);net trace=(?<last>[^;]*);$")]
    private static partial Regex SeenPattern();

    private static string Seen() => $"net trace={CallContext.Current.Headers.GetValueOrDefault("trace")};";

    private sealed class Middle(ILastHop next) : IFirstHop
    {
        public Task<string> PassAsync(string seen) => next.PassAsync(seen + Seen());
    }

    private sealed class End : ILastHop
    {
        public Task<string> PassAsync(string seen, CancellationToken cancellationToken) => Task.FromResult(seen + Seen());
    }
}
