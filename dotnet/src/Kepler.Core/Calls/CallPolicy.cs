using Kepler.Configuration;

namespace Kepler.Calls;

/// <summary>What the settings say about calls to one service.</summary>
/// <param name="Timeout">For the whole call. Zero or less for none, as in Java.</param>
/// <param name="RetryTime">How long after its start a call may begin another attempt.</param>
/// <param name="RetryInterval">The pause before an attempt that is likely to meet the same instance again.</param>
/// <param name="Tag">Which instances to prefer, if the call does not say so itself.</param>
public sealed record CallPolicy(TimeSpan Timeout, TimeSpan RetryTime, TimeSpan RetryInterval, string Tag)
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
            settings.Get(KeplerKeys.HostTag, profile));
    }
}
