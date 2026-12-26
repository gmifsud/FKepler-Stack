using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Kepler.Telemetry;

/// <summary>
/// How a trace travels: in the W3C headers, which Java nodes pass on unread, and in Java's own. See
/// docs/dotnet-port/wire-contract.md § Headers.
/// </summary>
internal static class TraceHeaders
{
    public const string Trace = "trace";
    public const string Span = "span";
    public const string StartTime = "start_time";
    private const string TraceToCover = "trace_to_cover";
    private const string TraceParent = "traceparent";
    private const string TraceState = "tracestate";

    private const int TraceIdDigits = 32;
    private const int SpanIdDigits = 16;

    /// <summary>What the W3C asks everyone to pass on. Spans wait in memory, so a peer must not decide on their size.</summary>
    private const int MaxTraceState = 512;

    /// <summary>What the headers say about where a call comes from. Empty if they say nothing.</summary>
    public static ActivityContext Parent(IReadOnlyDictionary<string, string?> headers)
    {
        if (ActivityContext.TryParse(headers.GetValueOrDefault(TraceParent), StateOf(headers), isRemote: true, out var parent))
        {
            return parent;
        }

        // Java says nothing about sampling. A trace that it began is one that somebody wants
        return headers.GetValueOrDefault(Trace) is { Length: > 0 } trace
            ? new ActivityContext(TraceIdOf(trace), SpanIdOf(headers.GetValueOrDefault(Span)), ActivityTraceFlags.Recorded, isRemote: true)
            : default;
    }

    /// <summary>
    /// Java's ID as a W3C one: the same number if it is hexadecimal and fits, as Java's own IDs do, or else a hash. The IDs that
    /// <see cref="Write"/> creates stay as they are.
    /// </summary>
    internal static ActivityTraceId TraceIdOf(string trace)
    {
        // A UUID has four hyphens
        var digits = trace.Length <= TraceIdDigits + 4 ? trace.Replace("-", "", StringComparison.Ordinal) : trace;
        return digits.Length <= TraceIdDigits && IsNumber(digits)
            ? ActivityTraceId.CreateFromString(digits.ToLowerInvariant().PadLeft(TraceIdDigits, '0'))
            : ActivityTraceId.CreateFromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(trace)).AsSpan(0, TraceIdDigits / 2));
    }

    /// <summary>What a request carries: the current activity as its parent, or else what the headers hold already.</summary>
    /// <param name="forJava">Whether to do what a Java node does with tracing on.</param>
    public static ImmutableDictionary<string, string?> Write(ImmutableDictionary<string, string?> headers, bool forJava, TimeProvider time)
    {
        var activity = Activity.Current is { IdFormat: ActivityIdFormat.W3C } current ? current : null;
        if (activity is not null)
        {
            headers = headers.SetItem(TraceParent, activity.Id);
            headers = string.IsNullOrEmpty(activity.TraceStateString) ? headers.Remove(TraceState) : headers.SetItem(TraceState, activity.TraceStateString);
        }

        if (!forJava)
        {
            return headers;
        }

        // Never replaced: Java nodes on both sides must see the same
        if (string.IsNullOrEmpty(headers.GetValueOrDefault(Trace)))
        {
            headers = headers.SetItem(Trace, headers.GetValueOrDefault(TraceToCover) is { Length: > 0 } cover ? cover
                : Parent(headers) is var parent && parent.TraceId != default ? parent.TraceId.ToHexString()
                : ActivityTraceId.CreateRandom().ToHexString());
        }

        return headers.SetItem(Span, (activity?.SpanId ?? ActivitySpanId.CreateRandom()).ToHexString())
            .SetItem(StartTime, time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Null if it is not fit to be kept: the trace goes on without it.</summary>
    private static string? StateOf(IReadOnlyDictionary<string, string?> headers) =>
        headers.GetValueOrDefault(TraceState) is { Length: <= MaxTraceState } state && !state.Any(char.IsControl) ? state : null;

    private static ActivitySpanId SpanIdOf(string? span) => span is { Length: >= SpanIdDigits } && IsNumber(span[^SpanIdDigits..])
        ? ActivitySpanId.CreateFromString(span[^SpanIdDigits..].ToLowerInvariant())
        : default;

    /// <summary>Zero is not one: in both formats it means that there is no ID.</summary>
    private static bool IsNumber(string digits) => digits.All(char.IsAsciiHexDigit) && digits.AsSpan().ContainsAnyExcept('0');
}
