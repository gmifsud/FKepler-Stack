using System.Collections.Concurrent;
using System.Diagnostics;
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
public sealed class GuardedInvoker(ICallInvoker next, ServiceExports fallbacks, Settings settings, Func<ServiceKey, string?> profileOf, TimeProvider time, NodeTelemetry telemetry) : ICallInvoker
{
    private readonly ConcurrentDictionary<ServiceKey, Guard> _guards = new();

    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var guard = _guards.GetOrAdd(invocation.Operation.Service, service => new Guard(Protection.From(settings, profileOf(service))));
        return guard.Protection == Protection.None ? next.InvokeAsync(invocation, cancellationToken) : GuardAsync(invocation, guard, cancellationToken);
    }

    private async Task<object?> GuardAsync(Invocation invocation, Guard guard, CancellationToken cancellationToken)
    {
        var operation = invocation.Operation;
        // Before the attempts, which take some of the time that the caller allows
        var ends = Deadline.Earlier(invocation.Context.Timeout is { Ticks: > 0 } timeout ? new Deadline(timeout, time) : null, invocation.Context.Deadline);
        // A generic call has no contract that an implementation could fulfil
        var fallback = fallbacks.Find(operation.Service) is { } export && export.Has(operation) ? export : null;
        try
        {
            return guard.Protection.IsSwitchedOff
                ? await RefuseAsync(invocation, FailureCode.Unavailable, $"Calls to {operation.Service} are switched off by '{KeplerKeys.Demote.Name}'").ConfigureAwait(false)
                : await LimitAsync(invocation, guard, cancellationToken).ConfigureAwait(false);
        }
        // The only code that promises that nothing has run, and that says nothing about this node's own limits
        catch (KeplerException failure) when (failure.Code == FailureCode.Unavailable && fallback is not null && (guard.Protection.IsSwitchedOff || guard.Protection.FallsBack))
        {
            telemetry.FellBack(operation.FullName!);
        }

        // The instance was meant for the service that it stands in for, and the timeout for everything together
        using ((invocation.Context with { Instance = null, Timeout = null, Deadline = ends }).Replace())
        {
            return await fallback.RunAsync(operation, invocation.Arguments, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<object?> LimitAsync(Invocation invocation, Guard guard, CancellationToken cancellationToken)
    {
        if (!Admission.TryAdd(ref guard.Calls, 1, guard.Protection.Limit))
        {
            return await RefuseAsync(invocation, FailureCode.ResourceExhausted, $"{guard.Protection.Limit} calls to {invocation.Operation.Service} are on their way already, and '{KeplerKeys.ClientLimit.Name}' allows no more").ConfigureAwait(false);
        }

        try
        {
            return await next.InvokeAsync(invocation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref guard.Calls);
        }
    }

    /// <summary>Measured like any other call, or nobody would see why the application fails.</summary>
    private Task<object?> RefuseAsync(Invocation invocation, FailureCode code, string reason)
    {
        var refused = Task.FromException<object?>(new KeplerException(code, reason));
        return telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Client, time, _ => refused) : refused;
    }

    private sealed class Guard(Protection protection)
    {
        public Protection Protection => protection;

        public long Calls;
    }
}
