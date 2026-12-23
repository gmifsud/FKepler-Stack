namespace Kepler;

/// <summary>How long to wait before trying again.</summary>
/// <param name="First">After the first failure. Doubles with each further one.</param>
/// <param name="Longest">The most it grows to.</param>
public sealed record Backoff(TimeSpan First, TimeSpan Longest)
{
    /// <summary>The upper half of each delay is random, so that nodes that failed together do not return together.</summary>
    /// <param name="failures">How many attempts have failed in a row, at least one.</param>
    public TimeSpan After(int failures, Random random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failures, 1);
        ArgumentNullException.ThrowIfNull(random);
        var delay = Math.Min(First.TotalMilliseconds * Math.Pow(2, failures - 1), Longest.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(delay * (0.5 + (random.NextDouble() / 2)));
    }
}
