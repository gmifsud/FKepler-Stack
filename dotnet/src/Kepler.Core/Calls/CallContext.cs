using System.Collections.Frozen;
using System.Collections.Immutable;
using Kepler.Configuration;
using Kepler.Telemetry;

namespace Kepler.Calls;

/// <summary>
/// What accompanies a call besides its arguments. Immutable, so nothing that one call adds can leak into another.
/// </summary>
public sealed record CallContext
{
    private static readonly AsyncLocal<CallContext?> Ambient = new();

    public static CallContext Empty { get; } = new();

    /// <summary>The context for calls that this code makes. Flows into the methods it calls, and never back.</summary>
    public static CallContext Current => Ambient.Value ?? Empty;

    public ImmutableDictionary<string, string?> Headers { get; init; } = ImmutableDictionary<string, string?>.Empty;

    /// <summary>
    /// The tags that a provider should have, separated by commas, the preferred one first. Null for the setting, empty for none.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>How long a call may take in all. Null for the setting.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>
    /// The only instance that may get the call, by its sid (<c>com.kepler.host.impl.serverhost.sid</c>). Tags and weights do not
    /// matter then. If it is not there, the call fails. Null for any instance. The calls of the service that answers are free again.
    /// </summary>
    public string? Instance { get; init; }

    /// <summary>When the request ends that this context belongs to. No call outlasts it. Null if it does not say.</summary>
    internal Deadline? Deadline { get; init; }

    /// <summary>Whether this is meant to have no deadline, even where there is one.</summary>
    private bool IsDetached { get; init; }

    /// <summary>
    /// The same context for work that may outlast the request that caused it, such as cleaning up. Otherwise its calls fail when
    /// the time of that request is over.
    /// </summary>
    public CallContext WithoutDeadline() => this with { Deadline = null, IsDetached = true };

    /// <summary>The context for a service that answers a request. What the caller sent goes on to the calls that the service makes.</summary>
    /// <param name="isSecret">Whether a header goes no further. Neither does anything else that concerns one hop only.</param>
    internal static CallContext Received(IReadOnlyDictionary<string, string?> headers, Func<string, bool> isSecret) => new()
    {
        Headers = Empty.Headers.AddRange(headers.Where(header => !isSecret(header.Key) && !HopHeaders.Contains(header.Key))),
        // A call for a trial version stays in it all the way down
        Tag = headers.GetValueOrDefault(KeplerKeys.HostTag.Name),
    };

    /// <summary>In milliseconds since 1970, by the clock of the caller. If it is negative, a Java provider never replies.</summary>
    internal const string JavaDeadline = "com.kepler.ack.impl.ackfuture.timeout_propagate";

    private static readonly FrozenSet<string> HopHeaders = [KeplerKeys.HostTag.Name, KeplerKeys.HostToken.Name, GenericClient.Marker, JavaDeadline, Budget.Header, TraceHeaders.Span, TraceHeaders.StartTime];

    public CallContext With(string header, string? value) => this with { Headers = Headers.SetItem(header, value) };

    /// <summary>
    /// Makes this the <see cref="Current"/> context until the result is disposed. A service that uses a context of its own still
    /// works for its caller, so the deadline stays, unless this comes from <see cref="WithoutDeadline"/>.
    /// </summary>
    public IDisposable Use() => (!IsDetached && Ambient.Value?.Deadline is { } ends ? this with { Deadline = Calls.Deadline.Earlier(Deadline, ends) } : this).Replace();

    /// <summary>Like <see cref="Use"/>, for work that has no part in what the current context belongs to.</summary>
    internal IDisposable Replace()
    {
        var scope = new Scope(Ambient.Value);
        Ambient.Value = this;
        return scope;
    }

    private sealed class Scope(CallContext? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
