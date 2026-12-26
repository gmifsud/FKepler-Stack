using Kepler.Registry;

namespace Kepler.ZooKeeper;

/// <summary>One service that this node follows, and what it last saw.</summary>
internal sealed class Observation(ServiceKey service, string servicePath, Action<IReadOnlyList<Instance>> observer)
{
    private readonly string _childPrefix = servicePath + "/";
    // Guarded by the registry's lock
    private Staleness _stale = Staleness.All();

    public ServiceKey Service => service;

    public string ServicePath => servicePath;

    public Action<IReadOnlyList<Instance>> Observer => observer;

    /// <summary>Completes with the first report.</summary>
    public Completion Reported { get; } = new();

    // The rest belongs to the registry's loop

    public Dictionary<string, Node> Nodes { get; } = new(StringComparer.Ordinal);

    public Instance[]? Last { get; set; }

    /// <summary>A watch on the path has fired.</summary>
    public void MarkStale(string path)
    {
        if (path == servicePath)
        {
            _stale.List = true;
        }
        // Not what is deeper, which belongs to another version of the service
        else if (path.StartsWith(_childPrefix, StringComparison.Ordinal) && !path.AsSpan(_childPrefix.Length).Contains('/'))
        {
            _stale.Nodes.Add(path[_childPrefix.Length..]);
        }
    }

    public void MarkAllStale() => _stale = Staleness.All();

    /// <summary>What must be read now. Whatever changes from here on is for the next time.</summary>
    public Staleness TakeStale(bool everything)
    {
        var taken = everything ? Staleness.All() : _stale;
        _stale = new Staleness();
        return taken;
    }
}

/// <summary>The part of an <see cref="Observation"/> that may have changed.</summary>
internal sealed class Staleness
{
    /// <summary>Which nodes there are.</summary>
    public bool List { get; set; }

    /// <summary>The content of every node.</summary>
    public bool EveryNode { get; private init; }

    /// <summary>The names of nodes whose content may have changed.</summary>
    public HashSet<string> Nodes { get; } = new(StringComparer.Ordinal);

    public bool IsNone => !List && Nodes.Count == 0;

    public static Staleness All() => new() { List = true, EveryNode = true };
}

/// <summary>A node as it was read.</summary>
/// <param name="Version">Changes whenever the node does, even if it is deleted and created again.</param>
/// <param name="Instance">Null if it is not an instance.</param>
internal sealed record Node(long Version, Instance? Instance);
