namespace Kepler.Transport;

/// <summary>Port: accepts channels. Exists once its address is taken.</summary>
public interface IChannelListener : IAsyncDisposable
{
    /// <summary>The port that was taken, which can differ from the one that was asked for.</summary>
    int Port { get; }

    /// <summary>The next channel, or null once the listener is disposed. Not to be called concurrently.</summary>
    /// <exception cref="IOException">Nothing can be accepted now, for example because too many files are open. Try again later.</exception>
    ValueTask<IChannel?> AcceptAsync(CancellationToken cancellationToken = default);
}

/// <summary>Port: takes the address that this node serves on.</summary>
public interface IChannelListenerFactory
{
    /// <exception cref="IOException">No configured address is free.</exception>
    IChannelListener Listen();
}
