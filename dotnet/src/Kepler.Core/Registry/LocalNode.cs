using System.Diagnostics;
using System.Runtime.InteropServices;
using Kepler.Configuration;

namespace Kepler.Registry;

/// <summary>What this process says about itself in the registry.</summary>
public sealed class LocalNode
{
    private const string UnknownGroup = "unknow";

    private readonly CurrentSettings _settings;
    private readonly string _token;
    private readonly string _group;

    /// <param name="host">The address that other nodes connect to.</param>
    /// <param name="port">Zero for a node that provides nothing.</param>
    /// <param name="token">What to publish as the connect token. Null for what the settings say.</param>
    /// <param name="sid">Null for what the settings say.</param>
    public LocalNode(CurrentSettings settings, string host, int port, string? token = null, string? sid = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        _settings = settings;
        var start = settings.Now;
        _token = token ?? TokenFrom(start);
        _group = start.Get(KeplerKeys.HostGroup) is { Length: > 0 } group ? group : Environment.GetEnvironmentVariable("USER") ?? UnknownGroup;
        // Java clients ignore the sid. If a restart kept the process id, they would drop the new instance when the old one expires
        Id = new InstanceId(host, port, $"{Environment.ProcessId}-{Guid.NewGuid():N}", sid ?? SidFrom(start));
    }

    public InstanceId Id { get; }

    /// <summary>New each time unless it is configured.</summary>
    public static string SidFrom(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ValueOrRandom(settings.Get(KeplerKeys.HostSid));
    }

    /// <summary>The connect token to publish: empty unless publishing it is on, and new each time unless it is configured.</summary>
    public static string TokenFrom(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(KeplerKeys.PublishToken) ? ValueOrRandom(settings.Get(KeplerKeys.HostToken)) : "";
    }

    /// <summary>
    /// What everyone may know about this node. The names are Java's. Java also has the command line, which can contain secrets,
    /// paths, and memory at the start, for which there are meters.
    /// </summary>
    public NodeStatus Describe() => new(Id.Sid, Id.ProcessId, Id.Host, Id.Port, _group, _settings.Now.Get(KeplerKeys.HostName), new Dictionary<string, object>
    {
        ["app_uptime"] = (long)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds,
        ["env_name"] = $"{Environment.ProcessId}@{Environment.MachineName}",
        ["env_vm_name"] = ".NET",
        ["env_vm_version"] = Environment.Version.ToString(),
        ["system_arch"] = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
        ["system_name"] = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : RuntimeInformation.OSDescription,
        ["system_processors"] = Environment.ProcessorCount,
        ["system_version"] = Environment.OSVersion.VersionString,
    });

    /// <summary>The instance as the settings describe it now.</summary>
    public Instance Provide(ServiceKey service, string? profile = null)
    {
        if (Id.Port == 0)
        {
            throw new InvalidOperationException("This node has no port, so it cannot provide anything");
        }

        var settings = _settings.Now;
        return new Instance(service, Id)
        {
            Tag = settings.Get(KeplerKeys.HostTag, profile),
            Weight = WeightFrom(settings, profile),
            Location = settings.Get(KeplerKeys.HostLocation).ToLowerInvariant(),
            Token = _token,
            Application = settings.Get(KeplerKeys.HostName),
            Group = _group,
        };
    }

    /// <exception cref="InvalidSettingException">It is negative.</exception>
    public static int WeightFrom(Settings settings, string? profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(KeplerKeys.HostPriority, profile) is >= 0 and var weight ? weight : throw new InvalidSettingException(KeplerKeys.HostPriority.Name, "zero or more");
    }

    private static string ValueOrRandom(string configured) => configured.Length > 0 ? configured : Guid.NewGuid().ToString();
}
