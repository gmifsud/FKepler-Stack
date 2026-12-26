namespace Kepler.Calls;

/// <summary>Why a call failed. See docs/dotnet-port/spec.md § Failure model.</summary>
public enum FailureCode
{
    /// <summary>A Java node reported a failure. It sends no code, so nothing is known about what ran.</summary>
    Unknown,
    Unavailable,
    ResourceExhausted,
    DeadlineExceeded,
    Cancelled,
    Unauthenticated,
    PermissionDenied,
    NotFound,
    InvalidArgument,
    ConnectionLost,
    Internal,
}

/// <summary>The form in which codes travel, which must never change.</summary>
public static class FailureCodes
{
    private static readonly Dictionary<FailureCode, string> Names = new()
    {
        [FailureCode.Unavailable] = "UNAVAILABLE",
        [FailureCode.ResourceExhausted] = "RESOURCE_EXHAUSTED",
        [FailureCode.DeadlineExceeded] = "DEADLINE_EXCEEDED",
        [FailureCode.Cancelled] = "CANCELLED",
        [FailureCode.Unauthenticated] = "UNAUTHENTICATED",
        [FailureCode.PermissionDenied] = "PERMISSION_DENIED",
        [FailureCode.NotFound] = "NOT_FOUND",
        [FailureCode.InvalidArgument] = "INVALID_ARGUMENT",
        [FailureCode.ConnectionLost] = "CONNECTION_LOST",
        [FailureCode.Internal] = "INTERNAL",
    };

    private static readonly Dictionary<string, FailureCode> Values = Names.ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);

    /// <summary>Null for <see cref="FailureCode.Unknown"/>, which is not sent.</summary>
    public static string? ToWire(this FailureCode code) => Names.GetValueOrDefault(code);

    /// <summary>A code of a later version is unknown here.</summary>
    public static FailureCode FromWire(string? name) => name is null ? FailureCode.Unknown : Values.GetValueOrDefault(name);

    /// <summary>Whether the code proves that the operation did not run, so that anyone can repeat the call.</summary>
    public static bool ProvesNothingRan(this FailureCode code) => code is FailureCode.Unavailable or FailureCode.ResourceExhausted;

    /// <summary>Whether the operation may have run, and another instance may still answer.</summary>
    public static bool LeavesItOpen(this FailureCode code) => code is FailureCode.ConnectionLost or FailureCode.DeadlineExceeded;
}

/// <summary>A call failed, and not with an exception that its operation declares.</summary>
public sealed class KeplerException : Exception
{
    public KeplerException(FailureCode code, string? message, Exception? inner = null)
        : base(message ?? code.ToWire(), inner) => Code = code;

    public FailureCode Code { get; }

    /// <summary>The Java exception that the provider sent. Null if the failure arose on this side.</summary>
    public string? RemoteType { get; init; }

    /// <summary>Whether another attempt would fail in the same way, whatever the code says.</summary>
    internal bool IsFinal { get; init; }

    /// <summary>What a service of this node threw. For telemetry only: its caller must learn no more than one from elsewhere.</summary>
    internal Exception? Withheld { get; init; }
}
