using System.Buffers;
using System.Globalization;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;
using Kepler.Telemetry;
using Kepler.Transport;

namespace Kepler.Serving;

/// <summary>Answers one request: checks the caller, finds the operation, creates the arguments, runs it, and writes the reply.</summary>
/// <param name="codec">Finds the format of a frame, or throws <see cref="PayloadException"/>.</param>
/// <param name="generic">Finds the operation of a call that comes without a contract.</param>
/// <param name="sid">The name of this node in the registry.</param>
public sealed class RequestDispatcher(ServiceExports exports, TypeCatalogue types, Func<byte, IPayloadCodec> codec, GenericCalls generic, IServerObserver observer, TimeProvider time, NodeTelemetry telemetry, string sid)
{
    internal const string ServiceFailed = "The service failed";
    internal const string TimeIsUp = "The time for the call is up";
    internal const string QueueIsFull = "The service has too many calls";
    private const string ResultNotSent = "The result could not be sent";

    private readonly GuardedObserver _observer = new(observer);

    /// <returns>The reply. Null if the request does not say which call it belongs to, so that no reply is possible.</returns>
    /// <param name="maxReply">The most bytes that a reply can have.</param>
    /// <param name="takes">Whether there is room for a reply of so many bytes. Asked once at most, for a result or a declared exception.</param>
    /// <param name="ended">Nobody waits for the result any more. One-way calls go on all the same: nobody ever waits for them.</param>
    /// <param name="abandoned">The node cannot wait for any call any longer.</param>
    public async Task<Frame?> DispatchAsync(Frame frame, string peer, int maxReply, Func<int, bool> takes, CancellationToken ended, CancellationToken abandoned)
    {
        if (Scan(frame, peer) is not var (scanned, request))
        {
            return null;
        }

        IPayloadCodec format = scanned;
        var head = request.Head;
        var export = exports.Find(head.Service);
        using var observed = telemetry.Receive(head, export?.FullNameOf(head.Operation), time);
        if (export is null)
        {
            return Refuse(format, peer, head, FailureCode.NotFound, $"{PeerText.Shown($"{head.Service}")} is not provided here", observed);
        }

        var rules = export.Rules;
        if (rules.Access.Check(peer, head.Headers) is { } denied)
        {
            return Refuse(format, peer, head, denied, denied == FailureCode.Unauthenticated ? "A credential is missing or wrong" : "The caller is not allowed to use this service", observed);
        }

        var isGeneric = GenericCalls.Is(head);
        if (isGeneric)
        {
            format = new GenericReplies(format);
        }

        var deadline = rules.FollowsBudgets ? Budget.From(head.Headers, sid, time) : null;
        if (deadline?.Left == TimeSpan.Zero)
        {
            return Refuse(format, peer, head, FailureCode.DeadlineExceeded, TimeIsUp, observed);
        }

        // By two clocks, so it counts only if there is nothing better. Java writes a negative one for a call without a timeout
        if (deadline is null
            && long.TryParse(head.Headers.GetValueOrDefault(CallContext.JavaDeadline), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var javaDeadline)
            && javaDeadline >= 0 && time.GetUtcNow().ToUnixTimeMilliseconds() > javaDeadline)
        {
            return Refuse(format, peer, head, FailureCode.DeadlineExceeded, "The deadline of the call had passed when it arrived", observed);
        }

        // Which operation a generic call wants is known only once its arguments are read
        if (isGeneric && generic.Refuse(export.Contract, head) is { } refusal)
        {
            return Refuse(format, peer, head, refusal.Code, refusal.Message, observed);
        }

        var found = isGeneric ? [] : Overloads.Find(export.Contract, types, head.Operation, request.ArgumentTypes);
        if (!isGeneric && found.Count != 1)
        {
            var signature = PeerText.Shown($"{head.Service}.{head.Operation}({string.Join(", ", request.ArgumentTypes)})");
            return found.Count == 0
                ? Refuse(format, peer, head, FailureCode.NotFound, $"There is no operation {signature}", observed)
                : Refuse(format, peer, head, FailureCode.InvalidArgument, $"{signature} fits more than one operation", observed);
        }

        // Nobody waits for a one-way call, so its time is not limited. A generic caller has no contract that tells it not to wait
        var declared = isGeneric ? null : found[0];
        var isOneWay = declared is { IsOneWay: true };
        if (isOneWay)
        {
            deadline = null;
        }

        // One for each call: what a service does when it is cancelled must hold up neither whoever cancels nor other calls
        using var ending = new IsolatedCancellation(_observer, isOneWay ? abandoned : ended, deadline);
        var cancelled = ending.Token;
        using var place = export.Limit?.TryJoin();
        if (export.Limit is not null && place is null)
        {
            return Refuse(format, peer, head, FailureCode.ResourceExhausted, QueueIsFull, observed);
        }

        try
        {
            if (place is not null)
            {
                await place.TurnAsync(cancelled).ConfigureAwait(false);
                // The turn can come from a call that heard of the end before this one
                ThrowIfEnded();
            }
        }
        catch (OperationCanceledException)
        {
            return RefuseEnded();
        }

        // Not before its turn, so that a call that waits holds its arguments only as they were sent
        Operation operation;
        object?[] arguments;
        try
        {
            (operation, arguments) = declared is null ? generic.Read(format, frame.Payload, export.Contract, head) : (declared, format.ReadArguments(frame.Payload, declared.Parameters));
        }
        catch (PayloadException failure)
        {
            return Refuse(format, peer, head, FailureCode.InvalidArgument, $"The arguments of {declared?.ToString() ?? PeerText.Shown($"{head.Service}.{head.Operation}")} cannot be read", observed, failure);
        }
        catch (RefusedCallException misfit)
        {
            return Refuse(format, peer, head, misfit.Code, misfit.Message, observed, misfit.InnerException);
        }

        if (export.Validation is { } validation)
        {
            string? violations;
            try
            {
                violations = validation.Check(operation, arguments, cancelled);
                // It can have taken long
                cancelled.ThrowIfCancellationRequested();
                ThrowIfEnded();
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested || HasEnded())
            {
                return RefuseEnded();
            }
#pragma warning disable CA1031 // Whatever a validator throws, the caller must get a reply
            catch (Exception failure)
#pragma warning restore CA1031
            {
                return Report(format, head, operation, failure, ServiceFailed, observed);
            }

            if (violations is not null)
            {
                observed?.Fail(FailureCode.InvalidArgument);
                _observer.RequestRefused(peer, head, FailureCode.InvalidArgument, PeerText.Shown(violations), null);
                return Failure(format, head, FailureCode.InvalidArgument, violations, RemoteFailure.KeplerValidateException);
            }
        }

        object? result;
        try
        {
            using ((CallContext.Received(head.Headers, rules.Access.Withholds) with { Deadline = deadline }).Replace())
            {
                result = await export.RunAsync(operation, arguments, cancelled).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // Whatever the service throws, its caller must get a reply
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // The service was told so, or a call that it made was
            if (RanOutOfTime(failure, deadline, cancelled))
            {
                observed?.Fail(FailureCode.DeadlineExceeded);
                return Failure(format, head, FailureCode.DeadlineExceeded, TimeIsUp);
            }

            // The service did as it was told. Of a one-way call that is lost, nobody else would hear
            if (failure is OperationCanceledException && cancelled.IsCancellationRequested && !isOneWay)
            {
                observed?.Fail(FailureCode.Cancelled);
                return Failure(format, head, FailureCode.Internal, ServiceFailed);
            }

            return Fail(format, head, operation, failure, maxReply, takes, observed);
        }

        return Encode(format, maxReply, takes, output => format.WriteResult(output, head.Correlation, operation.Result, result), out var refused)
            ?? Report(format, head, operation, refused!, ResultNotSent, observed);

        // The call's own token can be late: it hears of the end after others do, and of the deadline from a timer, which needs a free thread
        bool HasEnded() => abandoned.IsCancellationRequested || (!isOneWay && (ended.IsCancellationRequested || deadline?.Left == TimeSpan.Zero));

        void ThrowIfEnded()
        {
            if (HasEnded())
            {
                throw new OperationCanceledException();
            }
        }

        Frame? RefuseEnded() =>
            abandoned.IsCancellationRequested ? Refuse(format, peer, head, FailureCode.Unavailable, Admission.Stopping, observed)
            : deadline is { IsDue: true } ? Refuse(format, peer, head, FailureCode.DeadlineExceeded, TimeIsUp, observed)
            : Refuse(format, peer, head, FailureCode.Cancelled, "The caller has gone", observed);
    }

    /// <summary>Whether a service has failed only because its caller's time is over. That is nobody's fault here.</summary>
    internal static bool RanOutOfTime(Exception? failure, Deadline? deadline, CancellationToken cancelled) =>
        deadline is { IsDue: true } && (failure is KeplerException { Code: FailureCode.DeadlineExceeded } || (failure is null or OperationCanceledException && cancelled.IsCancellationRequested));

    /// <summary>Answers a request without looking at it any further.</summary>
    /// <returns>Null if the request does not say which call it belongs to.</returns>
    public async Task<Frame?> RefuseAsync(Frame frame, string peer, FailureCode code, string reason)
    {
        // Asynchronous only so that its activity does not become that of the receive loop
        if (Scan(frame, peer) is not var (format, request))
        {
            return null;
        }

        var head = request.Head;
        using var observed = telemetry.Receive(head, exports.Find(head.Service)?.FullNameOf(head.Operation), time);
        return Refuse(format, peer, head, code, reason, observed);
    }

    private (IPayloadCodec Format, ScannedRequest Request)? Scan(Frame frame, string peer)
    {
        try
        {
            var format = codec(frame.Serial);
            return (format, format.ScanRequest(frame.Payload));
        }
        catch (PayloadException failure)
        {
            telemetry.Lost();
            _observer.RequestLost(peer, failure);
            return null;
        }
    }

    private Frame Refuse(IPayloadCodec format, string peer, RequestHead head, FailureCode code, string reason, ObservedCall? observed, Exception? cause = null)
    {
        observed?.Fail(code);
        _observer.RequestRefused(peer, head, code, reason, cause);
        return Failure(format, head, code, reason);
    }

    private Frame Fail(IPayloadCodec format, RequestHead head, Operation operation, Exception failure, int maxReply, Func<int, bool> takes, ObservedCall? observed)
    {
        if (operation.Faults.FirstOrDefault(fault => fault.Type.IsInstanceOfType(failure)) is { } fault)
        {
            observed?.Fail(failure, operation);
            var sent = new RemoteFailure((types.FindNearest(failure.GetType()) ?? fault).JavaName, failure.Message, Fault: failure);
            return Encode(format, maxReply, takes, output => format.WriteFailure(output, head.Correlation, sent), out var refused)
                ?? Report(format, head, operation, new AggregateException(failure, refused!), ServiceFailed, observed);
        }

        return Report(format, head, operation, failure, ServiceFailed, observed);
    }

    /// <summary>Tells the observer everything and the caller nothing (ERR-002).</summary>
    private Frame Report(IPayloadCodec format, RequestHead head, Operation operation, Exception failure, string message, ObservedCall? observed)
    {
        observed?.Fail(failure, operation, FailureCode.Internal);
        _observer.OperationFailed(operation, failure);
        return Failure(format, head, FailureCode.Internal, message);
    }

    private static Frame Failure(IPayloadCodec format, RequestHead head, FailureCode code, string message, string javaType = RemoteFailure.KeplerRemoteException)
    {
        var output = new ArrayBufferWriter<byte>();
        format.WriteFailure(output, head.Correlation, new RemoteFailure(javaType, message, code.ToWire()));
        return new Frame(format.SerialId, output.WrittenMemory);
    }

    /// <returns>Null if it cannot be written or there is no room for it. What was written until then is dropped with its buffer.</returns>
    private static Frame? Encode(IPayloadCodec format, int maxReply, Func<int, bool> takes, Action<IBufferWriter<byte>> write, out Exception? refused)
    {
        var output = new ReplyBuffer(maxReply);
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

    /// <summary>Ends early, because what takes a few bytes in a request can take many in the reply: a reference, or the name of a field.</summary>
    private sealed class ReplyBuffer(int max) : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _bytes = new();

        public int WrittenCount => _bytes.WrittenCount;

        public ReadOnlyMemory<byte> WrittenMemory => _bytes.WrittenMemory;

        public void Advance(int count)
        {
            if (count > max - WrittenCount)
            {
                throw new PayloadException($"A reply cannot have more than {max} bytes");
            }

            _bytes.Advance(count);
        }

        // A size hint is the most that may follow, not what will
        public Memory<byte> GetMemory(int sizeHint = 0) => _bytes.GetMemory(sizeHint);

        public Span<byte> GetSpan(int sizeHint = 0) => _bytes.GetSpan(sizeHint);
    }
}
