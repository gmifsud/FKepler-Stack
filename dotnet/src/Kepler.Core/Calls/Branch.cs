using Kepler.Registry;
using Kepler.Routing;

namespace Kepler.Calls;

/// <summary>What sets a call apart that is one part of a larger one. From its invoker on, it is a call like any other.</summary>
/// <param name="Ends">When the whole must have ended, by its own time or its caller's. Null for never.</param>
internal sealed record Branch(Deadline? Ends)
{
    private int _open;

    /// <summary>The only instance that may get it, even if others would do. It gets it also while it gets no other calls. Null for any.</summary>
    public InstanceId? Target { get; init; }

    /// <summary>Whether an instance without a tag will not do if a tag is wanted.</summary>
    public bool NeedsTag { get; init; }

    /// <summary>What the other parts have taken, if no two of them may get to the same instance. Null if that does not matter.</summary>
    public Claims? Claims { get; init; }

    public bool HasRivals => Claims?.HasOther(this) == true;

    /// <summary>Null if nobody can take anything.</summary>
    public Func<Candidate, bool>? TakenByRivals => Claims is null ? null : candidate => Claims.IsTaken(candidate.Instance.Id, this);

    /// <summary>Whether a provider can have run the operation. Only right once the call has ended.</summary>
    public bool MayHaveRun => Volatile.Read(ref _open) > 0;

    public void Sent() => Interlocked.Increment(ref _open);

    /// <summary>The last request has not run.</summary>
    public void WasRefused() => Interlocked.Decrement(ref _open);

    /// <summary>Awaits an attempt that is about to be sent.</summary>
    public async Task<object?> FollowAsync(Task<object?> attempt)
    {
        Sent();
        try
        {
            return await attempt.ConfigureAwait(false);
        }
        catch (KeplerException refusal) when (refusal.Code.ProvesNothingRan())
        {
            WasRefused();
            throw;
        }
    }
}

/// <summary>
/// The instances that the parts of a call have for themselves. Whatever one has tried stays its own until the whole ends, unless it gives up.
/// </summary>
/// <param name="count">How many parts there are.</param>
internal sealed class Claims(int count)
{
    private readonly Lock _gate = new();
    // By address: a node that was killed and is back is listed twice for a while, and both entries lead to it
    private readonly Dictionary<(string Host, int Port), Branch> _owners = [];
    private readonly HashSet<Branch> _ended = new(ReferenceEqualityComparer.Instance);

    public bool HasOther(Branch branch)
    {
        lock (_gate)
        {
            return _owners.Values.Any(owner => !ReferenceEquals(owner, branch));
        }
    }

    public bool IsTaken(InstanceId instance, Branch branch)
    {
        lock (_gate)
        {
            return _owners.TryGetValue((instance.Host, instance.Port), out var owner) && !ReferenceEquals(owner, branch);
        }
    }

    public bool TryTake(InstanceId instance, Branch branch)
    {
        lock (_gate)
        {
            return _owners.TryAdd((instance.Host, instance.Port), branch) || ReferenceEquals(_owners[(instance.Host, instance.Port)], branch);
        }
    }

    /// <summary>For a part that finds no instance. The last one must not give up: it does what an ordinary call would, and may go wherever the others were.</summary>
    public bool TryGiveUp(Branch branch)
    {
        lock (_gate)
        {
            if (_ended.Count == count - 1)
            {
                return false;
            }

            foreach (var own in _owners.Where(entry => ReferenceEquals(entry.Value, branch)).Select(entry => entry.Key).ToList())
            {
                _owners.Remove(own);
            }

            _ended.Add(branch);
            return true;
        }
    }

    public void End(Branch branch)
    {
        lock (_gate)
        {
            _ended.Add(branch);
        }
    }
}

/// <summary>What the settings say about calls that go to several instances.</summary>
/// <param name="Tags">One branch for each. Empty for a single one, with the tag that any call would have.</param>
/// <param name="Span">How many instances compete, whatever the operation says. Null if that decides.</param>
internal sealed record Branching(bool ForksAndJoins, bool Broadcasts, IReadOnlyList<string> Tags, bool Competes = false, int? Span = null)
{
    private const char Separator = ';';

    public static Branching None { get; } = new(false, false, []);

    public static Branching From(Configuration.Settings settings, string? profile) => new(
        settings.Get(Configuration.KeplerKeys.ForkJoinEnabled),
        settings.Get(Configuration.KeplerKeys.BroadcastEnabled),
        // As in Java: an empty entry asks for instances without a tag, but those at the end do not count
        settings.Get(Configuration.KeplerKeys.ForkTags, profile).TrimEnd(' ', Separator) is { Length: > 0 } tags ? tags.Split(Separator, StringSplitOptions.TrimEntries) : [],
        settings.Get(Configuration.KeplerKeys.CompeteEnabled),
        settings.Get(Configuration.KeplerKeys.CompeteSpan, profile) switch
        {
            0 => null,
            > 0 and var span => span,
            _ => throw new Configuration.InvalidSettingException(Configuration.KeplerKeys.CompeteSpan.Name, "more than zero"),
        });
}
