using System.Collections.Concurrent;
using Kepler.Configuration;
using Kepler.Registry;
using Kepler.Routing;

namespace Kepler.Calls;

/// <summary>What the settings say about calls to one service. Read once for each call, so a push cannot change half of it.</summary>
/// <param name="settings">What everything else follows from.</param>
public sealed record CallRules(Settings Settings, CallPolicy Policy, Protection Protection, Balancer Balancer)
{
    internal Branching Branching { get; private init; } = Branching.None;

    /// <summary>Null for a call by itself.</summary>
    internal Branch? Branch { get; init; }

    /// <exception cref="InvalidSettingException">A setting cannot work.</exception>
    public static CallRules From(Settings settings, string? profile, Random random) =>
        new(settings, CallPolicy.From(settings, profile), Protection.From(settings, profile), Balancer.From(settings, profile, random)) { Branching = Branching.From(settings, profile) };
}

/// <summary>The rules for every service that is called.</summary>
/// <param name="profileOf">The configuration profile of a service.</param>
public sealed class CallRulesOfServices(CurrentSettings settings, Func<ServiceKey, string?> profileOf, Random random)
{
    private readonly Random _random = random;
    private readonly Derived<ConcurrentDictionary<ServiceKey, CallRules>> _rules = new(settings, _ => new());

    internal CallRules For(ServiceKey service)
    {
        var now = settings.Now;
        // Without a closure, because every call comes through here
        return _rules.For(now).GetOrAdd(service, static (key, from) => CallRules.From(from.Settings, from.Rules.ProfileOf(key), from.Rules._random), (Settings: now, Rules: this));
    }

    internal string? ProfileOf(ServiceKey service) => profileOf(service);
}

/// <summary>An invoker that follows the rules. If one passes a call to another, both follow the same.</summary>
public abstract class RuledInvoker(CallRulesOfServices rules) : ICallInvoker
{
    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return InvokeAsync(invocation, rules.For(invocation.Operation.Service), cancellationToken);
    }

    internal abstract Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken);
}
