using Microsoft.Extensions.Logging;
using org.apache.zookeeper;

namespace Kepler.ZooKeeper;

public sealed partial class ZooKeeperRegistry
{
    [LoggerMessage(1, LogLevel.Warning, "The registry could not be updated. Trying again in {Delay}")]
    private static partial void LogFailure(ILogger logger, Exception failure, TimeSpan delay);

    [LoggerMessage(2, LogLevel.Warning, "The ZooKeeper session is lost. Starting another and publishing everything again")]
    private static partial void LogLost(ILogger logger);

    [LoggerMessage(3, LogLevel.Information, "ZooKeeper connection: {State}")]
    private static partial void LogConnection(ILogger logger, Watcher.Event.KeeperState state);

    [LoggerMessage(4, LogLevel.Information, "Published {Path}")]
    private static partial void LogPublished(ILogger logger, string path);

    [LoggerMessage(5, LogLevel.Information, "Withdrew {Path}")]
    private static partial void LogWithdrawn(ILogger logger, string path);

    [LoggerMessage(6, LogLevel.Warning, "Skipped the node {Path}: {Problem}")]
    private static partial void LogInvalidNode(ILogger logger, string path, string problem);

    [LoggerMessage(7, LogLevel.Error, "The observer of {Service} failed")]
    private static partial void LogObserverFailure(ILogger logger, Exception failure, ServiceKey service);

    [LoggerMessage(8, LogLevel.Warning, "Anyone who reaches ZooKeeper can change what this node publishes, because '{Key}' is on and there is no credential")]
    private static partial void LogOpenAcl(ILogger logger, string key);

    [LoggerMessage(9, LogLevel.Warning, "Anyone who reaches ZooKeeper can add and remove nodes below the parents that this node creates, as Java nodes need to. Once there are none, set '{Key}'")]
    private static partial void LogOpenParents(ILogger logger, string key);

    [LoggerMessage(10, LogLevel.Warning, "Anyone who reaches ZooKeeper can read the connect token of {Service}, because '{Key}' is on")]
    private static partial void LogPublishedToken(ILogger logger, ServiceKey service, string key);

    [LoggerMessage(11, LogLevel.Information, "This node does not show what it is and how it is configured. That needs a credential in '{Key}'")]
    private static partial void LogNothingShown(ILogger logger, string key);

    [LoggerMessage(12, LogLevel.Warning, "{Path} belongs to another session. If this node has just restarted, it is its own, and will be replaced once that session has expired")]
    private static partial void LogTaken(ILogger logger, string path);

    [LoggerMessage(14, LogLevel.Warning, "{Path} is not from a Kepler node, because it is permanent. Whoever reads it is misled until somebody deletes it")]
    private static partial void LogPermanent(ILogger logger, string path);

    [LoggerMessage(13, LogLevel.Warning, "{Path} could not be written. Nobody needs it to call a service")]
    private static partial void LogNotShown(ILogger logger, Exception failure, string path);
}
