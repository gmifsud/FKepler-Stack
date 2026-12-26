using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Routing;
using Kepler.Serving;

namespace Kepler.Telemetry;

/// <summary>
/// What a node measures, and the traces that it takes part in. Costs next to nothing while nobody listens. Names follow the
/// OpenTelemetry conventions for RPC, and those that start with <c>kepler.</c> are its own.
/// </summary>
/// <param name="meter">One for each node, so that two nodes in a process can be told apart. Disposed with this.</param>
public sealed class NodeTelemetry(Meter meter) : IDisposable
{
    /// <summary>Of the activity source and of the meter.</summary>
    public const string Name = "Kepler";

    private static readonly ActivitySource Source = new(Name);

    /// <summary>In seconds. The boundaries are part of the conventions.</summary>
    private static readonly InstrumentAdvice<double> Durations = new()
    {
        HistogramBucketBoundaries = [0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60],
    };

    private readonly Histogram<double> _made = meter.CreateHistogram("rpc.client.call.duration", "s", "How long calls take, further attempts included", advice: Durations);
    private readonly Histogram<double> _served = meter.CreateHistogram("rpc.server.call.duration", "s", "How long requests take", advice: Durations);
    private readonly Counter<long> _retries = meter.CreateCounter<long>("kepler.client.retries", "{attempt}", "Attempts after the first one of a call");
    private readonly Counter<long> _suspended = meter.CreateCounter<long>("kepler.client.suspensions", "{suspension}", "Instances that got no more calls, because they did not answer");
    private readonly Counter<long> _fallbacks = meter.CreateCounter<long>("kepler.client.fallbacks", "{call}", "Calls that went to a local implementation");
    private readonly Counter<long> _lost = meter.CreateCounter<long>("kepler.server.lost", "{request}", "Requests that could not be answered, because they do not say which call they belong to");
    private readonly Counter<long> _abandoned = meter.CreateCounter<long>("kepler.server.abandoned", "{request}", "Requests that were cancelled because the node had to stop");

    private readonly ConcurrentDictionary<string, long> _mismatches = Mismatches(meter);
    private readonly Counter<long> _compensations = meter.CreateCounter<long>("kepler.compensation.attempts", "{attempt}", "Attempts to undo a step");

    /// <summary>Whether <see cref="CallAsync"/> does anything besides calling.</summary>
    internal bool ObservesCalls => _made.Enabled || Source.HasListeners();

    public void Dispose() => meter.Dispose();

    /// <summary>Makes a call, and records it once, however it ends.</summary>
    /// <param name="kind"><see cref="ActivityKind.Internal"/> if it stays within the node.</param>
    internal async Task<object?> CallAsync(Invocation invocation, ActivityKind kind, TimeProvider time, Func<ObservedCall, Task<object?>> call)
    {
        var operation = invocation.Operation;
        // Started here and not in the caller, whose own activity would change otherwise
        using var observed = new ObservedCall(_made, time, operation.FullName, Start(operation.FullName, kind, Activity.Current is null ? TraceHeaders.Parent(invocation.Context.Headers) : default));
        if (operation.FullName is null)
        {
            observed.Asks(operation.Service, operation.Name);
        }

        try
        {
            return await call(observed).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            if (failure is KeplerException { Withheld: { } thrown } known)
            {
                observed.Fail(thrown, operation, known.Code);
            }
            else
            {
                observed.Fail(failure, operation);
            }

            throw;
        }
    }

    /// <summary>Begins to observe a request. Must be called in the asynchronous method that answers it.</summary>
    /// <param name="method">Null if this node does not know it.</param>
    /// <returns>Null if nobody listens.</returns>
    internal ObservedCall? Receive(RequestHead head, string? method, TimeProvider time)
    {
        // Whatever the node was doing when it began to listen is not what this request belongs to
        Activity.Current = null;
        if (!_served.Enabled && !Source.HasListeners())
        {
            return null;
        }

        var activity = Start(method, ActivityKind.Server, Source.HasListeners() ? TraceHeaders.Parent(head.Headers) : default);
        var observed = new ObservedCall(_served, time, method, activity);
        observed.ComesFrom(head.Headers);
        if (method is null)
        {
            observed.Asks(head.Service, head.Operation);
        }

        return observed;
    }

