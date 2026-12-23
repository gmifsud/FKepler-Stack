using System.Collections.Immutable;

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

    public CallContext With(string header, string? value) => this with { Headers = Headers.SetItem(header, value) };

    /// <summary>Makes this the <see cref="Current"/> context until the result is disposed.</summary>
    public IDisposable Use()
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
