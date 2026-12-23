using Kepler.Registry;
using Kepler.Routing;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>Writes to the log what happens to the connections of this node.</summary>
internal sealed partial class ConnectionLog(ILogger<ConnectionLog> logger) : IConnectionObserver
{
    public void Connected(InstanceId instance) => LogConnected(instance.Host, instance.Port);

    public void Lost(InstanceId instance, Exception failure) => LogLost(instance.Host, instance.Port, failure);

    public void Suspended(ServiceKey service, InstanceId instance) => LogSuspended(instance.Host, instance.Port, service);

    public void Resumed(ServiceKey service, InstanceId instance) => LogResumed(instance.Host, instance.Port, service);

    [LoggerMessage(1, LogLevel.Information, "Connected to {Host}:{Port} again")]
    private partial void LogConnected(string host, int port);

    [LoggerMessage(2, LogLevel.Warning, "No connection to {Host}:{Port}. Trying again until the registry drops it")]
    private partial void LogLost(string host, int port, Exception failure);

    [LoggerMessage(3, LogLevel.Warning, "{Host}:{Port} does not answer calls to {Service}. It gets none for now, except for single trials")]
    private partial void LogSuspended(string host, int port, ServiceKey service);

    [LoggerMessage(4, LogLevel.Information, "{Host}:{Port} answers calls to {Service} again")]
    private partial void LogResumed(string host, int port, ServiceKey service);
}
