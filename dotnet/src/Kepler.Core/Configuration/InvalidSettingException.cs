namespace Kepler.Configuration;

/// <summary>A setting has a value that its format does not allow. The value is left out, because it could be a secret.</summary>
public sealed class InvalidSettingException(string key, string format)
    : Exception($"Setting '{key}' must be {format}")
{
    public string Key { get; } = key;
}
