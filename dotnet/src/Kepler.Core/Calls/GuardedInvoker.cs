using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Serving;
using Kepler.Telemetry;

namespace Kepler.Calls;

/// <summary>
/// Protects the application from a service that is slow, away or switched off: limits how many calls are on their way, and lets
/// a local implementation answer the calls that reached nobody. Does nothing unless the settings say so.
/// </summary>
/// <param name="fallbacks">The local implementations.</param>
public sealed class GuardedInvoker(RuledInvoker next, ServiceExports fallbacks, CallRulesOfServices rules, TimeProvider time, NodeTelemetry telemetry) : RuledInvoker(rules)
{
    /// <summary>The calls on their way, by service. They outlast a change of the settings.</summary>
    private readonly ConcurrentDictionary<ServiceKey, StrongBox<long>> _calls = new();

    internal override Task<object?> InvokeAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken) =>
        rules.Protection == Protection.None ? next.InvokeAsync(invocation, rules, cancellationToken) : GuardAsync(invocation, rules, cancellationToken);

    private async Task<object?> GuardAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        var protection = rules.Protection;
        var operation = invocation.Operation;
        // Before the attempts, which take some of the time that the caller allows
        var ends = Deadline.Earlier(invocation.Context.Timeout is { Ticks: > 0 } timeout ? new Deadline(timeout, time) : null, invocation.Context.Deadline);
        // A generic call has no contract that an implementation could fulfil
        var fallback = fallbacks.Find(operation.Service) is { } export && export.Has(operation) ? export : null;
        try
        {
            return protection.IsSwitchedOff
                ? await RefuseAsync(invocation, FailureCode.Unavailable, $"Calls to {operation.Service} are switched off by '{KeplerKeys.Demote.Name}'").ConfigureAwait(false)
                : await LimitAsync(invocation, rules, cancellationToken).ConfigureAwait(false);
        }
        // The only code that promises that nothing has run, and that says nothing about this node's own limits
        catch (KeplerException failure) when (failure.Code == FailureCode.Unavailable && fallback is not null && (protection.IsSwitchedOff || protection.FallsBack))
        {
            telemetry.FellBack(operation.FullName!);
        }

        // The instance was meant for the service that it stands in for, and the timeout for everything together
        using ((invocation.Context with { Instance = null, Timeout = null, Deadline = ends }).Replace())
        {
            return await fallback.RunAsync(operation, invocation.Arguments, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<object?> LimitAsync(Invocation invocation, CallRules rules, CancellationToken cancellationToken)
    {
        var calls = _calls.GetOrAdd(invocation.Operation.Service, _ => new());
        if (!Admission.TryAdd(ref calls.Value, 1, rules.Protection.Limit))
        {
            return await RefuseAsync(invocation, FailureCode.ResourceExhausted, $"{rules.Protection.Limit} calls to {invocation.Operation.Service} are on their way already, and '{KeplerKeys.ClientLimit.Name}' allows no more").ConfigureAwait(false);
        }

        try
        {
            return await next.InvokeAsync(invocation, rules, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref calls.Value);
        }
    }

    /// <summary>Measured like any other call, or nobody would see why the application fails.</summary>
    private Task<object?> RefuseAsync(Invocation invocation, FailureCode code, string reason)
    {
        var refused = Task.FromException<object?>(new KeplerException(code, reason));
        return telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Client, time, _ => refused) : refused;
    }
}
