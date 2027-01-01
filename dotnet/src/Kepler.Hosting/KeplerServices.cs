using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics.Metrics;
using System.Net;
using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Hosting.Configuration;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Serving;
using Kepler.Sockets;
using Kepler.Telemetry;
using Kepler.Transport;
using Kepler.Validation;
using Kepler.ZooKeeper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>Adds Kepler to a service collection.</summary>
public static class KeplerServices
{
    /// <summary>
    /// Adds a Kepler node, configured by the application's <see cref="IConfiguration"/>. Every port is an ordinary service:
    /// to replace an adapter, register another implementation of its interface.
    /// </summary>
    public static IServiceCollection AddKepler(this IServiceCollection services, Action<KeplerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.TryAddSingleton(provider =>
            provider.GetRequiredService<IConfiguration>().ToKeplerSettings(provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Settings).FullName!)));
        services.TryAddSingleton<CurrentSettings>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Membership>();
        services.TryAddSingleton<INodeBoard, RegistryBoard>();
        // The .NET host has a factory, and ends its meters
        services.TryAddSingleton(provider => new NodeTelemetry(provider.GetService<IMeterFactory>()?.Create(NodeTelemetry.Name) ?? new Meter(NodeTelemetry.Name)));
        services.TryAddSingleton<References>();
        services.TryAddSingleton(provider => new ServiceCatalogue(
            provider.GetRequiredService<References>().Interfaces.Concat(provider.GetServices<Export>().Select(export => export.Interface)),
            GenericClient.WireTypes.Concat(provider.GetServices<KnownType>().Select(known => known.Type))));
        services.TryAddSingleton<PayloadFormats>();
        services.TryAddSingleton<IContractObserver, ContractLog>();
        services.TryAddSingleton<IChannelFactory>(provider => new SocketChannelFactory(SocketOptionsFrom(provider.GetRequiredService<Settings>())));
        services.TryAddSingleton(provider => new ConnectionSettings(
            provider.GetRequiredService<IChannelFactory>(),
            provider.GetRequiredService<PayloadFormats>().Find,
            new Backoff(FirstReconnect, Milliseconds(provider.GetRequiredService<Settings>(), KeplerKeys.ReconnectDelay)),
            provider.GetRequiredService<TimeProvider>(),
            Random.Shared,
            provider.GetRequiredService<IConnectionObserver>())
        {
            Blocked = BlockedFrom(provider.GetRequiredService<Settings>()),
            OwnHost = OwnHostFrom(provider.GetRequiredService<Settings>()),
        });
        services.TryAddSingleton<IConnectionObserver, ConnectionLog>();
        services.TryAddSingleton<InstanceTable>();
        services.TryAddSingleton<Fallbacks>();
        services.TryAddSingleton<ForkJoinStrategies>();
        services.TryAddSingleton<ICallInvoker>(CreateInvoker);
        services.TryAddSingleton<Validations>();
        services.TryAddSingleton<Exports>();
        services.TryAddSingleton(provider => provider.GetRequiredService<Exports>().Create());
        services.TryAddSingleton<IServerObserver, ServerLog>();
        services.TryAddSingleton<IChannelListenerFactory>(provider => new SocketListenerFactory(ListenerOptionsFrom(provider.GetRequiredService<Settings>())));
        services.TryAddSingleton(provider => GenericCalls.From(provider.GetRequiredService<Settings>(), provider.GetRequiredService<ServiceCatalogue>().Types, provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(provider => new RequestDispatcher(
            provider.GetRequiredService<ServiceExports>(),
            provider.GetRequiredService<ServiceCatalogue>().Types,
            provider.GetRequiredService<PayloadFormats>().Find,
            provider.GetRequiredService<GenericCalls>(),
            provider.GetRequiredService<IServerObserver>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<NodeTelemetry>(),
            provider.GetRequiredService<Exports>().Sid));
        services.TryAddSingleton(provider => new Admission(LimitsFrom(provider.GetRequiredService<Settings>()), provider.GetRequiredService<IServerObserver>(), provider.GetRequiredService<NodeTelemetry>()));
        services.TryAddSingleton(provider => new GenericClient(provider.GetRequiredService<ICallInvoker>(), provider.GetRequiredService<ServiceCatalogue>().Types));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KeplerNode>());
        configure(new KeplerBuilder(services));
        return services;
    }

    private static ICallInvoker CreateInvoker(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<Settings>();
        var telemetry = provider.GetRequiredService<NodeTelemetry>();
        var rules = new CallRulesOfServices(provider.GetRequiredService<CurrentSettings>(), provider.GetRequiredService<References>().ProfileOf, provider.GetRequiredService<ConnectionSettings>().Random);
        var remote = new CallInvoker(
            provider.GetRequiredService<InstanceTable>(),
            provider.GetRequiredService<PayloadFormats>().ForRequests,
            provider.GetRequiredService<ConnectionSettings>(),
            rules,
            telemetry);
        var time = provider.GetRequiredService<TimeProvider>();
        // Below the local short cut: a node that has the service itself answers alone
        var competing = new CompetingInvoker(remote, rules, time);
        RuledInvoker nearest = settings.Get(KeplerKeys.LocalCalls)
            ? new LocalInvoker(competing, provider.GetRequiredService<ServiceExports>(), rules, provider.GetRequiredService<Admission>(), provider.GetRequiredService<IServerObserver>(), time, telemetry)
            : competing;
        var branching = new BranchingInvoker(nearest, provider.GetRequiredService<InstanceTable>(), provider.GetRequiredService<ForkJoinStrategies>(), rules, time, telemetry);
        var guarded = new GuardedInvoker(branching, provider.GetRequiredService<Fallbacks>().Services, rules, time, telemetry);
        return provider.GetRequiredService<Validations>().For(ValidatedCalls.Made) is { } validation ? new ValidatingInvoker(guarded, validation, time, telemetry) : guarded;
    }

    private static readonly TimeSpan FirstReconnect = TimeSpan.FromMilliseconds(100);

    private static SocketOptions SocketOptionsFrom(Settings settings) => new()
    {
        MaxFrame = Positive(settings, KeplerKeys.MaxFrame),
        ConnectTimeout = Milliseconds(settings, KeplerKeys.ConnectTimeout),
    };

    /// <summary>Java never says so if the format is wrong, and connects.</summary>
    private static FrozenSet<string> BlockedFrom(Settings settings)
    {
        var hosts = settings.Get(KeplerKeys.BlockedHosts);
        return hosts.Length == 0 ? []
            : hosts is ['[', .. var inner, ']'] && inner.Split("][") is var each && each.All(host => host.Length > 0 && !host.AsSpan().ContainsAny("[] ,"))
                ? each.ToFrozenSet(StringComparer.OrdinalIgnoreCase)
                : throw new InvalidSettingException(KeplerKeys.BlockedHosts.Name, "hosts in brackets, such as [10.0.0.1][10.0.0.2]");
    }

    /// <summary>Null if there is none. A provider does not start then, but a node that only calls others does not need one.</summary>
    private static string? OwnHostFrom(Settings settings)
    {
        try
        {
            return settings.Get(KeplerKeys.TryLocalhost) ? AdvertisedAddress.Find(settings) : null;
        }
        catch (Exception failure) when (failure is InvalidOperationException or Win32Exception || (failure is InvalidSettingException { Key: var key } && key != KeplerKeys.TryLocalhost.Name))
        {
            return null;
        }
    }

    private static ServerLimits LimitsFrom(Settings settings) => new()
    {
        Connections = Positive(settings, KeplerKeys.MaxConnections),
        Requests = Positive(settings, KeplerKeys.MaxRequests),
        RequestBytes = Positive(settings, KeplerKeys.MaxBuffered),
        ReplyBytes = Positive(settings, KeplerKeys.MaxBuffered),
    };

    internal static SocketListenerOptions ListenerOptionsFrom(Settings settings) => new()
    {
        Address = Exports.Binding(settings),
        Port = settings.Get(KeplerKeys.Port) is >= 0 and <= IPEndPoint.MaxPort and var port ? port : throw new InvalidSettingException(KeplerKeys.Port.Name, "a port"),
        Attempts = settings.Get(KeplerKeys.PortIsFixed) ? 1 : Positive(settings, KeplerKeys.PortRange),
        MaxBuffered = settings.Get(KeplerKeys.MaxBuffered) is var buffered && buffered >= settings.Get(KeplerKeys.MaxFrame)
            ? buffered
            : throw new InvalidSettingException(KeplerKeys.MaxBuffered.Name, $"at least '{KeplerKeys.MaxFrame.Name}'"),
        FrameTimeout = Milliseconds(settings, KeplerKeys.FrameTimeout),
        // A node can have many more callers than providers, and none of the limits above counts these bytes
        Connections = SocketOptionsFrom(settings) with { MaxUnsent = MaxUnsentToCaller },
    };

    private const int MaxUnsentToCaller = 64 * 1024;

    private static TimeSpan Milliseconds(Settings settings, SettingKey<int> key) => TimeSpan.FromMilliseconds(Positive(settings, key));

    private static int Positive(Settings settings, SettingKey<int> key) =>
        settings.Get(key) is > 0 and var value ? value : throw new InvalidSettingException(key.Name, "more than zero");
}

