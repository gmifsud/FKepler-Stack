using Kepler.Contracts;
using Kepler.Telemetry;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>Writes to the log what gets lost because a contract does not have it, and counts it.</summary>
internal sealed partial class ContractLog(ILogger<ContractLog> logger, NodeTelemetry telemetry) : IContractObserver
{
    public void Mismatched(ContractMismatch mismatch)
    {
        telemetry.Mismatched(mismatch);
        switch (mismatch.Kind)
        {
            case MismatchKind.UnknownField:
                LogUnknownField(mismatch.Type.JavaName, mismatch.Name, mismatch.Type.Type);
                break;
            case MismatchKind.MissingField:
                LogMissingField(mismatch.Type.JavaName, mismatch.Name, mismatch.Type.Type);
                break;
            default:
                LogUnknownClass(mismatch.Name, mismatch.Type.Type);
                break;
        }
    }

    public void TooManyMismatches() => LogTooMany(ContractDrift.MaxMismatches);

    [LoggerMessage(1, LogLevel.Warning, "A provider has sent {JavaType} with the field {Field}, which {Type} does not have. What is in it is lost")]
    private partial void LogUnknownField(string javaType, string field, Type type);

    [LoggerMessage(2, LogLevel.Warning, "What a provider has sent as {JavaType} lacks the field {Field}, which {Type} has. It keeps its default")]
    private partial void LogMissingField(string javaType, string field, Type type);

    [LoggerMessage(3, LogLevel.Warning, "A provider has sent the class {JavaType}, which is not registered. It is read as {Type}, and what else it has is lost")]
    private partial void LogUnknownClass(string javaType, Type type);

    [LoggerMessage(4, LogLevel.Warning, "More than {Count} differences between contracts and providers. No further ones are reported")]
    private partial void LogTooMany(int count);
}
