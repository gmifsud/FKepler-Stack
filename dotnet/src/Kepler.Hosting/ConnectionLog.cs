using Kepler.Registry;
using Kepler.Routing;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>Writes to the log what happens to the connections of this node.</summary>
internal sealed partial class ConnectionLog(ILogger<ConnectionLog> logger) : IConnectionObserver
{
    public void Connected(InstanceId instance) => LogConnected(instance.Host, instance.Port);

    public void Lost(InstanceId instance, Exception failure) => LogLost(instance.Host, instance.Port, failure);

    [LoggerMessage(1, LogLevel.Information, "Connected to {Host}:{Port} again")]
    private partial void LogConnected(string host, int port);

    [LoggerMessage(2, LogLevel.Warning, "No connection to {Host}:{Port}. Trying again until the registry drops it")]
    private partial void LogLost(string host, int port, Exception failure);
}
