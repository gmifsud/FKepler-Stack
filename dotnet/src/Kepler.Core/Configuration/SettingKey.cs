using System.Globalization;

namespace Kepler.Configuration;

/// <summary>A setting's name, default and format. Names are the Java stack's, so both stacks can share a file.</summary>
public abstract class SettingKey
{
    private protected SettingKey(string name)
    {
        // Java looks keys up in lower case and never finds one that is not
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsUpper))
        {
            throw new ArgumentException($"A setting name must be lower case: '{name}'", nameof(name));
        }

        Name = name;
    }

    public string Name { get; }

    /// <summary>Whether there are more settings of this kind, with names that begin with this one and a full stop.</summary>
    public bool HasMembers { get; private init; }

    /// <summary>Whether nobody but this node may see the value.</summary>
    public bool IsSecret { get; private init; }

    public abstract string DefaultText { get; }

    /// <exception cref="InvalidSettingException">The value does not have the key's format.</exception>
    internal abstract void Check(string name, string value);

    public static SettingKey<string> Text(string name, string defaultValue) =>
        new(name, defaultValue, "text", emptyIsUnset: false, value => (true, value));

    /// <summary>A text that is empty by default. Nodes show each other their settings, but not this one.</summary>
    public static SettingKey<string> Secret(string name) =>
        new(name, "", "text", emptyIsUnset: false, value => (true, value)) { IsSecret = true };

    public static SettingKey<int> Whole(string name, int defaultValue, bool hasMembers = false) =>
        new(name, defaultValue, "a 32-bit integer", emptyIsUnset: true, value =>
            (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed), parsed)) { HasMembers = hasMembers };

    public static SettingKey<bool> Flag(string name, bool defaultValue) =>
        new(name, defaultValue, "true or false", emptyIsUnset: true, value => (bool.TryParse(value, out var parsed), parsed));
}

/// <inheritdoc/>
public sealed class SettingKey<T> : SettingKey where T : notnull
{
    private readonly string _format;
    private readonly bool _emptyIsUnset;
    private readonly Func<string, (bool Valid, T Value)> _parse;

    internal SettingKey(string name, T defaultValue, string format, bool emptyIsUnset, Func<string, (bool Valid, T Value)> parse)
        : base(name)
    {
        Default = defaultValue;
        _format = format;
        _emptyIsUnset = emptyIsUnset;
        _parse = parse;
    }

    public T Default { get; }

    public override string DefaultText =>
        Default is bool flag ? (flag ? "true" : "false") : string.Create(CultureInfo.InvariantCulture, $"{Default}");

    internal override void Check(string name, string value) => TryRead(new Dictionary<string, string> { [name] = value }, name, out _);

    /// <summary>Reads the value under <paramref name="name"/>, which is this key or this key with a profile.</summary>
    internal bool TryRead(IReadOnlyDictionary<string, string> values, string name, out T value)
    {
        value = Default;
        if (!values.TryGetValue(name, out var text) || (text.Length == 0 && _emptyIsUnset))
        {
            return false;
        }

        (var valid, value) = _parse(text);
        return valid ? true : throw new InvalidSettingException(name, _format);
    }
}
