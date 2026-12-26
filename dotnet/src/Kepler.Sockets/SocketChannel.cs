using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net.Sockets;
using Kepler.Transport;

namespace Kepler.Sockets;

/// <summary>
/// Frames on a TCP connection: four bytes of length, one of serial, then the payload. The length counts the serial.
/// See docs/dotnet-port/wire-contract.md § Frame.
/// </summary>
internal sealed class SocketChannel : IChannel
{
    private const int LengthSize = 4;
    private const int SerialSize = 1;

    private const int ReadSize = 64 * 1024;

    private const int SegmentSize = 64 * 1024;

    // Find a peer that has vanished without closing the connection after about a minute
    private const int KeepAliveIdleSeconds = 30;
    private const int KeepAliveIntervalSeconds = 10;
    private const int KeepAliveProbes = 3;

    // Linux sends no probes while data is unacknowledged, and would send that again for about 15 minutes. Windows gives up sooner
    private const int LinuxTcp = 6;
    private const int LinuxTcpUserTimeout = 18;
    private const int UnacknowledgedMilliseconds = (KeepAliveIdleSeconds + (KeepAliveProbes * KeepAliveIntervalSeconds)) * 1000;

    private readonly Socket _socket;
    private readonly SocketOptions _options;
    private readonly ReceiveBudget? _budget;
    private readonly PipeReader _input;
    private readonly Pipe _output;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _pump;
    private long _held;

