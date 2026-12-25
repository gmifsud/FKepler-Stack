using System.Collections.Concurrent;
using Kepler.Configuration;
using Kepler.Registry;

namespace Kepler.Routing;

/// <summary>An instance that can be called now.</summary>
internal sealed record Candidate(Instance Instance, Link Link, ConcurrentDictionary<ServiceKey, Breaker> Breakers);

/// <summary>
/// The instances of every service that this node calls, and a connection to each. Services that one process provides share it.
/// </summary>
public sealed class InstanceTable(ConnectionSettings settings) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ServiceKey, IReadOnlyList<Instance>> _services = [];
    private readonly Dictionary<InstanceId, InstanceConnection> _connections = [];
    private readonly ConcurrentDictionary<ServiceKey, Candidate[]> _active = new();
    private readonly HashSet<InstanceConnection> _retiring = [];
    private TaskCompletionSource _changed = NewSignal();
    private bool _disposed;

    /// <summary>Replaces what is known about a service. An observer for <see cref="IServiceRegistry.ObserveAsync"/>.</summary>
    public void Update(ServiceKey service, IReadOnlyList<Instance> instances)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(instances);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _services[service] = [.. instances.Where(instance => !settings.Blocked.Contains(instance.Id.Host))];
            var wanted = _services.Values.SelectMany(all => all).Select(instance => instance.Id).ToHashSet();
            foreach (var id in wanted.Where(id => !_connections.ContainsKey(id)))
            {
                _connections.Add(id, new InstanceConnection(id, settings, Refresh));
            }

            foreach (var id in _connections.Keys.Except(wanted).ToList())
            {
                _connections.Remove(id, out var gone);
                _retiring.Add(gone!);
                _ = RetireAsync(gone!);
            }

            // Under the same lock, so that a service is never known without its instances
            Refresh();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] ending;
        lock (_gate)
        {
            _disposed = true;
            ending = [.. _connections.Values.Concat(_retiring).Select(connection => connection.DisposeAsync().AsTask())];
            _connections.Clear();
        }

        await Task.WhenAll(ending).ConfigureAwait(false);
    }

    /// <summary>Completes at the next change. Read it before <see cref="Active"/>, so that no change is missed.</summary>
    internal Task Changed
    {
        get
        {
            lock (_gate)
            {
                return _changed.Task;
            }
        }
    }

    /// <summary>The instances of a service that are connected. Null if this node does not follow the service.</summary>
    internal IReadOnlyList<Candidate>? Active(ServiceKey service) => _active.GetValueOrDefault(service);

    /// <summary>All instances of a service, connected or not. Null if this node does not follow the service.</summary>
    internal IReadOnlyList<Instance>? Registered(ServiceKey service)
    {
        lock (_gate)
        {
            return _services.GetValueOrDefault(service);
        }
    }

    internal static InvalidOperationException NotFollowed(ServiceKey service) =>
        new($"This node does not follow {service}: it has no client for it, has not started, or '{KeplerKeys.Import.Name}' is off");

    /// <summary>Calls that wait for a reply, from any instance.</summary>
    internal int PendingCalls
    {
        get
        {
            lock (_gate)
            {
                return _connections.Values.Concat(_retiring).Sum(connection => connection.Link?.Pending.Count ?? 0);
            }
        }
    }

    /// <summary>How many instances each service has, and how many of them are connected.</summary>
    internal IReadOnlyList<(ServiceKey Key, int All, int Connected)> Known
    {
        get
        {
            lock (_gate)
            {
                return [.. _services.Select(service => (service.Key, service.Value.Count, service.Value.Count(instance => _connections.GetValueOrDefault(instance.Id)?.Link is not null)))];
            }
        }
    }

    /// <summary>Why an instance of a service is not connected, if any is not.</summary>
    /// <param name="only">The only instance of interest. Null for any.</param>
    internal Exception? FailureOf(ServiceKey service, InstanceId? only = null)
    {
        lock (_gate)
        {
            return _services.GetValueOrDefault(service, []).Where(instance => only is null || instance.Id == only).Select(instance => _connections.GetValueOrDefault(instance.Id))
                .FirstOrDefault(connection => connection is { Link: null, Failure: not null })?.Failure;
        }
    }

    private void Refresh()
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            foreach (var (service, instances) in _services)
            {
                _active[service] = [.. instances
                    .Select(instance => _connections.GetValueOrDefault(instance.Id) is { Link: { } link } connection ? new Candidate(instance, link, connection.Breakers) : null)
                    .OfType<Candidate>()];
            }

            (changed, _changed) = (_changed, NewSignal());
        }

        changed.SetResult();
    }

    private async Task RetireAsync(InstanceConnection connection)
    {
        await connection.RetireAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _retiring.Remove(connection);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
