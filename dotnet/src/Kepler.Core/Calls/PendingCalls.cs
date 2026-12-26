using System.Buffers.Binary;
using System.Collections.Concurrent;
using Kepler.Transport;

namespace Kepler.Calls;

/// <summary>
/// The calls on one channel that wait for a reply: a partial function from correlation to waiter. A waiter completes once,
/// with whatever happens first. Everything later is ignored.
/// </summary>
internal sealed class PendingCalls
{
    private const int CorrelationSize = 4;

    private readonly ConcurrentDictionary<int, TaskCompletionSource<Frame>> _waiting = new();
    private int _last;
    private volatile Exception? _closed;
    private volatile TaskCompletionSource? _drained;

    public int Count => _waiting.Count;

    /// <exception cref="ConnectionClosedException">The channel has ended.</exception>
    public Waiter Register()
    {
        var id = Interlocked.Increment(ref _last);
        var correlation = new byte[CorrelationSize];
        BinaryPrimitives.WriteInt32BigEndian(correlation, id);
        // The reply arrives on the receive loop, which must go on at once
        var source = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = source;
        // Checked after adding, so that either this or Close sees the other
        if (_closed is { } reason)
        {
            Remove(id);
            throw new ConnectionClosedException("The connection has ended", reason);
        }

        return new Waiter(this, id, correlation, source.Task);
    }

    /// <returns>False if nobody waits for it, such as after a timeout.</returns>
    public bool Complete(ReadOnlySpan<byte> correlation, Frame reply) =>
        correlation.Length == CorrelationSize
        && Remove(BinaryPrimitives.ReadInt32BigEndian(correlation)) is { } source
        && source.TrySetResult(reply);

    /// <summary>Takes no more calls, and completes once none waits any more.</summary>
    public Task DrainAsync()
    {
        _closed ??= new ConnectionClosedException("The instance is no longer in use");
        _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Without it, the table could be read before the signal can be seen, and the last call end in between
        Interlocked.MemoryBarrier();
        return _waiting.IsEmpty ? Task.CompletedTask : _drained.Task;
    }

    /// <summary>Fails every call that waits, and every one to come.</summary>
    public void Close(Exception reason)
    {
        _closed ??= reason;
        foreach (var id in _waiting.Keys)
        {
            if (Remove(id) is { } source)
            {
                source.TrySetException(new KeplerException(FailureCode.ConnectionLost, "The connection ended before the reply", reason));
                // The caller may have stopped waiting
                _ = source.Task.Exception;
            }
        }
    }

    private TaskCompletionSource<Frame>? Remove(int id)
    {
        _waiting.TryRemove(id, out var source);
        if (_drained is { } drained && _waiting.IsEmpty)
        {
            drained.TrySetResult();
        }

        return source;
    }

    /// <summary>A call's place in the table. Dispose it when the call is over.</summary>
    public sealed class Waiter(PendingCalls calls, int id, byte[] correlation, Task<Frame> reply) : IDisposable
    {
        public ReadOnlyMemory<byte> Correlation => correlation;

        public Task<Frame> Reply => reply;

        public void Dispose() => calls.Remove(id);
    }
}
