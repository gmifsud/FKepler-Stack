using System.Diagnostics;
using Kepler.Contracts;
using Kepler.Telemetry;

namespace Kepler.Shop;

/// <summary>
/// Learns from the traces of Kepler which instance has answered each call. That is what any application can see, so the demo needs nothing
/// from Kepler that others do not have.
/// </summary>
internal sealed class CallWatch : IDisposable
{
    private const string Retry = "retry";

    /// <summary>What the demo calls for its own sake. It is not part of the play.</summary>
    private static readonly string[] BehindTheScenes = ["shop.Stage/", "shop.Delivery/haveCouriers", "shop.Payments/taken"];

    private readonly ActivityListener _listener;
    private readonly Journal _journal;

    public CallWatch(Journal journal)
    {
        _journal = journal;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NodeTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = Ended,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    private void Ended(Activity call)
    {
        if (call.Kind != ActivityKind.Client || call.GetTagItem("rpc.method") is not string method || BehindTheScenes.Any(each => method.StartsWith(each, StringComparison.Ordinal)))
        {
            return;
        }

        var service = method.Split('/')[0];
        var began = call.StartTimeUtc;
        foreach (var attempt in call.Events.Where(each => each.Name == Retry))
        {
            var ended = attempt.Timestamp.UtcDateTime;
            // Without an instance, the call was only waiting for one
            if (InstanceOf(attempt.Tags.FirstOrDefault(tag => tag.Key == "server.port").Value) is { } lost)
            {
                _journal.Ended(new CallSeen(lost, service, (ended - began).TotalMilliseconds, Outcome.Repeated));
            }

            began = ended;
        }

        if (InstanceOf(call.GetTagItem("server.port")) is { } instance)
        {
            _journal.Ended(new CallSeen(instance, service, (call.StartTimeUtc + call.Duration - began).TotalMilliseconds, call.GetTagItem("error.type") switch
            {
                null => Outcome.Answered,
                "CANCELLED" => Outcome.Outrun,
                _ => Outcome.Failed,
            }));
        }
    }

    private string? InstanceOf(object? port) => port is int number ? _journal.InstanceAt(number) : null;
}

/// <summary>Hears what gets lost because the contract of the shop and a provider do not agree. It takes the place of Kepler's own, so it does the work of that, too.</summary>
internal sealed partial class MismatchWatch(Journal journal, NodeTelemetry telemetry, ILogger<MismatchWatch> logger) : IContractObserver
{
    public void Mismatched(ContractMismatch mismatch)
    {
        telemetry.Mismatched(mismatch);
        journal.Mismatched(mismatch.Type.JavaName, mismatch.Name);
        LogMismatch(mismatch.Kind, mismatch.Type.JavaName, mismatch.Name);
    }

    public void TooManyMismatches()
    {
        // The contracts of the shop are too small for that
    }

    [LoggerMessage(1, LogLevel.Warning, "The contract does not fit what a provider has sent. {Kind}: {JavaType}, {Name}")]
    private partial void LogMismatch(MismatchKind kind, string javaType, string name);
}
