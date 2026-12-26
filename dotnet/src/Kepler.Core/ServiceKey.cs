namespace Kepler;

/// <summary>Identifies a service. Two keys are equal only if all three parts are.</summary>
public sealed record ServiceKey
{
    public ServiceKey(string name, string version, string catalog = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(catalog);
        Name = name.Trim();
        Version = version.Trim();
        Catalog = catalog.Trim();
    }

    /// <summary>The Java interface's binary name.</summary>
    public string Name { get; }

    public string Version { get; }

    public string Catalog { get; }

    public override string ToString() => Catalog.Length == 0 ? $"{Name}/{Version}" : $"{Name}/{Version}({Catalog})";
}