/// <summary>Chooses what a Kepler node consists of.</summary>
public sealed class KeplerBuilder
{
    internal KeplerBuilder(IServiceCollection services) => Services = services;

    public IServiceCollection Services { get; }

    /// <summary>Finds and announces services in ZooKeeper, unless another registry is registered.</summary>
    /// <param name="hosts">ZooKeeper's address, such as <c>host:2181</c>. Replaces the setting.</param>
    public KeplerBuilder UseZooKeeper(string? hosts = null)
    {
        Services.TryAddSingleton<IServiceRegistry>(provider => new ZooKeeperRegistry(
            ZooKeeperOptions.From(provider.GetRequiredService<Settings>(), hosts), provider.GetRequiredService<ILogger<ZooKeeperRegistry>>()));
        return this;
    }

    /// <summary>Makes a service that other nodes provide available as <typeparamref name="TService"/>.</summary>
    /// <param name="profile">The configuration profile for its calls.</param>
    public KeplerBuilder AddClient<TService>(string? profile = null) where TService : class
    {
        var key = KeyOf<TService>();
        Services.AddSingleton(new Reference(key, typeof(TService), profile));
        Services.AddSingleton(provider =>
        {
            return (TService)ServiceProxy.Create(provider.GetRequiredService<ServiceCatalogue>().Find(key)!, provider.GetRequiredService<ICallInvoker>());
        });
        return this;
    }