    /// <param name="socket">Connected. Belongs to the channel from now on.</param>
    /// <param name="budget">For incomplete frames. Null for no limit but that of a frame.</param>
    public SocketChannel(Socket socket, SocketOptions options, ReceiveBudget? budget = null)
    {
        _budget = budget;
        _socket = socket;
        _options = options;
        _output = new Pipe(new PipeOptions(pauseWriterThreshold: options.MaxUnsent, resumeWriterThreshold: options.MaxUnsent / 2, minimumSegmentSize: SegmentSize, useSynchronizationContext: false));
        socket.NoDelay = true;
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveIdleSeconds);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveIntervalSeconds);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, KeepAliveProbes);
        if (OperatingSystem.IsLinux())
        {
            socket.SetRawSocketOption(LinuxTcp, LinuxTcpUserTimeout, BitConverter.GetBytes(UnacknowledgedMilliseconds));
        }

        Peer = $"{socket.RemoteEndPoint}";
        _input = PipeReader.Create(new NetworkStream(socket, ownsSocket: false), new StreamPipeReaderOptions(bufferSize: ReadSize));
        _pump = Task.Run(PumpAsync);
    }

    public string Peer { get; }

    public int MaxPayload => _options.MaxFrame - SerialSize;

    public async ValueTask SendAsync(Frame frame, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frame.Payload.Length, MaxPayload);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_sending.Wait(0, CancellationToken.None))
        {
            await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
        }

        ValueTask<FlushResult> flush;
        try
        {
            ThrowIfClosing();

            Write(frame);
            flush = _output.Writer.FlushAsync(CancellationToken.None);
        }
        catch
        {
            _sending.Release();
            throw;
        }

        if (flush.IsCompletedSuccessfully)
        {
            _sending.Release();
            return;
        }

        // The frame is on its way. Only the wait for room can be cancelled, and the next sender must not start before there is some
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
        try
        {
            await ReleaseAfterAsync(flush).WaitAsync(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Closing. The frame was taken over all the same
            // This runs within the cancellation, and the sender's own code must not
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
    }

    public async ValueTask<Frame?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? late = null;
        try
        {
            while (true)
            {
                var read = await _input.ReadAsync(late?.Token ?? cancellationToken).ConfigureAwait(false);
                var buffer = read.Buffer;
                if (TryTakeFrame(ref buffer, out var frame))
                {
                    _input.AdvanceTo(buffer.Start);
                    Hold(0);
                    return frame;
                }

                Hold(buffer.Length);
                if (late is null && _budget is not null && !buffer.IsEmpty)
                {
                    late = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    late.CancelAfter(_budget.FrameTimeout);
                }

                _input.AdvanceTo(buffer.Start, buffer.End);
                if (read.IsCompleted)
                {
                    return buffer.IsEmpty ? null : throw new ConnectionClosedException($"{Peer} closed the connection inside a frame");
                }
            }
        }
        catch (Exception failure) when (failure is IOException or SocketException or ObjectDisposedException)
        {
            Hold(0);
            throw new ConnectionClosedException($"The connection to {Peer} broke: {failure.Message}", failure);
        }
        catch (OperationCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            Hold(0);
            throw new ConnectionClosedException($"{Peer} did not finish a frame within {_budget!.FrameTimeout}", failure);
        }
        catch (ConnectionClosedException)
        {
            Hold(0);
            throw;
        }
        finally
        {
            late?.Dispose();
        }
    }

    /// <summary>Counts what has arrived of an incomplete frame, and not what the peer has announced.</summary>
    private void Hold(long bytes)
    {
        if (_budget is null || bytes == _held)
        {
            return;
        }

        var fits = _budget.Change(bytes - _held);
        _held = bytes;
        if (!fits && bytes > 0)
        {
            throw new ConnectionClosedException($"Closed the connection to {Peer}, because incomplete requests take up more than {_budget.Limit} bytes");
        }
    }

    /// <summary>Writes what is still waiting, unless the peer does not take it in time.</summary>
    public async ValueTask DisposeAsync()
    {
        var limit = Task.Delay(_options.CloseTimeout);
        await _closing.CancelAsync().ConfigureAwait(false);
        var idle = await _sending.WaitAsync(_options.CloseTimeout).ConfigureAwait(false);
        await _output.Writer.CompleteAsync().ConfigureAwait(false);
        if (idle)
        {
            // Whoever else wants to send learns that it is too late
            _sending.Release();
        }

        await Task.WhenAny(_pump, limit).ConfigureAwait(false);
        _socket.Dispose();
        await _pump.ConfigureAwait(false);
    }

    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
        try
        {
            await _sending.WaitAsync(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ThrowIfClosing();
            throw;
        }
    }

    private void ThrowIfClosing()
    {
        if (_closing.IsCancellationRequested)
        {
            throw new ConnectionClosedException($"The connection to {Peer} is closed");
        }
    }

    private async Task ReleaseAfterAsync(ValueTask<FlushResult> flush)
    {
        try
        {
            await flush.ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    private void Write(Frame frame)
    {
        var head = _output.Writer.GetSpan(LengthSize + SerialSize);
        BinaryPrimitives.WriteInt32BigEndian(head, SerialSize + frame.Payload.Length);
        head[LengthSize] = frame.Serial;
        _output.Writer.Advance(LengthSize + SerialSize);
        _output.Writer.Write(frame.Payload.Span);
    }

    private bool TryTakeFrame(ref ReadOnlySequence<byte> buffer, out Frame frame)
    {
        frame = default;
        var reader = new SequenceReader<byte>(buffer);
        if (!reader.TryReadBigEndian(out int length))
        {
            return false;
        }

        // Checked before anything is stored: the peer chooses the number
        if (length < SerialSize || length > _options.MaxFrame)
        {
            throw new ConnectionClosedException($"{Peer} announced a frame of {length} bytes, and {_options.MaxFrame} are allowed");
        }

        if (reader.Remaining < length)
        {
            return false;
        }

        reader.TryRead(out var serial);
        var payload = buffer.Slice(reader.Position, length - SerialSize);
        frame = new Frame(serial, payload.ToArray());
        buffer = buffer.Slice(payload.End);
        return true;
    }

    /// <summary>Writes to the socket whatever has been handed over, several frames at once if there are several.</summary>
    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                var read = await _output.Reader.ReadAsync().ConfigureAwait(false);
                foreach (var segment in read.Buffer)
                {
                    for (var rest = segment; rest.Length > 0;)
                    {
                        rest = rest[await _socket.SendAsync(rest).ConfigureAwait(false)..];
                    }
                }

                _output.Reader.AdvanceTo(read.Buffer.End);
                if (read.IsCompleted)
                {
                    _socket.Shutdown(SocketShutdown.Send);
                    break;
                }
            }
        }
        catch (Exception failure) when (failure is SocketException or ObjectDisposedException)
        {
            // The receiving side reports it
            await _closing.CancelAsync().ConfigureAwait(false);
            _socket.Dispose();
        }
        finally
        {
            await _output.Reader.CompleteAsync().ConfigureAwait(false);
        }
    }
}
