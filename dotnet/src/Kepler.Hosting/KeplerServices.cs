using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Hosting.Configuration;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Sockets;
using Kepler.Transport;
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
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Membership>();
        services.TryAddSingleton<References>();
        services.TryAddSingleton(provider => new ServiceCatalogue(
            provider.GetRequiredService<References>().Interfaces, GenericClient.WireTypes.Concat(provider.GetServices<KnownType>().Select(known => known.Type))));
        services.TryAddSingleton<PayloadFormats>();
        services.TryAddSingleton<IChannelFactory>(provider => new SocketChannelFactory(SocketOptionsFrom(provider.GetRequiredService<Settings>())));
        services.TryAddSingleton(provider => new ConnectionSettings(
            provider.GetRequiredService<IChannelFactory>(),
            provider.GetRequiredService<PayloadFormats>().Find,
            new Backoff(FirstReconnect, Milliseconds(provider.GetRequiredService<Settings>(), KeplerKeys.ReconnectDelay)),
            provider.GetRequiredService<TimeProvider>(),
            Random.Shared,
            provider.GetRequiredService<IConnectionObserver>()));
        services.TryAddSingleton<IConnectionObserver, ConnectionLog>();
        services.TryAddSingleton<InstanceTable>();
        services.TryAddSingleton<ICallInvoker>(provider => new CallInvoker(
            provider.GetRequiredService<InstanceTable>(),
            provider.GetRequiredService<PayloadFormats>().ForRequests,
            provider.GetRequiredService<ConnectionSettings>(),
            provider.GetRequiredService<Settings>(),
            provider.GetRequiredService<References>().ProfileOf));
        services.TryAddSingleton(provider => new GenericClient(provider.GetRequiredService<ICallInvoker>(), provider.GetRequiredService<ServiceCatalogue>().Types));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KeplerNode>());
        configure(new KeplerBuilder(services));
        return services;
    }

    private static readonly TimeSpan FirstReconnect = TimeSpan.FromMilliseconds(100);

    private static SocketOptions SocketOptionsFrom(Settings settings) => new()
    {
        MaxFrame = Positive(settings, KeplerKeys.MaxFrame),
        ConnectTimeout = Milliseconds(settings, KeplerKeys.ConnectTimeout),
    };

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
        var key = ServiceCatalogue.KeyOf(typeof(TService)) ?? throw new ContractException([$"{typeof(TService)} has no [KeplerService(\"its Java name\")]"]);
        Services.AddSingleton(new Reference(key, typeof(TService), profile));
        Services.AddSingleton(provider =>
        {
            return (TService)ServiceProxy.Create(provider.GetRequiredService<ServiceCatalogue>().Find(key)!, provider.GetRequiredService<ICallInvoker>());
        });
        return this;
    }

    /// <summary>Follows a service whose contract this node does not have, for calls through <see cref="GenericClient"/>.</summary>
    public KeplerBuilder AddGenericClient(ServiceKey service, string? profile = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        Services.AddSingleton(new Reference(service, null, profile));
        return this;
    }

    /// <summary>Registers a type that contracts use only through <see cref="object"/> or a base class.</summary>
    public KeplerBuilder AddType<T>()
    {
        Services.AddSingleton(new KnownType(typeof(T)));
        return this;
    }
}

internal sealed record KnownType(Type Type);

/// <summary>A service that this node calls: an interface, or only a key.</summary>
internal sealed record Reference(ServiceKey Key, Type? Interface, string? Profile);

/// <summary>The payload formats of this node.</summary>
/// <param name="own">What the application has registered. It replaces the built-in format with the same serial.</param>
internal sealed class PayloadFormats(IEnumerable<IPayloadCodec> own, ServiceCatalogue catalogue, Settings settings)
{
    // Java's names for them
    private static readonly Dictionary<string, HessianVersion> Names = new(StringComparer.Ordinal) { ["default"] = HessianVersion.Hessian1, ["hessian2"] = HessianVersion.Hessian2 };

    private readonly Dictionary<byte, IPayloadCodec> _codecs = Names.Values.Select(version => new HessianCodec(version, catalogue.Types)).Concat(own)
        .GroupBy(codec => codec.SerialId).ToDictionary(same => same.Key, same => same.Last());

    private readonly byte _requests = Names.TryGetValue(settings.Get(KeplerKeys.Serial), out var version)
        ? (byte)version
        : throw new InvalidSettingException(KeplerKeys.Serial.Name, string.Join(" or ", Names.Keys));

    public IPayloadCodec ForRequests => _codecs[_requests];

    public IPayloadCodec Find(byte serial) => _codecs.GetValueOrDefault(serial) ?? throw new PayloadException($"There is no payload format {serial}");
}
