using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Registry;

namespace Kepler.Telemetry;

/// <summary>One call while it is observed, on either side. Records its duration, and ends its activity, when it is disposed.</summary>
/// <param name="method">Null for one that this node does not know. A peer must not be able to create any number of time series.</param>
/// <param name="activity">Null if no trace is recorded.</param>
internal sealed class ObservedCall(Histogram<double> duration, TimeProvider time, string? method, Activity? activity) : IDisposable
{
    internal const string SystemName = "rpc.system.name";
    internal const string System = "kepler";
    internal const string Method = "rpc.method";
    internal const string OtherMethod = "_OTHER";
    internal const string ErrorType = "error.type";
    private const string OriginalMethod = "rpc.method_original";
    private const string StatusCode = "rpc.status_code";
    private const string ServerAddress = "server.address";
    private const string ServerPort = "server.port";
    private const string LegacyTrace = "kepler.trace";
    private const string ExpectedFailure = "kepler.expected_failure";
    private const string Unknown = "UNKNOWN";
    private const string Retry = "retry";

    private readonly long _started = time.GetTimestamp();
    private InstanceId? _instance;
    private string? _code;
    private string? _error;
    private string? _expected;

    public static string NameOf(FailureCode code) => code.ToWire() ?? Unknown;

    /// <summary>Notes the name of an operation that this node does not know.</summary>
    public void Asks(ServiceKey service, string operation) => activity?.SetTag(OriginalMethod, PeerText.Shown($"{service.Name}/{operation}"));

    /// <summary>Notes the trace ID of a Java node, if this trace has another.</summary>
    public void ComesFrom(IReadOnlyDictionary<string, string?> headers)
    {
        if (activity is not null && headers.GetValueOrDefault(TraceHeaders.Trace) is { Length: > 0 } trace && trace != activity.TraceId.ToHexString())
        {
            activity.SetTag(LegacyTrace, PeerText.Shown(trace));
        }
    }

    /// <summary>The call goes to this instance now.</summary>
    public void GoesTo(InstanceId instance) => _instance = instance;

    /// <summary>The attempt has failed, and there will be another.</summary>
    public void Repeats(FailureCode code) => activity?.AddEvent(new ActivityEvent(Retry, tags: new ActivityTagsCollection
    {
        [ErrorType] = NameOf(code),
        [ServerAddress] = _instance?.Host,
        [ServerPort] = _instance?.Port,
    }));

    public void Fail(FailureCode code) => _code = _error = NameOf(code);

    /// <summary>The last failure counts.</summary>
    /// <param name="operation">Knows which failures are expected. They do not count as errors.</param>
    /// <param name="code">What the caller learns instead of the exception. Null if it gets the exception itself.</param>
    public void Fail(Exception failure, Operation operation, FailureCode? code = null)
    {
        code ??= (failure as KeplerException)?.Code ?? (failure is OperationCanceledException ? FailureCode.Cancelled : null);
        _code = code is { } known ? NameOf(known) : null;
        var type = failure.GetType().FullName;
        _expected = operation.Expects(failure) ? type : null;
        _error = _expected is null ? _code ?? type : null;
    }

    public void Dispose()
    {
        var tags = new TagList { { SystemName, System }, { Method, method ?? OtherMethod } };
        Add(ServerAddress, _instance?.Host);
        Add(ServerPort, _instance?.Port);
        Add(StatusCode, _code);
        Add(ErrorType, _error);
        Add(ExpectedFailure, _expected);
        // While the activity is current, so that a measurement can refer to it
        duration.Record(time.GetElapsedTime(_started).TotalSeconds, tags);
        if (_error is not null)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
        }

        activity?.Dispose();

        void Add(string name, object? value)
        {
            if (value is not null)
            {
                tags.Add(name, value);
                activity?.SetTag(name, value);
            }
        }
    }
}
