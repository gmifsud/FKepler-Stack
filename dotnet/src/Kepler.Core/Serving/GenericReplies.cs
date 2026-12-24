using System.Buffers;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Serving;

/// <summary>
/// Writes the replies to a generic call. Its caller has no classes, so every failure is a <c>KeplerGenericException</c>, as in Java.
/// The rest is up to the format itself.
/// </summary>
internal sealed class GenericReplies(IPayloadCodec format) : IPayloadCodec
{
    public byte SerialId => format.SerialId;

    /// <remarks>The text for a declared exception is Java's. The caller may have no other way to tell what happened.</remarks>
    public void WriteFailure(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, RemoteFailure failure) => format.WriteFailure(output, correlation, failure with
    {
        JavaType = RemoteFailure.KeplerGenericException,
        Message = failure.Fault is null ? failure.Message : $"[exception=class {failure.JavaType}][message={failure.Message}]",
    });

    public ScannedRequest ScanRequest(ReadOnlyMemory<byte> payload) => format.ScanRequest(payload);

    public object?[] ReadArguments(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> parameters) => format.ReadArguments(payload, parameters);

    public void WriteRequest(IBufferWriter<byte> output, RequestHead head, IReadOnlyList<TypeShape> parameters, IReadOnlyList<object?> arguments) => format.WriteRequest(output, head, parameters, arguments);

    public ReplyHead ScanReply(ReadOnlyMemory<byte> payload) => format.ScanReply(payload);

    public object? ReadResult(ReadOnlyMemory<byte> payload, TypeShape? result) => format.ReadResult(payload, result);

    public RemoteFailure ReadFailure(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> faults) => format.ReadFailure(payload, faults);

    public void WriteResult(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, TypeShape? result, object? value) => format.WriteResult(output, correlation, result, value);
}
