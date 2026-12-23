using System.Buffers;
using System.Globalization;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Transport;

namespace Kepler.Serving;

/// <summary>Answers one request: checks the caller, finds the operation, creates the arguments, runs it, and writes the reply.</summary>
/// <param name="codec">Finds the format of a frame, or throws <see cref="PayloadException"/>.</param>
public sealed class RequestDispatcher(ServiceExports exports, TypeCatalogue types, Func<byte, IPayloadCodec> codec, IServerObserver observer, TimeProvider time)
{
    internal const string ServiceFailed = "The service failed";
    private const string ResultNotSent = "The result could not be sent";

    private readonly GuardedObserver _observer = new(observer);

    /// <returns>The reply. Null if the request does not say which call it belongs to, so that no reply is possible.</returns>
    /// <param name="takes">Whether there is room for a reply of so many bytes. Asked once at most, for a result or a declared exception.</param>
    /// <param name="ended">Nobody waits for the result any more. One-way calls go on all the same: nobody ever waits for them.</param>
    /// <param name="abandoned">The node cannot wait for any call any longer.</param>
    public async Task<Frame?> DispatchAsync(Frame frame, string peer, Func<int, bool> takes, CancellationToken ended, CancellationToken abandoned)
    {
        if (Scan(frame, peer) is not var (format, request))
        {
            return null;
        }

        var head = request.Head;
        var export = exports.Find(head.Service);
        if (export is null)
        {
            return Refuse(format, peer, head, FailureCode.NotFound, $"{PeerText.Shown($"{head.Service}")} is not provided here");
        }

        if (export.Access.Check(peer, head.Headers) is { } denied)
        {
            return Refuse(format, peer, head, denied, denied == FailureCode.Unauthenticated ? "A credential is missing or wrong" : "The caller is not allowed to use this service");
        }

        // Java writes a negative one for a call without a timeout
        if (long.TryParse(head.Headers.GetValueOrDefault(CallContext.JavaDeadline), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var deadline)
            && deadline >= 0 && time.GetUtcNow().ToUnixTimeMilliseconds() > deadline)
        {
            return Refuse(format, peer, head, FailureCode.DeadlineExceeded, "The deadline of the call had passed when it arrived");
        }

        var found = Overloads.Find(export.Contract, types, head.Operation, request.ArgumentTypes);
        if (found is not [var operation])
        {
            var signature = PeerText.Shown($"{head.Service}.{head.Operation}({string.Join(", ", request.ArgumentTypes)})");
            return found.Count == 0
                ? Refuse(format, peer, head, FailureCode.NotFound, $"There is no operation {signature}")
                : Refuse(format, peer, head, FailureCode.InvalidArgument, $"{signature} fits more than one operation");
        }

        object?[] arguments;
        try
        {
            arguments = format.ReadArguments(frame.Payload, operation.Parameters);
        }
        catch (PayloadException failure)
        {
            return Refuse(format, peer, head, FailureCode.InvalidArgument, $"The arguments of {operation} cannot be read", failure);
        }

        // One for each call: what a service does when it is cancelled must hold up neither whoever cancels nor other calls
        using var ending = new IsolatedCancellation(_observer, operation.IsOneWay ? abandoned : ended);
        var cancelled = ending.Token;
        object? result;
        try
        {
            using (CallContext.Received(head.Headers, export.Access.Withholds).Use())
            {
                result = await export.RunAsync(operation, arguments, cancelled).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // Whatever the service throws, its caller must get a reply
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // The service did as it was told. Of a one-way call that is lost, nobody else would hear
            return failure is OperationCanceledException && cancelled.IsCancellationRequested && !operation.IsOneWay
                ? Failure(format, head, FailureCode.Internal, ServiceFailed)
                : Fail(format, head, operation, failure, takes);
        }

        return Encode(format, takes, output => format.WriteResult(output, head.Correlation, operation.Result, result), out var refused)
            ?? Report(format, head, operation, refused!, ResultNotSent);
    }

    /// <summary>Answers a request without looking at it any further.</summary>
    /// <returns>Null if the request does not say which call it belongs to.</returns>
    public Frame? Refuse(Frame frame, string peer, FailureCode code, string reason) =>
        Scan(frame, peer) is var (format, request) ? Refuse(format, peer, request.Head, code, reason) : null;

    private (IPayloadCodec Format, ScannedRequest Request)? Scan(Frame frame, string peer)
    {
        try
        {
            var format = codec(frame.Serial);
            return (format, format.ScanRequest(frame.Payload));
        }
        catch (PayloadException failure)
        {
            _observer.RequestLost(peer, failure);
            return null;
        }
    }

    private Frame Refuse(IPayloadCodec format, string peer, RequestHead head, FailureCode code, string reason, Exception? cause = null)
    {
        _observer.RequestRefused(peer, head, code, reason, cause);
        return Failure(format, head, code, reason);
    }

    private Frame Fail(IPayloadCodec format, RequestHead head, Operation operation, Exception failure, Func<int, bool> takes)
    {
        if (operation.Faults.FirstOrDefault(fault => fault.Type.IsInstanceOfType(failure)) is { } fault)
        {
            return Encode(format, takes, output => format.WriteFailure(output, head.Correlation, new RemoteFailure(fault.JavaName, failure.Message, Fault: failure)), out var refused)
                ?? Report(format, head, operation, new AggregateException(failure, refused!), ServiceFailed);
        }

        return Report(format, head, operation, failure, ServiceFailed);
    }

    /// <summary>Tells the observer everything and the caller nothing (ERR-002).</summary>
    private Frame Report(IPayloadCodec format, RequestHead head, Operation operation, Exception failure, string message)
    {
        _observer.OperationFailed(operation, failure);
        return Failure(format, head, FailureCode.Internal, message);
    }

    private static Frame Failure(IPayloadCodec format, RequestHead head, FailureCode code, string message)
    {
        var output = new ArrayBufferWriter<byte>();
        format.WriteFailure(output, head.Correlation, new RemoteFailure(RemoteFailure.KeplerRemoteException, message, code.ToWire()));
        return new Frame(format.SerialId, output.WrittenMemory);
    }

    /// <returns>Null if it cannot be written or there is no room for it. What was written until then is dropped with its buffer.</returns>
    private static Frame? Encode(IPayloadCodec format, Func<int, bool> takes, Action<IBufferWriter<byte>> write, out Exception? refused)
    {
        var output = new ArrayBufferWriter<byte>();
        try
        {
            write(output);
        }
        catch (PayloadException failure)
        {
            refused = failure;
            return null;
        }

        refused = takes(output.WrittenCount) ? null : new PayloadException($"There is no room for a reply of {output.WrittenCount} bytes");
        return refused is null ? new Frame(format.SerialId, output.WrittenMemory) : null;
    }
}
