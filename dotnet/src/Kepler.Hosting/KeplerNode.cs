using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Registry;
using Kepler.Routing;
using Microsoft.Extensions.Hosting;

namespace Kepler.Hosting;

/// <summary>The services that this node calls.</summary>
internal sealed class References(IEnumerable<Reference> references)
{
    private readonly Dictionary<ServiceKey, string?> _profiles = references.GroupBy(reference => reference.Key).ToDictionary(same => same.Key, OnlyProfile);

    public IEnumerable<ServiceKey> Keys => _profiles.Keys;

    public IEnumerable<Type> Interfaces => references.Select(reference => reference.Interface).OfType<Type>().Distinct();

    public string? ProfileOf(ServiceKey service) => _profiles.GetValueOrDefault(service);

    private static string? OnlyProfile(IGrouping<ServiceKey, Reference> same) => same.Select(reference => reference.Profile).Distinct().ToList() is [var profile]
        ? profile
        : throw new InvalidOperationException($"{same.Key} has clients with different profiles");
}

/// <summary>Starts with the host, and follows the services that this node calls. The container ends the connections.</summary>
internal sealed class KeplerNode(References references, Membership membership, InstanceTable table, Settings settings) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var service in references.Keys)
        {
            // Otherwise the first call would find out what is wrong with them
            _ = CallPolicy.From(settings, references.ProfileOf(service));
        }

        return Task.WhenAll(references.Keys.Select(service =>
            membership.ObserveAsync(service, instances => table.Update(service, instances), references.ProfileOf(service), cancellationToken)));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
