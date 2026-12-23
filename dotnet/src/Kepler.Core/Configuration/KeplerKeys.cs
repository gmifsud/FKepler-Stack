namespace Kepler.Configuration;

/// <summary>Every setting the port uses. The reference is docs/configuration-keys.md, and dotnet/README.md for <see cref="NotInJava"/>.</summary>
public static class KeplerKeys
{
    /// <summary>Whether <c>&lt;profile&gt;.&lt;key&gt;</c> overrides <c>&lt;key&gt;</c>.</summary>
    public static SettingKey<bool> ProfilesEnabled { get; } = SettingKey.Flag("com.kepler.config.profile.enabled", false);

    /// <summary>Empty means the user who runs the process.</summary>
    public static SettingKey<string> HostGroup { get; } = SettingKey.Text("com.kepler.host.host.group", "");

    public static SettingKey<string> HostLocation { get; } = SettingKey.Text("com.kepler.host.host.location", "");

    public static SettingKey<string> HostName { get; } = SettingKey.Text("com.kepler.host.host.name", "unknow");

    public static SettingKey<int> HostPriority { get; } = SettingKey.Whole("com.kepler.host.host.priority", 5);

    public static SettingKey<string> HostTag { get; } = SettingKey.Text("com.kepler.host.host.tag", "");

    /// <summary>Empty means a new random token for each process.</summary>
    public static SettingKey<string> HostToken { get; } = SettingKey.Text("com.kepler.host.host.token", "");

    /// <summary>Whether everyone who reaches the registry may read this node's connect token there. Java clients take it from there.</summary>
    public static SettingKey<bool> PublishToken { get; } = SettingKey.Flag("com.kepler.host.host.token_publish", false);

    /// <summary>Empty means a new random identifier for each process.</summary>
    public static SettingKey<string> HostSid { get; } = SettingKey.Text("com.kepler.host.impl.serverhost.sid", "");

    /// <summary>Whether to publish only private addresses that are not loopback.</summary>
    public static SettingKey<bool> AddressCheck { get; } = SettingKey.Flag("com.kepler.host.impl.serverhost.check", true);

    /// <summary>A regular expression for the names of the network interfaces whose address may be published.</summary>
    public static SettingKey<string> AddressPattern { get; } = SettingKey.Text("com.kepler.host.impl.serverhost.pattern", ".*");

    /// <summary><c>V4</c>, <c>V6</c> or <c>ALL</c>.</summary>
    public static SettingKey<string> AddressPolicy { get; } = SettingKey.Text("com.kepler.host.impl.serverhost.policy", "V4");

    /// <summary>Whether to publish the machine's name instead of an address.</summary>
    public static SettingKey<bool> UseHostName { get; } = SettingKey.Flag("com.kepler.host.impl.serverhost.use_hostname", false);

    public static SettingKey<bool> Export { get; } = SettingKey.Flag("com.kepler.zookeeper.zkcontext.export", true);

    public static SettingKey<bool> Import { get; } = SettingKey.Flag("com.kepler.zookeeper.zkcontext.import", true);

    /// <summary>Milliseconds between two complete readings of the registry.</summary>
    public static SettingKey<int> RegistryRefresh { get; } = SettingKey.Whole("com.kepler.zookeeper.zkcontext.refresh", 10_000);

    public static SettingKey<string> RegistryRoot { get; } = SettingKey.Text("com.kepler.zookeeper.zkcontext.root", "/kepler");

    /// <summary>For the <c>digest</c> scheme, <c>user:password</c>.</summary>
    public static SettingKey<string> ZooKeeperCredential { get; } = SettingKey.Text("com.kepler.zookeeper.zkfactory.auth", "");

    public static SettingKey<string> ZooKeeperHosts { get; } = SettingKey.Text("com.kepler.zookeeper.zkfactory.host", "");

    public static SettingKey<string> ZooKeeperScheme { get; } = SettingKey.Text("com.kepler.zookeeper.zkfactory.scheme", "digest");

