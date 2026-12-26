namespace Kepler.Configuration;

/// <summary>
/// The settings in force. A push replaces them as a whole. Whoever needs several values that belong together reads
/// <see cref="Now"/> once.
/// </summary>
public sealed class CurrentSettings(Settings initial)
{
    private readonly Lock _gate = new();
    private volatile Settings _now = initial;

    public Settings Now => _now;

    /// <summary>Changes some settings while the node runs: all of them, or none.</summary>
    /// <param name="pushed">
    /// By name, with or without a profile. What others are shown already is no change, so they can write back everything they have
    /// read. A setting that is missing stays as it is.
    /// </param>
    /// <param name="profiles">The profiles that anything here uses.</param>
    /// <param name="check">Throws <see cref="InvalidSettingException"/> if the node cannot work with the new settings.</param>
    /// <returns>The names of the settings that have changed.</returns>
    /// <exception cref="InvalidSettingException">Everything stays as it was.</exception>
    public IReadOnlyList<string> Push(IReadOnlyDictionary<string, string> pushed, IReadOnlyCollection<string> profiles, Action<Settings> check)
    {
        ArgumentNullException.ThrowIfNull(pushed);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(check);
        lock (_gate)
        {
            var changed = _now.With(pushed, profiles, out var names);
            if (names.Count > 0)
            {
                check(changed);
                _now = changed;
            }

            return names;
        }
    }
}

/// <summary>Something that follows from the settings. It is worked out again only when they have changed.</summary>
public sealed class Derived<T>(CurrentSettings settings, Func<Settings, T> derive) where T : class
{
    private volatile Version? _latest;

    public T Now => For(settings.Now);

    /// <param name="read">What the caller has read, for everything that it does to agree.</param>
    internal T For(Settings read)
    {
        var latest = _latest;
        if (latest is null || latest.Settings != read)
        {
            // Two callers can do this at once, or one with settings that have just been replaced. That costs time, and changes nothing
            _latest = latest = new Version(read, derive(read));
        }

        return latest.Value;
    }

    private sealed record Version(Settings Settings, T Value);
}
