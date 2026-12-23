using Kepler.Configuration;
using Kepler.Hosting.Configuration;
using Kepler.Registry;
using Kepler.ZooKeeper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        services.TryAddSingleton<Membership>();
        configure(new KeplerBuilder(services));
        return services;
    }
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
}
