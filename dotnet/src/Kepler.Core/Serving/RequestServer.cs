using System.Collections.Concurrent;
using Kepler.Calls;
using Kepler.Transport;

namespace Kepler.Serving;

/// <summary>
/// Serves the channels of a listener. Every request that can be told apart gets exactly one reply, as long as its connection lasts (REL-001).
/// </summary>
/// <param name="refuses">Whether a peer may not connect at all. Null if every one may.</param>
public sealed class RequestServer(IChannelListener listener, RequestDispatcher dispatcher, Admission admission, IServerObserver observer, Func<string, bool>? refuses = null) : IAsyncDisposable
{
    /// <summary>After a failure such as too many open files, which only time can repair.</summary>
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMilliseconds(100);

    private readonly GuardedObserver _observer = new(observer);
    private readonly ConcurrentDictionary<IChannel, Task> _connections = new();
    private readonly CancellationTokenSource _closing = new();
    private Task _accepting = Task.CompletedTask;

    public int Port => listener.Port;

    public Admission Admission => admission;

    public int Connections => _connections.Count;

    public void Start() => _accepting = Task.Run(AcceptAllAsync);

    /// <summary>Ends every connection. Call <see cref="Admission.DrainAsync"/> first, unless the calls that run do not matter.</summary>
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await listener.DisposeAsync().ConfigureAwait(false);
        await _accepting.ConfigureAwait(false);
        await admission.AbandonAsync().ConfigureAwait(false);
        // A receive loop that waits to send a refusal ends only with its channel
        await Task.WhenAll(_connections.Keys.Select(channel => channel.DisposeAsync().AsTask())).ConfigureAwait(false);
        await Task.WhenAll(_connections.Values).ConfigureAwait(false);
    }

    private async Task AcceptAllAsync()
    {
        for (var isFailing = false; ;)
        {
            try
            {
                if (await listener.AcceptAsync().ConfigureAwait(false) is not { } channel)
                {
                    return;
                }

                isFailing = false;
                Accept(channel);
            }
#pragma warning disable CA1031 // Whatever it is, the node must go on accepting others
            catch (Exception failure)
#pragma warning restore CA1031
            {
                if (_closing.IsCancellationRequested)
                {
                    return;
                }

                if (!isFailing)
                {
                    _observer.AcceptFailed(failure);
                }

                isFailing = true;
                await Task.Delay(PauseAfterFailure).ConfigureAwait(false);
            }
        }
    }

    private void Accept(IChannel channel)
    {
        var limit = admission.Limits.Connections;
        var reason = refuses?.Invoke(channel.Peer) == true ? "A rule refuses its address"
            : _connections.Count >= limit ? $"There are {limit} connections already"
            : null;
        if (reason is not null)
        {
            _observer.ConnectionRefused(channel.Peer, reason);
            _ = channel.DisposeAsync().AsTask();
            return;
        }

        // Added before it starts, so that it cannot be removed first
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connections[channel] = ServeAsync(channel, started.Task);
        started.SetResult();
    }

    private async Task ServeAsync(IChannel channel, Task started)
    {
        await started.ConfigureAwait(false);
        // Whoever has hung up does not want the results any more
        using var ended = new IsolatedCancellation(_observer, admission.Abandoned);
        var caller = admission.Connect(channel.Peer);
        try
        {
            while (await channel.ReceiveAsync(_closing.Token).ConfigureAwait(false) is { } frame)
            {
                await TakeAsync(channel, frame, caller, ended.Token).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // It ends this connection, and must not end the others
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // Closing the channels is how the node stops
            if (!_closing.IsCancellationRequested)
            {
                _observer.ConnectionFailed(channel.Peer, failure);
            }
        }
        finally
        {
            ended.Cancel();
            try
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                admission.Disconnect(caller);
                _connections.TryRemove(channel, out _);
            }
        }
    }

    /// <summary>Starts to answer a request, or refuses it.</summary>
    private async Task TakeAsync(IChannel channel, Frame frame, Callers.Caller caller, CancellationToken ended)
    {
        if (admission.Enter(caller, frame.Payload.Length) is not var (code, reason))
        {
            Answer(channel, frame, caller, ended);
            return;
        }

        try
        {
            // On the receive loop, so that a peer that ignores refusals has to wait for its own replies
            var refusal = await dispatcher.RefuseAsync(frame, channel.Peer, code, reason).ConfigureAwait(false);
            // No limit counts it, and a peer that does not read can make the reply wait
            frame = default;
            await ReplyAsync(channel, refusal).ConfigureAwait(false);
        }
        finally
        {
            admission.LeaveRefused();
        }
    }

    // Never on the receive loop: the service may block. A method of its own, because a lambda would keep the frame of a refused request, too
    private void Answer(IChannel channel, Frame frame, Callers.Caller caller, CancellationToken ended) =>
        _ = Task.Run(() => AnswerAsync(channel, frame, caller, ended), CancellationToken.None);

    private async Task AnswerAsync(IChannel channel, Frame frame, Callers.Caller caller, CancellationToken ended)
    {
        var held = 0;
        try
        {
            await ReplyAsync(channel, await dispatcher.DispatchAsync(frame, channel.Peer, Takes, ended, admission.Abandoned).ConfigureAwait(false)).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Nobody else would hear of it
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // Without a reply, the caller can only learn from the end of the connection that none will come
            _observer.ConnectionFailed(channel.Peer, failure);
            await channel.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            admission.ReleaseReply(caller, held);
            admission.Leave(caller, frame.Payload.Length);
        }

        bool Takes(int bytes) => bytes <= channel.MaxPayload && admission.TryHoldReply(caller, bytes, out held);
    }

    private async Task ReplyAsync(IChannel channel, Frame? reply)
    {
        if (reply is null)
        {
            return;
        }

        try
        {
            var sending = channel.SendAsync(reply.Value);
            await (sending.IsCompleted ? sending : new ValueTask(sending.AsTask().WaitAsync(admission.Limits.SendTimeout))).ConfigureAwait(false);
        }
        catch (ConnectionClosedException)
        {
            // The receive loop reports it
        }
        catch (TimeoutException slow)
        {
            _observer.ConnectionFailed(channel.Peer, slow);
            await channel.DisposeAsync().ConfigureAwait(false);
        }
    }
}
