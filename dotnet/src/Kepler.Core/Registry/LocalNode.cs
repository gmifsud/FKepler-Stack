using Kepler.Configuration;

namespace Kepler.Registry;

/// <summary>What this process says about itself in the registry.</summary>
public sealed class LocalNode
{
    private const string UnknownGroup = "unknow";

    private readonly Settings _settings;
    private readonly string _token;
    private readonly string _group;

    /// <param name="host">The address that other nodes connect to.</param>
    public LocalNode(Settings settings, string host, int port)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);
        _settings = settings;
        _token = settings.Get(KeplerKeys.PublishToken) ? ValueOrRandom(settings.Get(KeplerKeys.HostToken)) : "";
        _group = settings.Get(KeplerKeys.HostGroup) is { Length: > 0 } group ? group : Environment.GetEnvironmentVariable("USER") ?? UnknownGroup;
        // Java clients ignore the sid. If a restart kept the process id, they would drop the new instance when the old one expires
        Id = new InstanceId(host, port, $"{Environment.ProcessId}-{Guid.NewGuid():N}", ValueOrRandom(settings.Get(KeplerKeys.HostSid)));
    }

    public InstanceId Id { get; }

    public Instance Provide(ServiceKey service, string? profile = null)
    {
        var weight = _settings.Get(KeplerKeys.HostPriority, profile);
        return new Instance(service, Id)
        {
            Tag = _settings.Get(KeplerKeys.HostTag, profile),
            Weight = weight >= 0 ? weight : throw new InvalidSettingException(KeplerKeys.HostPriority.Name, "zero or more"),
            Location = _settings.Get(KeplerKeys.HostLocation).ToLowerInvariant(),
            Token = _token,
            Application = _settings.Get(KeplerKeys.HostName),
            Group = _group,
        };
    }

    private static string ValueOrRandom(string configured) => configured.Length > 0 ? configured : Guid.NewGuid().ToString();
}
