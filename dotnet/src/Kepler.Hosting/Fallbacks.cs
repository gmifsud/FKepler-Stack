using Kepler.Contracts;
using Kepler.Serving;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Hosting;

/// <summary>A local implementation that answers when no other node can.</summary>
internal sealed record Fallback(Type Interface, Type Implementation);

/// <summary>The fallbacks of this node, as the core runs them.</summary>
internal sealed class Fallbacks(IEnumerable<Fallback> fallbacks, References references, ServiceCatalogue catalogue, IServiceScopeFactory scopes)
{
    /// <exception cref="ContractException">A service has two, or this node does not call it.</exception>
    public ServiceExports Services { get; } = new(fallbacks.Select(fallback =>
    {
        var key = ServiceCatalogue.KeyOf(fallback.Interface)!;
        return references.Interfaces.Contains(fallback.Interface)
            ? new ServiceExport(key, catalogue.Find(key)!, Exports.ActivationOf(fallback.Implementation, scopes))
            : throw new ContractException([$"{key} has a fallback but no client"]);
    }));
}