    /// <summary>Milliseconds that a node waits for ZooKeeper before it gives up.</summary>
    public static SettingKey<int> ZooKeeperConnectTimeout { get; } = SettingKey.Whole("com.kepler.zookeeper.zkfactory.timeout_connect", 120_000);

    /// <summary>Milliseconds after which ZooKeeper removes the nodes of a process that it no longer hears from.</summary>
    public static SettingKey<int> ZooKeeperSessionTimeout { get; } = SettingKey.Whole("com.kepler.zookeeper.zkfactory.timeout_session", 120_000);

    /// <summary>Whether a node without a credential may publish. Anyone who reaches ZooKeeper can then change what it published.</summary>
    public static SettingKey<bool> ZooKeeperOpenAcl { get; } = SettingKey.Flag("com.kepler.zookeeper.zkfactory.open_acl", false);

    /// <summary>
    /// Whether the parent nodes that this process creates accept children only from its credential.
    /// Java nodes have no credential, so this locks Java providers out.
    /// </summary>
    public static SettingKey<bool> ZooKeeperRestrictParents { get; } = SettingKey.Flag("com.kepler.zookeeper.zkfactory.restrict_parents", false);

    /// <summary>Whether a node starts without ZooKeeper and keeps trying, instead of failing after <see cref="ZooKeeperConnectTimeout"/>.</summary>
    public static SettingKey<bool> ZooKeeperStartUnconnected { get; } = SettingKey.Flag("com.kepler.zookeeper.zkfactory.start_unconnected", false);

    /// <summary>Milliseconds for a whole call. Zero or less for no limit.</summary>
    public static SettingKey<int> CallTimeout { get; } = SettingKey.Whole("com.kepler.ack.impl.ackfuture.timeout", 60_000);

    /// <summary>Milliseconds between two attempts that are likely to meet the same instance.</summary>
    public static SettingKey<int> RetryInterval { get; } = SettingKey.Whole("com.kepler.invoker.impl.actualinvoker.interval", 500);

    /// <summary>Milliseconds after which a call that has not reached a provider gives up.</summary>
    public static SettingKey<int> RetryTime { get; } = SettingKey.Whole("com.kepler.invoker.impl.actualinvoker.timeout", 3000);

    /// <summary>Milliseconds to wait for a connection.</summary>
    public static SettingKey<int> ConnectTimeout { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultconnect.timeout", 5000);

    /// <summary>The longest pause in milliseconds before another attempt to connect.</summary>
    public static SettingKey<int> ReconnectDelay { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultconnects.delay", 5000);

    /// <summary><c>default</c> for Hessian 1, or <c>hessian2</c>.</summary>
    public static SettingKey<string> Serial { get; } = SettingKey.Text("com.kepler.serial.serialid.serial", "default");

    /// <summary>The largest frame in bytes, in both directions.</summary>
    public static SettingKey<int> MaxFrame { get; } = SettingKey.Whole("com.kepler.connection.codec.codecheader.max_frame", 16 * 1024 * 1024);

    public static IReadOnlyList<SettingKey> NotInJava { get; } = [MaxFrame, PublishToken, ZooKeeperOpenAcl, ZooKeeperRestrictParents, ZooKeeperStartUnconnected];

    public static IReadOnlyList<SettingKey> All { get; } =
    [
        ProfilesEnabled,
        HostGroup, HostLocation, HostName, HostPriority, HostTag, HostToken, HostSid,
        AddressCheck, AddressPattern, AddressPolicy, UseHostName,
        Export, Import, RegistryRefresh, RegistryRoot,
        ZooKeeperCredential, ZooKeeperHosts, ZooKeeperScheme, ZooKeeperConnectTimeout, ZooKeeperSessionTimeout,
        CallTimeout, RetryInterval, RetryTime, ConnectTimeout, ReconnectDelay, Serial,
        .. NotInJava,
    ];
}