    internal void Retried(string? method, FailureCode code) =>
        _retries.Add(1, new(ObservedCall.Method, method ?? ObservedCall.OtherMethod), new(ObservedCall.ErrorType, ObservedCall.NameOf(code)));

    /// <summary>With the registered type only, because the peer chooses the other names.</summary>
    public void Mismatched(ContractMismatch mismatch)
    {
        ArgumentNullException.ThrowIfNull(mismatch);
        _mismatches.AddOrUpdate(mismatch.Type.JavaName, 1, (_, count) => count + 1);
    }

    /// <summary>Reports totals. Each is counted only once, so whoever starts to listen later would never hear of it.</summary>
    private static ConcurrentDictionary<string, long> Mismatches(Meter meter)
    {
        var counts = new ConcurrentDictionary<string, long>();
        meter.CreateObservableCounter(
            "kepler.contract.mismatches",
            () => counts.Select(entry => new Measurement<long>(entry.Value, new KeyValuePair<string, object?>("kepler.type", entry.Key))),
            "{mismatch}",
            "Fields and classes that a contract and a provider do not have in common, each once");
        return counts;
    }

    internal void Suspended(ServiceKey service) => _suspended.Add(1, new KeyValuePair<string, object?>("kepler.service", $"{service}"));

    internal void FellBack(string method) => _fallbacks.Add(1, new KeyValuePair<string, object?>(ObservedCall.Method, method));

    internal void Lost() => _lost.Add(1);

    internal void Abandoned(int requests) => _abandoned.Add(requests);

    /// <param name="name">Of the handler. Null if the record could not be read.</param>
    internal void Compensated(string? name, bool hasSucceeded) =>
        _compensations.Add(1, new("kepler.compensation", name ?? ObservedCall.OtherMethod), new("kepler.outcome", hasSucceeded ? "undone" : "failed"));

    /// <summary>Reports the steps that have begun from now on.</summary>
    internal void Watch(Compensator compensator)
    {
        meter.CreateObservableUpDownCounter("kepler.compensation.open", () => (long)compensator.Open, "{step}", "Steps that are neither done nor undone");
        meter.CreateObservableGauge("kepler.compensation.oldest_age", () => compensator.OldestAge.TotalSeconds, "s", "How long the oldest of them has been so");
    }

    /// <summary>Reports the state of a client from now on.</summary>
    public void Watch(InstanceTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        meter.CreateObservableUpDownCounter("kepler.client.pending_calls", () => (long)table.PendingCalls, "{call}", "Calls that wait for a reply");
        meter.CreateObservableUpDownCounter(
            "kepler.client.instances",
            () => table.Known.SelectMany(service => (Measurement<long>[])
            [
                new(service.Connected, new("kepler.service", $"{service.Key}"), new("kepler.state", "connected")),
                new(service.All - service.Connected, new("kepler.service", $"{service.Key}"), new("kepler.state", "disconnected")),
            ]),
            "{instance}",
            "Instances that the registry knows");
    }

    /// <summary>Reports the state of a server from now on.</summary>
    public void Watch(RequestServer server, ServiceExports services)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(services);
        var admission = server.Admission;
        meter.CreateObservableUpDownCounter("kepler.server.connections", () => (long)server.Connections, "{connection}", "Open connections");
        meter.CreateObservableUpDownCounter("kepler.server.requests", () => (long)admission.Requests, "{request}", "Requests that are not finished");
        meter.CreateObservableUpDownCounter("kepler.server.request_bytes", () => admission.RequestBytes, "By", "The size of those requests");
        meter.CreateObservableUpDownCounter("kepler.server.reply_bytes", () => admission.ReplyBytes, "By", "The size of large results that wait to be sent");
        meter.CreateObservableUpDownCounter(
            "kepler.server.waiting_calls",
            () => services.All.Where(export => export.Limit is not null).Select(export => new Measurement<long>(export.Limit!.Waiting, new KeyValuePair<string, object?>("kepler.service", $"{export.Key}"))),
            "{call}",
            "Calls that wait for their turn in the queue of a service");
    }

    private static Activity? Start(string? method, ActivityKind kind, ActivityContext parent) => Source.HasListeners()
        ? Source.StartActivity(method ?? ObservedCall.System, kind, parent, [new(ObservedCall.SystemName, ObservedCall.System), new(ObservedCall.Method, method ?? ObservedCall.OtherMethod)])
        : null;
}