    /// <summary>
    /// Lets a local implementation answer the calls that no instance could take. Only if
    /// <c>com.kepler.mock.impl.defaultmockercontext.mock</c> is on, or the calls are switched off. Needs a client for the service.
    /// </summary>
    /// <typeparam name="TImplementation">Registered as a scoped service, unless the application has registered it.</typeparam>
    public KeplerBuilder AddFallback<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
    {
        _ = KeyOf<TService>();
        Services.TryAddScoped<TImplementation>();
        Services.AddSingleton(new Fallback(typeof(TService), typeof(TImplementation)));
        return this;
    }

    /// <summary>Registers a way to make the arguments for each branch of a call, for <see cref="KeplerForkJoinAttribute.Fork"/>.</summary>
    /// <param name="split">Gets the arguments of the call, the tags of the branch, and its number from zero. Must return as many arguments.</param>
    public KeplerBuilder AddFork(string name, Func<IReadOnlyList<object?>, string, int, IReadOnlyList<object?>> split)
    {
        Services.AddSingleton(new ForkStrategy(name, split));
        return this;
    }

    /// <summary>Registers a way to make one result out of two, for <see cref="KeplerForkJoinAttribute.Join"/>.</summary>
    /// <param name="combine">Gets what the tags so far have given, and the result for the next one. Never null: a branch without a result is left out.</param>
    public KeplerBuilder AddJoin(string name, Func<object, object, object?> combine)
    {
        Services.AddSingleton(new JoinStrategy(name, combine));
        return this;
    }

