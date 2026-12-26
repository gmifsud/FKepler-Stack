namespace Kepler.Registry;

/// <summary>Where nodes announce their services and find those of others.</summary>
public interface IServiceRegistry : IAsyncDisposable
{
    /// <summary>
    /// Announces the instance until it is withdrawn or the registry is disposed, whatever happens to the connection.
    /// Publishing another instance of the same service replaces it.
    /// </summary>
    Task PublishAsync(Instance instance, CancellationToken cancellationToken = default);

    /// <summary>Does nothing if the service is not published.</summary>
    Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reports every instance of a service, now and after each change. A report is complete and replaces the one before it.
    /// Losing the registry is not a change, so the last report stays valid. A service can be observed once.
    /// </summary>
    /// <param name="observer">Called for one report at a time. It must return quickly. If this method fails, it may have been called, and is not called again.</param>
    Task ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, CancellationToken cancellationToken = default);
}
