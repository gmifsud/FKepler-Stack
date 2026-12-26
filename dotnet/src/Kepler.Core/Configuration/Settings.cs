using System.Collections.Frozen;
using Kepler.Messages;

namespace Kepler.Configuration;

/// <summary>An immutable snapshot of the configuration.</summary>
public sealed class Settings
{
    private const string KeplerPrefix = "com.kepler.";

    // What Java's String.trim removes. .NET's also removes characters such as U+00A0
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

    /// <summary>A name and a value as every node reads them.</summary>
    public static (string Name, string Value) Plain(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return (name.Trim(JavaBlanks).ToLowerInvariant(), value.Trim(JavaBlanks));
    }

    /// <summary>These settings with those that differ from what is <see cref="Shown"/>.</summary>
    /// <param name="names">Which ones do.</param>
    /// <exception cref="InvalidSettingException">One of them has no effect while the node runs, or not that value.</exception>
    internal Settings With(IReadOnlyDictionary<string, string> pushed, IReadOnlyCollection<string> profiles, out IReadOnlyList<string> names)
    {
        var shown = Shown();
        var changes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (given, untrimmed) in pushed)
        {
            var (name, value) = Plain(given, untrimmed);
            if (shown.GetValueOrDefault(name) == value)
            {
                continue;
            }

            var plain = PlainName(name);
            var readable = PeerText.Shown(name);
            if (plain is null || KeplerKeys.Find(plain) is not { } key || !KeplerKeys.Live.TryGetValue(key, out var needed))
            {
                throw new InvalidSettingException(readable, "left out of a push, because it cannot change while the node runs");
            }

            if (needed is not null && !Get(needed))
            {
                throw new InvalidSettingException(readable, $"left out of a push, because it has no effect without '{needed.Name}', which cannot change while the node runs");
            }

            if (plain.Length < name.Length && !(_profiles && profiles.Contains(name[..^(plain.Length + 1)], StringComparer.OrdinalIgnoreCase)))
            {
                throw new InvalidSettingException(readable, "left out of a push, because nothing here has this profile");
            }

            // The key itself is about all other members, and nobody asks a profile for that
            if (key.HasMembers && plain.Length == key.Name.Length && plain.Length < name.Length)
            {
                throw new InvalidSettingException(readable, "left out of a push, because it has no effect with a profile");
            }

            key.Check(readable, value);
            changes[name] = value;
        }

        names = [.. changes.Keys];
        return changes.Count == 0 ? this : new Settings(_values.Concat(changes));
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
