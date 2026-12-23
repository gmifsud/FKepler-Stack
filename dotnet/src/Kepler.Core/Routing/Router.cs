using Kepler.Registry;

namespace Kepler.Routing;

/// <summary>Chooses an instance for a call. Has no state, and takes chance as an argument.</summary>
public static class Router
{
    private const char Separator = ',';

    /// <param name="tag">The wanted tags, separated by commas, the preferred one first.</param>
    /// <param name="except">
    /// Instances to leave out. That changes nothing for the others: one that would get no calls beside them gets none without them.
    /// </param>
    /// <returns>Null if no candidate may receive the call.</returns>
    public static T? Choose<T>(IReadOnlyList<T> candidates, Func<T, Instance> instanceOf, string tag, Random random, IReadOnlySet<InstanceId>? except = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(random);
        foreach (var matching in Matching(candidates, instanceOf, tag))
        {
            if (except is { Count: > 0 })
            {
                var weighted = matching.Exists(candidate => instanceOf(candidate).Weight > 0);
                matching.RemoveAll(candidate => except.Contains(instanceOf(candidate).Id) || (weighted && instanceOf(candidate).Weight == 0));
            }

            if (matching.Count > 0)
            {
                return ByWeight(matching, instanceOf, random);
            }
        }

        return null;
    }

    /// <summary>Whether no other instance could suit a call better, as far as tags go.</summary>
    public static bool IsFirstChoice(string instanceTag, string tag) =>
        Split(tag) is [var first, ..] ? Split(instanceTag).Contains(first) : Split(instanceTag).Length == 0;

    /// <summary>
    /// Those with the first tag, those with the second and so on, and last those without a tag. A candidate with a tag that
    /// nobody asked for never receives a call: that is what keeps a trial version away from ordinary calls.
    /// </summary>
    private static IEnumerable<List<T>> Matching<T>(IReadOnlyList<T> candidates, Func<T, Instance> instanceOf, string tag) =>
        Split(tag).Select(wanted => candidates.Where(candidate => Split(instanceOf(candidate).Tag).Contains(wanted)).ToList())
            .Append([.. candidates.Where(candidate => Split(instanceOf(candidate).Tag).Length == 0)]);

    /// <summary>Each candidate gets calls in proportion to its weight. If no candidate has any weight, all get the same.</summary>
    private static T ByWeight<T>(List<T> candidates, Func<T, Instance> instanceOf, Random random) where T : class
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var total = candidates.Sum(candidate => (long)instanceOf(candidate).Weight);
        if (total == 0)
        {
            return candidates[random.Next(candidates.Count)];
        }

        var place = random.NextInt64(total);
        return candidates.First(candidate => (place -= instanceOf(candidate).Weight) < 0);
    }

    private static string[] Split(string tag) => tag.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
