using Kepler.Registry;

namespace Kepler.ZooKeeper;

/// <summary>What one service of this node should look like in ZooKeeper, and what is known to be there.</summary>
internal sealed class Publication(string servicePath)
{
    public string ServicePath => servicePath;

    // What callers asked for, oldest first. Guarded by the registry's lock
    private readonly List<Request> _requests = [];

    /// <summary>What there should be, or null if nobody wants anything.</summary>
    public Request? Current => _requests.LastOrDefault();

    public IEnumerable<Request> Requests => _requests;

    /// <param name="instance">Null if there should be no node.</param>
    public Request Ask(Instance? instance)
    {
        var request = new Request(instance);
        _requests.Add(request);
        return request;
    }

    /// <summary>Its caller is told that it failed. What was asked for before counts again.</summary>
    public void Drop(Request request) => _requests.Remove(request);

    /// <summary>ZooKeeper has what a request asks for, which settles the earlier ones too.</summary>
    public void Settle(Request request)
    {
        for (var settled = false; !settled && _requests.Count > 0;)
        {
            settled = _requests[0] == request;
            _requests[0].Applied.Succeed();
            if (!settled)
            {
                _requests.RemoveAt(0);
            }
        }
    }

    // The rest belongs to the registry's loop

    /// <summary>The path of the node, if it is known to exist.</summary>
    public string? Node { get; set; }

    /// <summary>What the node contains. Null if that is not known.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Whether the last attempt failed, so that nothing about the node is certain.</summary>
    public bool IsSuspect { get; set; }

    /// <summary>Whether a node may exist that is not in <see cref="Node"/>.</summary>
    public bool Unconfirmed { get; set; }

    /// <summary>The node is gone.</summary>
    public void Forget() => (Node, Content, Unconfirmed) = (null, null, false);
}

/// <summary>One call. Two calls that ask for the same are still two.</summary>
internal sealed class Request(Instance? instance)
{
    public Instance? Instance => instance;

    public Completion Applied { get; } = new();
}

/// <summary>A result that callers may wait for, although nobody has to.</summary>
internal sealed class Completion
{
    private readonly TaskCompletionSource _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Task => _source.Task;

    public void Succeed() => _source.TrySetResult();

    public void Fail(Exception failure)
    {
        _source.TrySetException(failure);
        // Marks it as observed
        _ = Task.Exception;
    }
}
