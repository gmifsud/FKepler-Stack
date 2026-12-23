using System.Buffers;
using Kepler.Contracts;

namespace Kepler.Messages;

/// <summary>
/// Port: translates messages to and from bytes. Reading a request takes two passes. The scan creates nothing that the
/// peer names, so credentials can be checked before the arguments are created (SEC-002).
/// </summary>
/// <remarks>Every method throws <see cref="PayloadException"/> when it cannot do its work, and is safe to call concurrently.
/// A method that writes and fails leaves part of a message in its output, which the caller must discard.</remarks>
public interface IPayloadCodec
{
    /// <summary>The first byte of every frame in this format.</summary>
    byte SerialId { get; }

    ScannedRequest ScanRequest(ReadOnlyMemory<byte> payload);

    object?[] ReadArguments(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> parameters);

    void WriteRequest(IBufferWriter<byte> output, RequestHead head, IReadOnlyList<TypeShape> parameters, IReadOnlyList<object?> arguments);

    ReplyHead ScanReply(ReadOnlyMemory<byte> payload);

    /// <param name="result">Null for an operation without a result.</param>
    object? ReadResult(ReadOnlyMemory<byte> payload, TypeShape? result);

    RemoteFailure ReadFailure(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> faults);

    void WriteResult(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, TypeShape? result, object? value);

    void WriteFailure(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, RemoteFailure failure);
}
