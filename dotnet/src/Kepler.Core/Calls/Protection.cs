using Kepler.Configuration;

namespace Kepler.Calls;

/// <summary>How the calls to one service are protected.</summary>
/// <param name="Limit">The most calls at once.</param>
/// <param name="FallsBack">Whether a local implementation answers when no instance could.</param>
/// <param name="IsSwitchedOff">Whether no call leaves the node.</param>
public sealed record Protection(int Limit, bool FallsBack, bool IsSwitchedOff)
{
    public static Protection None { get; } = new(int.MaxValue, FallsBack: false, IsSwitchedOff: false);

    /// <exception cref="InvalidSettingException">A setting cannot work.</exception>
    public static Protection From(Settings settings, string? profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new Protection(
            !settings.Get(KeplerKeys.ClientLimitEnabled, profile) ? int.MaxValue
                : settings.Get(KeplerKeys.ClientLimit, profile) is > 0 and var limit ? limit
                : throw new InvalidSettingException(KeplerKeys.ClientLimit.Name, "more than zero"),
            settings.Get(KeplerKeys.FallbackEnabled, profile),
            settings.Get(KeplerKeys.DemoteEnabled) && settings.Get(KeplerKeys.Demote, profile));
    }
}
