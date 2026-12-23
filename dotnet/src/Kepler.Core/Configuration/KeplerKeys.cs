namespace Kepler.Configuration;

/// <summary>Every setting the port uses. The reference is docs/configuration-keys.md.</summary>
public static class KeplerKeys
{
    /// <summary>Whether <c>&lt;profile&gt;.&lt;key&gt;</c> overrides <c>&lt;key&gt;</c>.</summary>
    public static SettingKey<bool> ProfilesEnabled { get; } = SettingKey.Flag("com.kepler.config.profile.enabled", false);

    public static IReadOnlyList<SettingKey> All { get; } = [ProfilesEnabled];
}
