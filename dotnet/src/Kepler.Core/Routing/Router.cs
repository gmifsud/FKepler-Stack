using Kepler.Registry;

namespace Kepler.Routing;

/// <summary>Chooses an instance for a call. Has no state.</summary>
public static class Router
{
    private const char Separator = ',';

    /// <param name="tag">The wanted tags, separated by commas, the preferred one first.</param>
    /// <param name="leavesOut">
    /// Which candidates to leave out. Null for none. That changes nothing for the others: one that would get no calls beside them gets none without them.
    /// </param>
    /// <param name="isRepeated">
    /// Whether the call has been tried before. It does not use up a turn then, or the same instances could fail first each time.
    /// </param>
    /// <param name="needsTag">Whether one without a tag will not do if a tag is wanted.</param>
    /// <returns>Null if no candidate may receive the call.</returns>
    public static T? Choose<T>(IReadOnlyList<T> candidates, Func<T, Instance> instanceOf, string tag, Balancer balancer, Func<T, bool>? leavesOut = null, bool isRepeated = false, bool needsTag = false) where T : class
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(balancer);
        foreach (var (group, matching) in Matching(candidates, instanceOf, tag, needsTag))
        {
            if (leavesOut is not null)
            {
                var weighted = matching.Exists(candidate => balancer.WeightOf(instanceOf(candidate)) > 0);
                matching.RemoveAll(candidate => leavesOut(candidate) || (weighted && balancer.WeightOf(instanceOf(candidate)) == 0));
            }

            if (matching.Count > 0)
            {
                return ByWeight(matching, instanceOf, balancer, isRepeated ? null : group);
            }
        }

        return null;
    }

    /// <summary>All that calls with this tag can get to while nobody is missing, whatever their weight. Empty if there are none.</summary>
    internal static IReadOnlyList<Instance> FirstGroup(IReadOnlyList<Instance> instances, string tag) =>
        Matching(instances, instance => instance, tag).Select(group => group.Candidates).FirstOrDefault(group => group.Count > 0) ?? [];

    /// <summary>Whether no other instance could suit a call better, as far as tags go.</summary>
    public static bool IsFirstChoice(string instanceTag, string tag) =>
        Split(tag) is [var first, ..] ? Split(instanceTag).Contains(first) : Split(instanceTag).Length == 0;

    /// <summary>
    /// Those with the first tag, those with the second and so on, and last those without a tag. A candidate with a tag that
    /// nobody asked for never receives a call: that is what keeps a trial version away from ordinary calls.
    /// </summary>
    private static IEnumerable<(string Tag, List<T> Candidates)> Matching<T>(IReadOnlyList<T> candidates, Func<T, Instance> instanceOf, string tag, bool needsTag = false)
    {
        var wanted = Split(tag);
        var tagged = wanted.Select(each => (each, candidates.Where(candidate => Split(instanceOf(candidate).Tag).Contains(each)).ToList()));
        return needsTag && wanted.Length > 0 ? tagged : tagged.Append(("", [.. candidates.Where(candidate => Split(instanceOf(candidate).Tag).Length == 0)]));
    }

    /// <summary>Each candidate gets calls in proportion to its weight. If no candidate has any weight, all get the same.</summary>
    private static T ByWeight<T>(List<T> candidates, Func<T, Instance> instanceOf, Balancer balancer, string? group) where T : class
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var total = candidates.Sum(candidate => balancer.WeightOf(instanceOf(candidate)));
        if (total == 0)
        {
            return candidates[(int)balancer.Next(candidates.Count, group)];
        }

        var place = balancer.Next(total, group);
        return candidates.First(candidate => (place -= balancer.WeightOf(instanceOf(candidate))) < 0);
    }

    private static string[] Split(string tag) => tag.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
