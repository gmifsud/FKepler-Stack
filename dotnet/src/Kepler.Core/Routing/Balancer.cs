using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Kepler.Configuration;
using Kepler.Registry;

namespace Kepler.Routing;

/// <summary>Shares out the calls to one service among the instances that suit them, in proportion to their weight.</summary>
/// <param name="inTurn">Whether instances take turns. Otherwise chance decides.</param>
/// <param name="locations">What the location of an instance adds to its weight. Can be negative.</param>
/// <param name="elsewhere">What any other location adds.</param>
public sealed class Balancer(Random random, bool inTurn = false, IReadOnlyDictionary<string, int>? locations = null, int elsewhere = 0)
{
    // Java's names for them
    private const string ByChance = "default";
    private const string InTurn = "roundrobin";

    /// <summary>The inverse of the golden ratio. Multiples of it spread out evenly.</summary>
    private const double Spread = 0.618033988749895;

    // As many as there are tags in the registry. They begin anywhere, or clients that start together would all call the same instance first
    private readonly ConcurrentDictionary<string, StrongBox<long>> _turns = new(StringComparer.Ordinal);

    /// <exception cref="InvalidSettingException">A setting cannot work.</exception>
    public static Balancer From(Settings settings, string? profile, Random random)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var inTurn = settings.Get(KeplerKeys.Routing, profile) switch
        {
            ByChance => false,
            InTurn => true,
            _ => throw new InvalidSettingException(KeplerKeys.Routing.Name, $"{ByChance} or {InTurn}"),
        };
        return settings.Get(KeplerKeys.LocationEnabled)
            ? new Balancer(random, inTurn, settings.MembersOf(KeplerKeys.LocationWeight, profile), settings.Get(KeplerKeys.LocationWeight))
            : new Balancer(random, inTurn);
    }

    internal long WeightOf(Instance instance) => Math.Max(0, (long)instance.Weight + (locations?.GetValueOrDefault(instance.Location, elsewhere) ?? 0));

    /// <summary>A place from 0 to below <paramref name="places"/>.</summary>
    /// <param name="group">Calls with the same tag take turns among themselves. Null for a call that is not to use up a turn.</param>
    internal long Next(long places, string? group)
    {
        if (!inTurn || group is null)
        {
            return random.NextInt64(places);
        }

        // With a stride that has no divisor in common with the number of places, as many calls in a row meet each place once
        var stride = Math.Max(1, (long)(places * Spread));
        while (BigInteger.GreatestCommonDivisor(stride, places) != 1)
        {
            stride++;
        }

        var turn = Interlocked.Increment(ref _turns.GetOrAdd(group, _ => new StrongBox<long>(random.Next())).Value);
        return (long)((UInt128)(turn % places) * (UInt128)stride % (UInt128)places);
    }
}
