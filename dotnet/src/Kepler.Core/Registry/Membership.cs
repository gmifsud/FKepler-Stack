using Kepler.Configuration;

namespace Kepler.Registry;

/// <summary>This node's part in the registry, as far as its settings allow. A profile can switch each service on or off.</summary>
public sealed class Membership(Settings settings, IServiceRegistry registry)
{
    /// <returns>False if the settings switch publishing off.</returns>
    public async Task<bool> PublishAsync(LocalNode node, ServiceKey service, string? profile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!settings.Get(KeplerKeys.Export, profile))
        {
            return false;
        }

        await registry.PublishAsync(node.Provide(service, profile), cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default) => registry.WithdrawAsync(service, cancellationToken);

    /// <returns>False if the settings switch observing off. The observer is then never called.</returns>
    public async Task<bool> ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, string? profile = null, CancellationToken cancellationToken = default)
    {
        if (!settings.Get(KeplerKeys.Import, profile))
        {
            return false;
        }

        await registry.ObserveAsync(service, observer, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
