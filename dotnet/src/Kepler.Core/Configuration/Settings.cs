using System.Collections.Frozen;

namespace Kepler.Configuration;

/// <summary>An immutable snapshot of the configuration.</summary>
public sealed class Settings
{
    private const string KeplerPrefix = "com.kepler.";

    /// <summary>What Java's <c>String.trim</c> removes. .NET's also removes characters such as U+00A0.</summary>
    private static readonly char[] JavaBlanks = [.. Enumerable.Range(0, ' ' + 1).Select(code => (char)code)];

    private readonly FrozenDictionary<string, string> _values;
    private readonly bool _profiles;

    /// <summary>Later entries replace earlier ones that have the same key.</summary>
    public Settings(IEnumerable<KeyValuePair<string, string>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            latest[key.Trim(JavaBlanks)] = value.Trim(JavaBlanks);
        }

        _values = latest.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _profiles = Get(KeplerKeys.ProfilesEnabled);
    }

    /// <summary>Reads the profile's value, then the plain value, then the default.</summary>
    /// <exception cref="InvalidSettingException">The value does not have the key's format.</exception>
    public T Get<T>(SettingKey<T> key, string? profile = null) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(key);
        return (_profiles && !string.IsNullOrEmpty(profile) && key.TryRead(_values, $"{profile}.{key.Name}", out var value))
            || key.TryRead(_values, key.Name, out value)
            ? value
            : key.Default;
    }

    /// <summary>The settings whose names begin with a key and a full stop, by the rest of the name. Those of the profile win.</summary>
    /// <exception cref="InvalidSettingException">A value does not have the key's format.</exception>
    public IReadOnlyDictionary<string, T> MembersOf<T>(SettingKey<T> key, string? profile = null) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(key);
        var members = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        string[] prefixes = _profiles && !string.IsNullOrEmpty(profile) ? [$"{key.Name}.", $"{profile}.{key.Name}."] : [$"{key.Name}."];
        foreach (var prefix in prefixes)
        {
            foreach (var name in _values.Keys.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (key.TryRead(_values, name, out var value))
                {
                    members[name[prefix.Length..]] = value;
                }
            }
        }

        return members;
    }

    /// <summary>
    /// What others may see: the settings that are set, are known to the port, and are no secret. Anything else could be one.
    /// Names are in lower case, as in Java.
    /// </summary>
    public IReadOnlyDictionary<string, string> Shown()
    {
        var shown = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in _values)
        {
            if (PlainName(name) is { } plain && KeplerKeys.Find(plain) is { IsSecret: false })
            {
                shown.Add(name.ToLowerInvariant(), value);
            }
        }

        return shown;
    }

    /// <summary>Kepler keys that are set but not in <paramref name="used"/>: typing errors, and Java settings the port does not have.</summary>
    public IEnumerable<string> UnusedKeplerKeys(IEnumerable<SettingKey> used)
    {
        var names = used.ToLookup(key => key.HasMembers, key => key.Name);
        var plain = names.SelectMany(name => name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _values.Keys.Where(key => PlainName(key) is { } name && !plain.Contains(name) && !names[true].Any(family => name.StartsWith($"{family}.", StringComparison.OrdinalIgnoreCase))).Order(StringComparer.Ordinal);
    }

    /// <summary>The key without its profile, or null if it is not a Kepler key.</summary>
    private static string? PlainName(string key)
    {
        if (key.StartsWith(KeplerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return key;
        }

        var profileEnd = key.IndexOf('.' + KeplerPrefix, StringComparison.OrdinalIgnoreCase);
        return profileEnd < 0 ? null : key[(profileEnd + 1)..];
    }
}
