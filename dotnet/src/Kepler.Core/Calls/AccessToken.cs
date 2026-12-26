using Kepler.Configuration;

namespace Kepler.Calls;

/// <summary>The secret that the callers of a service share with it.</summary>
public static class AccessToken
{
    /// <returns>The header and the secret, or null if access tokens are off.</returns>
    /// <exception cref="InvalidSettingException">They are on, and there is no secret. Java then lets in whoever sends none.</exception>
    public static KeyValuePair<string, string>? From(Settings settings, string? profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Get(KeplerKeys.AccessTokenEnabled))
        {
            return null;
        }

        return settings.Get(KeplerKeys.AccessToken, profile) is { Length: > 0 } secret
            ? KeyValuePair.Create(settings.Get(KeplerKeys.AccessTokenHeader), secret)
            : throw new InvalidSettingException(KeplerKeys.AccessToken.Name, $"set for every service, because '{KeplerKeys.AccessTokenEnabled.Name}' is on");
    }
}
