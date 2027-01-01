using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Runtime.ExceptionServices;
using Kepler.Calls;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Transport;

namespace Kepler.Routing;

/// <summary>A channel in use, and the calls that wait on it.</summary>
internal sealed record Link(IChannel Channel, PendingCalls Pending);

/// <summary>
/// The connection to one instance. Connects again for as long as the instance is wanted, and fails the waiting calls as soon
/// as a channel ends.
/// </summary>
internal sealed class InstanceConnection : IAsyncDisposable
{
    private readonly InstanceId _instance;
    private readonly ConnectionSettings _settings;
    private readonly Action _changed;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _retiring = new();
    private readonly Task _loop;
    private volatile Link? _link;
    private volatile Exception? _failure;

    /// <param name="changed">Called when <see cref="Link"/> has changed.</param>
    public InstanceConnection(InstanceId instance, ConnectionSettings settings, Action changed)
    {
        _instance = instance;
        _settings = settings;
        _changed = changed;
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Null while there is no connection.</summary>
    public Link? Link => _link;

    /// <summary>What is known about each service of the instance. Survives a lost connection, and ends with the instance.</summary>
    public ConcurrentDictionary<ServiceKey, Breaker> Breakers { get; } = new();

    /// <summary>Why there was no connection most recently.</summary>
    public Exception? Failure => _failure;

    /// <summary>The instance has left the registry. Calls on their way still get their replies, and then the connection ends.</summary>
    public async Task RetireAsync()
    {
        await _retiring.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
    }

    /// <summary>Ends the connection now. The calls on their way fail.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await RetireAsync().ConfigureAwait(false);
    }

    private async Task RunAsync()
    {
        var failures = 0;
        var reported = false;
        while (true)
        {
            var used = TimeSpan.Zero;
            Exception failure;
            try
            {
                var channel = await ConnectAsync().ConfigureAwait(false);
                var started = _settings.Time.GetTimestamp();
                var use = UseAsync(channel);
                if (reported && await LastsAsync(use).ConfigureAwait(false))
                {
                    reported = false;
                    _settings.Tell(observer => observer.Connected(_instance));
                }

                failure = await use.ConfigureAwait(false);
                used = _settings.Time.GetElapsedTime(started);
            }
#pragma warning disable CA1031 // Whatever it is, giving up would lose the instance for good
            catch (Exception unexpected)
#pragma warning restore CA1031
            {
                failure = unexpected;
            }

            if (_retiring.IsCancellationRequested || _stopping.IsCancellationRequested)
            {
                return;
            }

            // A provider that accepts and hangs up at once is no better than one that refuses
            failures = used > _settings.Reconnect.Longest ? 1 : failures + 1;
            _failure = failure;
            if (!reported)
            {
                reported = true;
                _settings.Tell(observer => observer.Lost(_instance, failure));
            }

            try
            {
                await Task.Delay(_settings.Reconnect.After(failures, _settings.Random), _settings.Time, _retiring.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<IChannel> ConnectAsync()
    {
        try
        {
            return await _settings.Channels.ConnectAsync(_instance.Host, _instance.Port, _retiring.Token).ConfigureAwait(false);
        }
        catch (ConnectionClosedException failure) when (_instance.Host.Equals(_settings.OwnHost, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                // It may listen on loopback only. Second, because it may also listen on its published address only
                return await _settings.Channels.ConnectAsync("localhost", _instance.Port, _retiring.Token).ConfigureAwait(false);
            }
            catch (ConnectionClosedException)
            {
                // The address that an operator can look up
                ExceptionDispatchInfo.Throw(failure);
                throw;
            }
        }
    }

    /// <summary>Whether a new connection is still there after the longest pause between two attempts.</summary>
    private async Task<bool> LastsAsync(Task use)
    {
        try
        {
            await use.WaitAsync(_settings.Reconnect.Longest, _settings.Time).ConfigureAwait(false);
            return false;
        }
        catch (TimeoutException)
        {
            return true;
        }
    }

    /// <summary>Receives replies until the channel ends.</summary>
    /// <returns>Why it ended.</returns>
    private async Task<Exception> UseAsync(IChannel channel)
    {
        var pending = new PendingCalls();
        Exception reason = new ConnectionClosedException($"{channel.Peer} closed the connection");
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        _link = new Link(channel, pending);
        _changed();
        using var retired = _retiring.Token.Register(() => _ = EndWhenDrainedAsync(pending, ending));
        try
        {
            while (await channel.ReceiveAsync(ending.Token).ConfigureAwait(false) is { } frame)
            {
                var head = _settings.Codec(frame.Serial).ScanReply(frame.Payload);
                pending.Complete(head.Correlation.Span, frame);
            }
        }
#pragma warning disable CA1031 // The caller reports it
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // A reply that names no call leaves one waiting, and there is no telling which
            reason = failure;
        }

        _link = null;
        _changed();
        pending.Close(reason);
        await channel.DisposeAsync().ConfigureAwait(false);
        return reason;
    }

    private static async Task EndWhenDrainedAsync(PendingCalls pending, CancellationTokenSource ending)
    {
        // Refuses new calls, too: one may have chosen this connection just before the instance left
        await pending.DrainAsync().ConfigureAwait(false);
        try
        {
            await ending.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // It ended by itself
        }
    }
}

/// <summary>What every connection of a node has in common.</summary>
/// <param name="Codec">Finds the format of a frame, or throws <see cref="PayloadException"/>.</param>
public sealed record ConnectionSettings(IChannelFactory Channels, Func<byte, IPayloadCodec> Codec, Backoff Reconnect, TimeProvider Time, Random Random, IConnectionObserver Observer)
{
    /// <summary>Hosts that no connection may go to. Their instances do not exist for this node.</summary>
    public IReadOnlySet<string> Blocked { get; init; } = FrozenSet<string>.Empty;

    /// <summary>What this node publishes, or would. An instance with the same host is on this machine, so it is also tried at localhost. Null for never.</summary>
    public string? OwnHost { get; init; }

    internal void Tell(Action<IConnectionObserver> what)
    {
        try
        {
            what(Observer);
        }
#pragma warning disable CA1031 // The observer is where failures are reported, so there is nobody left to tell. The calls matter more
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
