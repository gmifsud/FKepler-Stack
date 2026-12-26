using System.Globalization;
using Kepler.Configuration;

namespace Kepler.ZooKeeper;

/// <summary>How to reach ZooKeeper, and who may change what this node writes there.</summary>
public sealed record ZooKeeperOptions
{
    internal const string DigestScheme = "digest";

    private ZooKeeperOptions()
    {
    }

    /// <summary>ZooKeeper's connection string: <c>host:port,host:port</c>.</summary>
    public required string Hosts { get; init; }

    public required string Root { get; init; }

    /// <summary>The parent of the entries that say what each node is.</summary>
    public required string StatusPath { get; init; }

    /// <summary>The parent of the entries that say how each node is configured.</summary>
    public required string ConfigPath { get; init; }

    public required string Scheme { get; init; }

    /// <summary>Null if there is none.</summary>
    internal string? Credential { get; init; }

    public required TimeSpan SessionTimeout { get; init; }

    public required TimeSpan ConnectTimeout { get; init; }

    public required TimeSpan Refresh { get; init; }

    public required bool OpenAcl { get; init; }

    public required bool RestrictParents { get; init; }

    public required bool StartUnconnected { get; init; }

    /// <param name="hosts">Replaces the setting.</param>
    /// <exception cref="InvalidSettingException">A setting is missing or cannot be used.</exception>
    public static ZooKeeperOptions From(Settings settings, string? hosts = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        hosts ??= settings.Get(KeplerKeys.ZooKeeperHosts);
        Require(IsConnectionString(hosts), KeplerKeys.ZooKeeperHosts, "set to ZooKeeper's address, such as host:2181");

        var root = settings.Get(KeplerKeys.RegistryRoot);
        Require(root.Length > 1 && root[0] == '/' && root[^1] != '/', KeplerKeys.RegistryRoot, "a path such as /kepler");

        var (statusPath, configPath) = (root + settings.Get(KeplerKeys.StatusPath), root + settings.Get(KeplerKeys.ConfigPath));
        Require(statusPath[^1] != '/' && statusPath != root, KeplerKeys.StatusPath, "the end of a path, such as _status");
        Require(configPath[^1] != '/' && configPath != root && configPath != statusPath, KeplerKeys.ConfigPath, $"the end of a path, such as _configs, and not the same as '{KeplerKeys.StatusPath.Name}'");

        var (scheme, credential) = (settings.Get(KeplerKeys.ZooKeeperScheme), settings.Get(KeplerKeys.ZooKeeperCredential));
        Require(credential.Length == 0 || scheme != DigestScheme || credential.IndexOf(':', StringComparison.Ordinal) > 0, KeplerKeys.ZooKeeperCredential, "user:password");

        var restrictParents = settings.Get(KeplerKeys.ZooKeeperRestrictParents);
        Require(!restrictParents || credential.Length > 0, KeplerKeys.ZooKeeperCredential, $"set if {KeplerKeys.ZooKeeperRestrictParents.Name} is");

        return new ZooKeeperOptions
        {
            Hosts = hosts,
            Root = root,
            StatusPath = statusPath,
            ConfigPath = configPath,
            Scheme = scheme,
            Credential = credential.Length > 0 ? credential : null,
            SessionTimeout = Duration(settings, KeplerKeys.ZooKeeperSessionTimeout),
            ConnectTimeout = Duration(settings, KeplerKeys.ZooKeeperConnectTimeout),
            Refresh = Duration(settings, KeplerKeys.RegistryRefresh),
            OpenAcl = settings.Get(KeplerKeys.ZooKeeperOpenAcl),
            RestrictParents = restrictParents,
            StartUnconnected = settings.Get(KeplerKeys.ZooKeeperStartUnconnected),
        };
    }

    /// <summary>Addresses separated by commas, then a path if everything is to be below it. ZooKeeper's client finds mistakes only when it connects.</summary>
    private static bool IsConnectionString(string hosts)
    {
        var parts = hosts.Split('/');
        return parts.Skip(1).All(name => name.Length > 0) && parts[0].Split(',').All(IsAddress);
    }

    private static bool IsAddress(string address)
    {
        var colon = address.LastIndexOf(':');
        return !string.IsNullOrWhiteSpace(colon < 0 ? address : address[..colon])
            && (colon < 0 || (ushort.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port > 0));
    }

    private static TimeSpan Duration(Settings settings, SettingKey<int> key)
    {
        var milliseconds = settings.Get(key);
        Require(milliseconds > 0, key, "more than zero");
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private static void Require(bool valid, SettingKey key, string format)
    {
        if (!valid)
        {
            throw new InvalidSettingException(key.Name, format);
        }
    }
}
