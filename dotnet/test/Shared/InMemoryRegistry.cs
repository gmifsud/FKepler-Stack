using Kepler.Registry;

namespace Kepler.Testing;

/// <summary>A registry for tests. Nodes that share a <see cref="Store"/> see each other.</summary>
public sealed class InMemoryRegistry(InMemoryRegistry.Store store) : IServiceRegistry, INodeBoard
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

    public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush) => store.Show(this, status, settings, onPush);

    public ValueTask DisposeAsync()
    {
        store.Leave(this);
        return ValueTask.CompletedTask;
    }

    public sealed class Store
    {
        /// <summary>What nodes show of themselves, by sid.</summary>
        public IReadOnlyDictionary<string, (InMemoryRegistry Owner, NodeStatus Status, IReadOnlyDictionary<string, string> Settings)> Entries
        {
            get
            {
                lock (_gate)
                {
                    // Whoever was first keeps the name until it leaves
                    return _shown.GroupBy(entry => entry.Status.Sid).ToDictionary(same => same.Key, same => same.First());
                }
            }
        }

        /// <summary>Writes to the settings that a node shows, as an operator would.</summary>
        public void Push(string sid, IReadOnlyDictionary<string, string> pushed)
        {
            Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush;
            lock (_gate)
            {
                onPush = _onPush[Entries[sid].Owner];
            }

            // One at a time
            lock (_pushing)
            {
                var settings = onPush(pushed);
                lock (_gate)
                {
                    var index = _shown.FindIndex(entry => entry.Status.Sid == sid);
                    _shown[index] = _shown[index] with { Settings = settings };
                }
            }
        }

        internal void Show(InMemoryRegistry owner, NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush)
        {
            lock (_gate)
            {
                var index = _shown.FindIndex(entry => entry.Owner == owner && entry.Status.Sid == status.Sid);
                if (index < 0)
                {
                    _shown.Add((owner, status, settings));
                }
                else
                {
                    _shown[index] = (owner, status, settings);
                }

                _onPush[owner] = onPush;
            }
        }

        private readonly Lock _gate = new();
        private readonly Lock _pushing = new();
        private readonly Dictionary<InMemoryRegistry, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>>> _onPush = [];
        private readonly List<(InMemoryRegistry Owner, NodeStatus Status, IReadOnlyDictionary<string, string> Settings)> _shown = [];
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
                _shown.RemoveAll(entry => entry.Owner == owner);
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
