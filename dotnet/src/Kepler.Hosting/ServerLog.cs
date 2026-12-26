using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Serving;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>Writes to the log what goes wrong while this node serves. Never writes headers or arguments: they can hold secrets.</summary>
internal sealed partial class ServerLog(ILogger<ServerLog> logger) : IServerObserver
{
    public void OperationFailed(Operation operation, Exception failure)
    {
        if (operation.Expects(failure))
        {
            LogExpectedFailure($"{operation}", failure);
        }
        else
        {
            LogOperationFailed($"{operation}", failure);
        }
    }

    public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause)
    {
        var operation = PeerText.Shown($"{request.Service}.{request.Operation}");
        if (cause is null)
        {
            LogRequestRefused(peer, operation, code, reason);
        }
        else
        {
            LogRequestUnreadable(peer, operation, code, cause);
        }
    }

    public void RequestLost(string peer, PayloadException failure) => LogRequestLost(peer, failure);

    public void ConnectionRefused(string peer, string reason) => LogConnectionRefused(peer, reason);

    public void ConnectionFailed(string peer, Exception failure) => LogConnectionFailed(peer, failure);

    public void AcceptFailed(Exception failure) => LogAcceptFailed(failure);

    public void CancellationFailed(Exception failure) => LogCancellationFailed(failure);

    public void CallsAbandoned(int count) => LogCallsAbandoned(count);

    [LoggerMessage(1, LogLevel.Error, "{Operation} failed. The caller learns only that")]
    private partial void LogOperationFailed(string operation, Exception failure);

    [LoggerMessage(2, LogLevel.Information, "Refused {Operation} from {Peer} with {Code}: {Reason}")]
    private partial void LogRequestRefused(string peer, string operation, FailureCode code, string reason);

    [LoggerMessage(3, LogLevel.Warning, "Dropped a request from {Peer} that cannot be read. The caller waits for its timeout")]
    private partial void LogRequestLost(string peer, Exception failure);

    [LoggerMessage(4, LogLevel.Warning, "Refused a connection from {Peer}: {Reason}")]
    private partial void LogConnectionRefused(string peer, string reason);

    [LoggerMessage(5, LogLevel.Warning, "Closed the connection from {Peer}")]
    private partial void LogConnectionFailed(string peer, Exception failure);

    [LoggerMessage(6, LogLevel.Warning, "Cancelled {Count} calls that did not finish before the node had to stop")]
    private partial void LogCallsAbandoned(int count);

    [LoggerMessage(7, LogLevel.Warning, "Refused {Operation} from {Peer} with {Code}")]
    private partial void LogRequestUnreadable(string peer, string operation, FailureCode code, Exception cause);

    [LoggerMessage(8, LogLevel.Error, "Cannot accept connections. Trying again until it works")]
    private partial void LogAcceptFailed(Exception failure);

    [LoggerMessage(10, LogLevel.Debug, "{Operation} failed as expected. The caller learns only that it failed")]
    private partial void LogExpectedFailure(string operation, Exception failure);

    [LoggerMessage(9, LogLevel.Warning, "A service failed to react to the end of a call")]
    private partial void LogCancellationFailed(Exception failure);
}
