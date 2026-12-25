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

    [LoggerMessage(15, LogLevel.Warning, "{Count} pushes to {Path} were overwritten before this node could read them, and have changed nothing")]
    private static partial void LogOverwritten(ILogger logger, int count, string path);

    [LoggerMessage(16, LogLevel.Warning, "Somebody has written to {Path}, and it changes nothing. Pushes need '{Key}', because anyone could send them otherwise")]
    private static partial void LogOpenToAll(ILogger logger, string path, string key);

    [LoggerMessage(17, LogLevel.Warning, "What somebody has written to {Path} changes nothing, because it is not a map from texts to texts")]
    private static partial void LogUnreadable(ILogger logger, Exception failure, string path);

    [LoggerMessage(19, LogLevel.Warning, "A push to {Path} may have been overwritten before this node could read it. The connection was lost at the time, so this node cannot know")]
    private static partial void LogPerhapsOverwritten(ILogger logger, string path);

    [LoggerMessage(20, LogLevel.Warning, "A push to {Path} changes nothing, because {Size} bytes are too large together with what is there already")]
    private static partial void LogPushTooLarge(ILogger logger, int size, string path);

    [LoggerMessage(18, LogLevel.Error, "A push to {Path} has failed")]
    private static partial void LogPushFailed(ILogger logger, Exception failure, string path);

    [LoggerMessage(13, LogLevel.Warning, "{Path} could not be written. Nobody needs it to call a service")]
    private static partial void LogNotShown(ILogger logger, Exception failure, string path);
}
