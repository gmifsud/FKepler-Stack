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
    public static SettingKey<string> HostToken { get; } = SettingKey.Secret("com.kepler.host.host.token");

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

    /// <summary>What follows <see cref="RegistryRoot"/> in the path of the entries that say what each node is.</summary>
    public static SettingKey<string> StatusPath { get; } = SettingKey.Text("com.kepler.zookeeper.zkcontext.status", "_status");

    /// <summary>The same for the entries that say how each node is configured.</summary>
    public static SettingKey<string> ConfigPath { get; } = SettingKey.Text("com.kepler.zookeeper.zkcontext.config", "_configs");

    /// <summary>For the <c>digest</c> scheme, <c>user:password</c>.</summary>
    public static SettingKey<string> ZooKeeperCredential { get; } = SettingKey.Secret("com.kepler.zookeeper.zkfactory.auth");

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
    /// Java nodes have no credential, so this locks all of them out: providers cannot publish, and a node that only calls others does
    /// not start, because it shows itself, too.
    /// </summary>
    public static SettingKey<bool> ZooKeeperRestrictParents { get; } = SettingKey.Flag("com.kepler.zookeeper.zkfactory.restrict_parents", false);

    /// <summary>Whether a node starts without ZooKeeper and keeps trying, instead of failing after <see cref="ZooKeeperConnectTimeout"/>.</summary>
    public static SettingKey<bool> ZooKeeperStartUnconnected { get; } = SettingKey.Flag("com.kepler.zookeeper.zkfactory.start_unconnected", false);

    /// <summary>Milliseconds for a whole call. Zero or less for no limit.</summary>
    public static SettingKey<int> CallTimeout { get; } = SettingKey.Whole("com.kepler.ack.impl.ackfuture.timeout", 60_000);

    /// <summary>Whether a client tells the provider how much time a call has left, and whether a provider cancels what takes longer.</summary>
    public static SettingKey<bool> Budget { get; } = SettingKey.Flag("com.kepler.ack.impl.ackfuture.budget", true);

    /// <summary>Whether calls carry their deadline by the clock of the caller. A Java provider does not answer a call that it finds too late.</summary>
    public static SettingKey<bool> DeadlineForJava { get; } = SettingKey.Flag("com.kepler.ack.impl.ackfuture.timeout_propagate", false);

    /// <summary><c>default</c> for a random instance, or <c>roundrobin</c>.</summary>
    public static SettingKey<string> Routing { get; } = SettingKey.Text("com.kepler.host.impl.defaulthostcontext.routing", "default");

    /// <summary>Whether <see cref="LocationWeight"/> counts.</summary>
    public static SettingKey<bool> LocationEnabled { get; } = SettingKey.Flag("com.kepler.router.routing.loadbalance.location_enabled", false);

    /// <summary>What a location adds to the weight of its instances, under this name, a full stop, and the location. By itself, the value for all others.</summary>
    public static SettingKey<int> LocationWeight { get; } = SettingKey.Whole("com.kepler.router.routing.loadbalance.location_priority", 0, hasMembers: true);

    /// <summary>Hosts that this node never connects to, each in brackets: <c>[10.0.0.1][10.0.0.2]</c>.</summary>
    public static SettingKey<string> BlockedHosts { get; } = SettingKey.Text("com.kepler.service.blocker.hostblocker.blocked_ip", "");

    /// <summary>Milliseconds between two attempts that are likely to meet the same instance.</summary>
    public static SettingKey<int> RetryInterval { get; } = SettingKey.Whole("com.kepler.invoker.impl.actualinvoker.interval", 500);

    /// <summary>Milliseconds after which a call that has not reached a provider gives up.</summary>
    public static SettingKey<int> RetryTime { get; } = SettingKey.Whole("com.kepler.invoker.impl.actualinvoker.timeout", 3000);

    /// <summary>Milliseconds to wait for a connection.</summary>
    public static SettingKey<int> ConnectTimeout { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultconnect.timeout", 5000);

    /// <summary>Whether an instance that publishes the address of this node is also tried at localhost. Java tries only localhost then.</summary>
    public static SettingKey<bool> TryLocalhost { get; } = SettingKey.Flag("com.kepler.connection.impl.defaultconnect.establish_loop", true);

    /// <summary>The longest pause in milliseconds before another attempt to connect.</summary>
    public static SettingKey<int> ReconnectDelay { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultconnects.delay", 5000);

    /// <summary><c>default</c> for Hessian 1, or <c>hessian2</c>.</summary>
    public static SettingKey<string> Serial { get; } = SettingKey.Text("com.kepler.serial.serialid.serial", "default");

    /// <summary>The largest frame in bytes, in both directions.</summary>
    public static SettingKey<int> MaxFrame { get; } = SettingKey.Whole("com.kepler.connection.codec.codecheader.max_frame", 16 * 1024 * 1024);

    /// <summary>The local address to listen on.</summary>
    public static SettingKey<string> Binding { get; } = SettingKey.Text("com.kepler.connection.impl.defaultserver.binding", "0.0.0.0");

    /// <summary>The first port to try.</summary>
    public static SettingKey<int> Port { get; } = SettingKey.Whole("com.kepler.host.impl.serverhost.port", 9876);

    /// <summary>How many ports to try.</summary>
    public static SettingKey<int> PortRange { get; } = SettingKey.Whole("com.kepler.host.impl.serverhost.range", 1000);

    /// <summary>Whether <see cref="Port"/> is the only port to try.</summary>
    public static SettingKey<bool> PortIsFixed { get; } = SettingKey.Flag("com.kepler.host.impl.serverhost.stable", false);

    /// <summary>The most connections that a node accepts. Java has no limit by default.</summary>
    public static SettingKey<int> MaxConnections { get; } = SettingKey.Whole("com.kepler.connection.impl.resourcehandler.resources", 10_000);

    /// <summary>The most requests that a node works on. It refuses any others.</summary>
    public static SettingKey<int> MaxRequests { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultserver.max_requests", 10_000);

    /// <summary>The most bytes that requests may take up while they arrive, again while they are worked on, and that results may while they wait to be sent.</summary>
    public static SettingKey<int> MaxBuffered { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultserver.max_buffered", 256 * 1024 * 1024);

    /// <summary>Milliseconds that a request may take to arrive, once it has begun.</summary>
    public static SettingKey<int> FrameTimeout { get; } = SettingKey.Whole("com.kepler.connection.impl.defaultserver.frame_timeout", 60_000);

    public static SettingKey<bool> RejectEnabled { get; } = SettingKey.Flag("com.kepler.connection.reject.defaultrejectcontext.enabled", false);

    /// <summary><c>default</c> for none, <c>service</c>, <c>address</c>, or <c>complex</c> for both together.</summary>
    public static SettingKey<string> RejectRule { get; } = SettingKey.Text("com.kepler.connection.reject.defaultrejectcontext.reject", "default");

    /// <summary>For the rule <c>service</c>: whether every caller is refused.</summary>
    public static SettingKey<bool> RejectService { get; } = SettingKey.Flag("com.kepler.connection.reject.servicereject.reject", false);

    /// <summary>For the rule <c>address</c>: IP addresses and ranges. Java expects host names.</summary>
    public static SettingKey<string> RejectAddress { get; } = SettingKey.Text("com.kepler.connection.reject.addressreject.address", "");

    public static SettingKey<bool> AccessTokenEnabled { get; } = SettingKey.Flag("com.kepler.token.impl.accesstokencontext.enabled", false);

    public static SettingKey<string> AccessTokenHeader { get; } = SettingKey.Text("com.kepler.token.impl.accesstokencontext.token_header", "token_header");

    /// <summary>The secret that callers of a service share with it.</summary>
    public static SettingKey<string> AccessToken { get; } = SettingKey.Secret("com.kepler.token.impl.accesstokencontext.token_profile");

    /// <summary>Whether a client sends the token that the provider has published, and a provider with a published token expects it.</summary>
    public static SettingKey<bool> ConnectTokenEnabled { get; } = SettingKey.Flag("com.kepler.token.impl.connecttokencontext.enabled", false);

    /// <summary>Whether calls carry what Java nodes trace them by. The W3C headers do not depend on it.</summary>
    public static SettingKey<bool> Trace { get; } = SettingKey.Flag("com.kepler.trace.trace.enabled", false);

    public static SettingKey<string> AliasVersion { get; } = SettingKey.Text("com.kepler.service.exported.exporteddiscovery.alias_version", "");

    public static SettingKey<string> AliasCatalog { get; } = SettingKey.Text("com.kepler.service.exported.exporteddiscovery.alias_catalog", "");

    /// <summary>Whether a call to a service that this node provides itself stays within the process.</summary>
    public static SettingKey<bool> LocalCalls { get; } = SettingKey.Flag("com.kepler.invoker.impl.actualinvoker.local", true);

    /// <summary>Milliseconds between leaving the registry and refusing requests, for clients to notice.</summary>
    public static SettingKey<int> WithdrawalGrace { get; } = SettingKey.Whole("com.kepler.main.impl.start.demote_waiting", 500);

    /// <summary>Milliseconds that a stopping node gives the calls it works on.</summary>
    public static SettingKey<int> DrainTimeout { get; } = SettingKey.Whole("com.kepler.main.impl.start.drain_timeout", 20_000);

    /// <summary>
    /// How many calls in a row an instance may leave without an answer until it gets no more. In Java, how many calls of one method
    /// may time out within a reporting period.
    /// </summary>
    public static SettingKey<int> FailureLimit { get; } = SettingKey.Whole("com.kepler.ack.impl.acktimeoutimpl.demotion", int.MaxValue);

    public static SettingKey<bool> ClientLimitEnabled { get; } = SettingKey.Flag("com.kepler.invoker.impl.maininvoker.threshold_enabled", false);

    /// <summary>The most calls to one service at once. Java allows one less.</summary>
    public static SettingKey<int> ClientLimit { get; } = SettingKey.Whole("com.kepler.invoker.impl.maininvoker.threshold", int.MaxValue);

    /// <summary>Whether services with a <see cref="KeplerQueueAttribute"/> have a limit of their own. In Java, it turns the queues off.</summary>
    public static SettingKey<bool> QueueEnabled { get; } = SettingKey.Flag("com.kepler.queue.impl.queueexecutorimpl.actived", false);

    /// <summary>The most calls that such a service runs at once.</summary>
    public static SettingKey<int> QueueRunning { get; } = SettingKey.Whole("com.kepler.queue.impl.queueexecutorimpl.max", 2 * Math.Max(2 * Environment.ProcessorCount, 16));

    /// <summary>The most calls that wait for their turn.</summary>
    public static SettingKey<int> QueueWaiting { get; } = SettingKey.Whole("com.kepler.queue.impl.queueexecutorimpl.queue", 50);

    /// <summary>Whether a local implementation answers calls that no instance could take.</summary>
    public static SettingKey<bool> FallbackEnabled { get; } = SettingKey.Flag("com.kepler.mock.impl.defaultmockercontext.mock", false);

    /// <summary>Whether <see cref="Demote"/> counts.</summary>
    public static SettingKey<bool> DemoteEnabled { get; } = SettingKey.Flag("com.kepler.invoker.impl.demoteinvoker.actived", false);

    /// <summary>Whether no call leaves the node, and the local implementation answers all.</summary>
    public static SettingKey<bool> Demote { get; } = SettingKey.Flag("com.kepler.invoker.impl.demoteinvoker.demote", false);

    /// <summary>Whether operations with a <see cref="KeplerForkJoinAttribute"/> can be called. They fail otherwise. Java calls one instance then.</summary>
    public static SettingKey<bool> ForkJoinEnabled { get; } = SettingKey.Flag("com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived", false);

    /// <summary>The tags of each branch, separated by semicolons. Empty for one branch, with the tag of any other call.</summary>
    public static SettingKey<string> ForkTags { get; } = SettingKey.Text("com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags", "");

    /// <summary>The same as <see cref="ForkJoinEnabled"/>, for a <see cref="KeplerBroadcastAttribute"/>.</summary>
    public static SettingKey<bool> BroadcastEnabled { get; } = SettingKey.Flag("com.kepler.invoker.impl.broadcastinvoker.actived", false);

    /// <summary>Whether operations with a <see cref="KeplerCompeteAttribute"/> go to several instances. They are ordinary calls otherwise.</summary>
    public static SettingKey<bool> CompeteEnabled { get; } = SettingKey.Flag("com.kepler.invoker.impl.competeinvoker.actived", false);

    /// <summary>How many instances compete. Zero for what the operation says.</summary>
    public static SettingKey<int> CompeteSpan { get; } = SettingKey.Whole("com.kepler.invoker.impl.competeinvoker.span", 0);

    /// <summary>Whether steps with a compensation can run. They fail otherwise. In Java as well, but there the record stays for ever.</summary>
    public static SettingKey<bool> CompensationEnabled { get; } = SettingKey.Flag("com.kepler.transaction.impl.defaulttransaction.actived", false);

    /// <summary>Milliseconds before a step is undone, at least. Doubles for each further attempt, up to a minute.</summary>
    public static SettingKey<int> CompensationInterval { get; } = SettingKey.Whole("com.kepler.transaction.impl.defaulttransaction.delay_interval", 500);

    /// <summary>The most attempts to undo a step, until the node starts again.</summary>
    public static SettingKey<int> CompensationAttempts { get; } = SettingKey.Whole("com.kepler.transaction.impl.defaulttransaction.delay_times", int.MaxValue);

    /// <summary>The most attempts at once.</summary>
    public static SettingKey<int> CompensationSlots { get; } = SettingKey.Whole("com.kepler.transaction.impl.defaulttransaction.thread", 1);

    /// <summary>The directory of the records. There is no default: Java's is the working directory, which a container loses.</summary>
    public static SettingKey<string> CompensationDirectory { get; } = SettingKey.Text("com.kepler.transaction.impl.filepersistent.dir", "");

    /// <summary>Whether operations accept calls without a contract, if they have a <see cref="KeplerGenericAttribute"/>.</summary>
    public static SettingKey<bool> GenericEnabled { get; } = SettingKey.Flag("com.kepler.generic.reflect.analyse.impl.defaultanalyser.enabled", true);

    /// <summary>Whether the others accept them as well.</summary>
    public static SettingKey<bool> GenericAutomatic { get; } = SettingKey.Flag("com.kepler.generic.reflect.analyse.impl.defaultanalyser.automatic", false);

    /// <summary>The format of a date that such a call sends as text, in Java's notation.</summary>
    public static SettingKey<string> GenericDateFormat { get; } = SettingKey.Text("com.kepler.generic.reflect.convert.impl.dateconvertor.format", "yyyy-MM-dd HH:mm:ss");

    /// <summary>The key that a name without a profile belongs to. Null if the port does not have it.</summary>
    public static SettingKey? Find(string name) => All.FirstOrDefault(key =>
        key.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || (key.HasMembers && name.StartsWith($"{key.Name}.", StringComparison.OrdinalIgnoreCase)));

    public static IReadOnlyList<SettingKey> NotInJava { get; } = [Budget, DrainTimeout, FrameTimeout, MaxBuffered, MaxRequests, MaxFrame, PublishToken, ZooKeeperOpenAcl, ZooKeeperRestrictParents, ZooKeeperStartUnconnected];

    /// <summary>What can change while a node runs, and the switch without which it has no effect. The switch itself is read at the start.</summary>
    public static IReadOnlyDictionary<SettingKey, SettingKey<bool>?> Live { get; } = new Dictionary<SettingKey, SettingKey<bool>?>
    {
        [CallTimeout] = null, [DeadlineForJava] = null, [Budget] = null, [RetryInterval] = null, [RetryTime] = null, [Trace] = null,
        [Routing] = null, [LocationWeight] = LocationEnabled,
        [FailureLimit] = null, [ClientLimitEnabled] = null, [ClientLimit] = null, [FallbackEnabled] = null, [Demote] = DemoteEnabled,
        [RejectRule] = RejectEnabled, [RejectService] = RejectEnabled, [RejectAddress] = RejectEnabled,
        [HostPriority] = null, [HostTag] = null,
    };

    public static IReadOnlyList<SettingKey> All { get; } =
    [
        ProfilesEnabled,
        HostGroup, HostLocation, HostName, HostPriority, HostTag, HostToken, HostSid,
        AddressCheck, AddressPattern, AddressPolicy, UseHostName,
        Export, Import, RegistryRefresh, RegistryRoot, StatusPath, ConfigPath,
        ZooKeeperCredential, ZooKeeperHosts, ZooKeeperScheme, ZooKeeperConnectTimeout, ZooKeeperSessionTimeout,
        CallTimeout, RetryInterval, RetryTime, ConnectTimeout, TryLocalhost, ReconnectDelay, Serial,
        FailureLimit, ClientLimitEnabled, ClientLimit, FallbackEnabled, DemoteEnabled, Demote,
        DeadlineForJava, Routing, LocationEnabled, LocationWeight, BlockedHosts,
        Binding, Port, PortRange, PortIsFixed, MaxConnections,
        RejectEnabled, RejectRule, RejectService, RejectAddress,
        ForkJoinEnabled, ForkTags, BroadcastEnabled, CompeteEnabled, CompeteSpan,
        CompensationEnabled, CompensationInterval, CompensationAttempts, CompensationSlots, CompensationDirectory,
        QueueEnabled, QueueRunning, QueueWaiting,
        GenericEnabled, GenericAutomatic, GenericDateFormat,
        AccessTokenEnabled, AccessTokenHeader, AccessToken, ConnectTokenEnabled, Trace,
        AliasVersion, AliasCatalog, LocalCalls, WithdrawalGrace,
        .. NotInJava,
    ];
}