    /// <summary>
    /// Registers what undoes a step that did not succeed. The application runs such steps with <see cref="Undoable{TArguments, TCompensation}"/>.
    /// Needs <c>com.kepler.transaction.impl.defaulttransaction.actived</c>, and a directory in <c>com.kepler.transaction.impl.filepersistent.dir</c>.
    /// </summary>
    /// <typeparam name="TArguments">What the step works on. System.Text.Json must be able to write it and to read it again.</typeparam>
    /// <typeparam name="TCompensation">Registered as a scoped service, unless the application has registered it.</typeparam>
    /// <param name="name">Stands in the files, so it must stay the same as long as there are any.</param>
    public KeplerBuilder AddCompensation<TArguments, TCompensation>(string name)
        where TArguments : notnull
        where TCompensation : class, ICompensation<TArguments>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Services.Any(service => service.ServiceType == typeof(Undoable<TArguments, TCompensation>)))
        {
            throw new InvalidOperationException($"{typeof(TCompensation).Name} has a name already, so a step could not tell which one it means");
        }

        Services.TryAddScoped<TCompensation>();
        Services.AddSingleton(provider => CompensationNode.HandlerOf<TArguments, TCompensation>(name, provider.GetRequiredService<IServiceScopeFactory>()));
        Services.AddSingleton(provider => new Undoable<TArguments, TCompensation>(provider.GetRequiredService<Compensator>(), name));
        Services.TryAddSingleton<ICompensationObserver, CompensationLog>();
        Services.TryAddSingleton<ICompensationStore, FileCompensationStore>();
        Services.TryAddSingleton(CompensationNode.CreateCompensator);
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CompensationNode>());
        return this;
    }

    /// <summary>Provides a service. Each call gets its own dependency injection scope.</summary>
    /// <typeparam name="TImplementation">Registered as a scoped service, unless the application has registered it.</typeparam>
    /// <param name="profile">The configuration profile of the service.</param>
    /// <param name="versions">The versions that callers may ask for. Null for the contract's own.</param>
    /// <param name="aliases">Other Java names that callers may use. Their version and catalogue come from the settings.</param>
    public KeplerBuilder Serve<TService, TImplementation>(string? profile = null, IReadOnlyList<string>? versions = null, IReadOnlyList<string>? aliases = null)
        where TService : class
        where TImplementation : class, TService
    {
        _ = KeyOf<TService>();
        Services.TryAddScoped<TImplementation>();
        Services.AddSingleton(new Export(typeof(TService), typeof(TImplementation), profile, versions, aliases ?? []));
        return this;
    }

    /// <summary>
    /// Checks arguments against the attributes of <see cref="System.ComponentModel.DataAnnotations"/>, on parameters and on
    /// everything that an argument contains. Further implementations of <see cref="IRequestValidator"/> in the container run as well.
    /// </summary>
    public KeplerBuilder AddValidation(ValidatedCalls calls = ValidatedCalls.All)
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRequestValidator, DataAnnotationsValidator>());
        Services.AddSingleton(new ValidationScope(calls));
        return this;
    }

    /// <summary>Follows a service whose contract this node does not have, for calls through <see cref="GenericClient"/>.</summary>
    public KeplerBuilder AddGenericClient(ServiceKey service, string? profile = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        Services.AddSingleton(new Reference(service, null, profile));
        return this;
    }

    private static ServiceKey KeyOf<TService>() =>
        ServiceCatalogue.KeyOf(typeof(TService)) ?? throw new ContractException([$"{typeof(TService)} has no [KeplerService(\"its Java name\")]"]);

    /// <summary>Registers a type that contracts use only through <see cref="object"/> or a base class.</summary>
    public KeplerBuilder AddType<T>()
    {
        Services.AddSingleton(new KnownType(typeof(T)));
        return this;
    }
}

internal sealed record KnownType(Type Type);

/// <summary>
/// The registry, if it is a board as well. One session is enough. An object of its own, because the container would otherwise dispose
/// the registry even if the application has only lent it.
/// </summary>
internal sealed class RegistryBoard(IServiceRegistry registry) : INodeBoard
{
    public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush) =>
        (registry as INodeBoard)?.Show(status, settings, onPush);
}

/// <summary>A service that this node calls: an interface, or only a key.</summary>
internal sealed record Reference(ServiceKey Key, Type? Interface, string? Profile);

/// <summary>The payload formats of this node.</summary>
/// <param name="own">What the application has registered. It replaces the built-in format with the same serial.</param>
internal sealed class PayloadFormats(IEnumerable<IPayloadCodec> own, ServiceCatalogue catalogue, Settings settings, IContractObserver observer)
{
    // Java's names for them
    private static readonly Dictionary<string, HessianVersion> Names = new(StringComparer.Ordinal) { ["default"] = HessianVersion.Hessian1, ["hessian2"] = HessianVersion.Hessian2 };

    private readonly Dictionary<byte, IPayloadCodec> _codecs = Codecs(catalogue.Types, new ContractDrift(observer)).Concat(own)
        .GroupBy(codec => codec.SerialId).ToDictionary(same => same.Key, same => same.Last());

    private readonly byte _requests = Names.TryGetValue(settings.Get(KeplerKeys.Serial), out var version)
        ? (byte)version
        : throw new InvalidSettingException(KeplerKeys.Serial.Name, string.Join(" or ", Names.Keys));

    // What one format has reported, the other need not
    private static IEnumerable<IPayloadCodec> Codecs(TypeCatalogue types, ContractDrift drift) => Names.Values.Select(version => new HessianCodec(version, types, drift));

    public IPayloadCodec ForRequests => _codecs[_requests];

    public IPayloadCodec Find(byte serial) => _codecs.GetValueOrDefault(serial) ?? throw new PayloadException($"There is no payload format {serial}");
}
