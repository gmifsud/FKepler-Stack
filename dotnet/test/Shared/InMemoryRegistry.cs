using Kepler.Registry;

namespace Kepler.Testing;

/// <summary>A registry for tests. Nodes that share a <see cref="Store"/> see each other.</summary>
public sealed class InMemoryRegistry(InMemoryRegistry.Store store) : IServiceRegistry
{
    private readonly Dictionary<ServiceKey, Action<IReadOnlyList<Instance>>> _observers = [];

    public Task PublishAsync(Instance instance, CancellationToken cancellationToken = default)
    {
        store.Change(all =>
        {
            all.RemoveAll(entry => entry.Owner == this && entry.Instance.Service == instance.Service);
            all.Add((this, instance));
        });
        return Task.CompletedTask;
    }

    public Task WithdrawAsync(ServiceKey service, CancellationToken cancellationToken = default)
    {
        store.Change(all => all.RemoveAll(entry => entry.Owner == this && entry.Instance.Service == service));
        return Task.CompletedTask;
    }

    public Task ObserveAsync(ServiceKey service, Action<IReadOnlyList<Instance>> observer, CancellationToken cancellationToken = default)
    {
        if (!_observers.TryAdd(service, observer))
        {
            throw new InvalidOperationException($"{service} is already observed");
        }

        store.Observe(this, service, observer);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        store.Leave(this);
        return ValueTask.CompletedTask;
    }

    public sealed class Store
    {
        private readonly Lock _gate = new();
        private readonly List<(InMemoryRegistry Owner, Instance Instance)> _instances = [];
        private readonly List<Observation> _observations = [];

        internal void Change(Action<List<(InMemoryRegistry Owner, Instance Instance)>> change)
        {
            lock (_gate)
            {
                change(_instances);
                foreach (var observation in _observations)
                {
                    observation.Report(_instances);
                }
            }
        }

        internal void Observe(InMemoryRegistry owner, ServiceKey service, Action<IReadOnlyList<Instance>> observer)
        {
            lock (_gate)
            {
                var observation = new Observation(owner, service, observer);
                _observations.Add(observation);
                observation.Report(_instances);
            }
        }

        internal void Leave(InMemoryRegistry owner)
        {
            lock (_gate)
            {
                _observations.RemoveAll(observation => observation.Owner == owner);
            }

            Change(all => all.RemoveAll(entry => entry.Owner == owner));
        }
    }

    private sealed class Observation(InMemoryRegistry owner, ServiceKey service, Action<IReadOnlyList<Instance>> observer)
    {
        private Instance[]? _last;

        public InMemoryRegistry Owner => owner;

        public void Report(List<(InMemoryRegistry Owner, Instance Instance)> all)
        {
            Instance[] current = [.. all.Select(entry => entry.Instance).Where(instance => instance.Service == service)];
            if (_last is null || !_last.SequenceEqual(current))
            {
                observer(_last = current);
            }
        }
    }
}
