using System.Collections.Immutable;
using Kepler.Configuration;
using Kepler.Telemetry;

namespace Kepler.Calls;

/// <summary>What the settings say about calls to one service.</summary>
/// <param name="Timeout">For the whole call. Zero or less for none, as in Java.</param>
/// <param name="RetryTime">How long after its start a call may begin another attempt.</param>
/// <param name="RetryInterval">The pause before an attempt that is likely to meet the same instance again.</param>
/// <param name="Tag">Which instances to prefer, if the call does not say so itself.</param>
/// <param name="AccessToken">The header and the secret that the service expects. Null for none.</param>
/// <param name="SendsConnectToken">Whether a call carries the token that the chosen instance has published.</param>
/// <param name="TracesForJava">Whether a call carries what Java nodes trace it by.</param>
public sealed record CallPolicy(TimeSpan Timeout, TimeSpan RetryTime, TimeSpan RetryInterval, string Tag, KeyValuePair<string, string>? AccessToken, bool SendsConnectToken, bool TracesForJava)
{
    /// <exception cref="InvalidSettingException">A setting cannot work.</exception>
    public static CallPolicy From(Settings settings, string? profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var interval = settings.Get(KeplerKeys.RetryInterval, profile);
        return new CallPolicy(
            TimeSpan.FromMilliseconds(settings.Get(KeplerKeys.CallTimeout, profile)),
            TimeSpan.FromMilliseconds(settings.Get(KeplerKeys.RetryTime, profile)),
            interval > 0 ? TimeSpan.FromMilliseconds(interval) : throw new InvalidSettingException(KeplerKeys.RetryInterval.Name, "more than zero"),
            settings.Get(KeplerKeys.HostTag, profile),
            Calls.AccessToken.From(settings, profile),
            settings.Get(KeplerKeys.ConnectTokenEnabled),
            settings.Get(KeplerKeys.Trace, profile));
    }

    internal string TagOf(CallContext context) =>
        // Code that comes from Java may set the header itself
        context.Tag ?? context.Headers.GetValueOrDefault(KeplerKeys.HostTag.Name) ?? Tag;

    /// <summary>What a request carries, whichever instance gets it.</summary>
    internal ImmutableDictionary<string, string?> HeadersOf(CallContext context, TimeProvider time)
    {
        var tag = TagOf(context);
        var headers = tag.Length > 0 ? context.Headers.SetItem(KeplerKeys.HostTag.Name, tag) : context.Headers.Remove(KeplerKeys.HostTag.Name);
        return TraceHeaders.Write(AccessToken is { } token ? headers.SetItem(token.Key, token.Value) : headers, TracesForJava, time);
    }
}
