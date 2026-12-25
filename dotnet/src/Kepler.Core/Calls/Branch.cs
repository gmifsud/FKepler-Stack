using Kepler.Registry;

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

/// <summary>What the settings say about calls that go to several instances.</summary>
/// <param name="Tags">One branch for each. Empty for a single one, with the tag that any call would have.</param>
internal sealed record Branching(bool ForksAndJoins, bool Broadcasts, IReadOnlyList<string> Tags)
{
    private const char Separator = ';';

    public static Branching None { get; } = new(false, false, []);

    public static Branching From(Configuration.Settings settings, string? profile) => new(
        settings.Get(Configuration.KeplerKeys.ForkJoinEnabled),
        settings.Get(Configuration.KeplerKeys.BroadcastEnabled),
        // As in Java: an empty entry asks for instances without a tag, but those at the end do not count
        settings.Get(Configuration.KeplerKeys.ForkTags, profile).TrimEnd(' ', Separator) is { Length: > 0 } tags ? tags.Split(Separator, StringSplitOptions.TrimEntries) : []);
}
