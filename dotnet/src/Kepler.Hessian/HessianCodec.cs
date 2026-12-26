using System.Buffers;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Kepler's envelope of bare Hessian values. See docs/dotnet-port/wire-contract.md § Hessian envelope.</summary>
/// <param name="drift">Hears where results and failures do not fit their types.</param>
public sealed class HessianCodec(HessianVersion version, TypeCatalogue types, ContractDrift? drift = null) : IPayloadCodec
{
    private const int ArgumentBits = 4;

    private readonly Readable _known = new(types);
    private readonly Readable _compared = new(types, drift);

    public byte SerialId => (byte)version;

    /// <summary>Every reply repeats it. Java's have 4 bytes.</summary>
    private const int MaxCorrelation = 64;

    public ScannedRequest ScanRequest(ReadOnlyMemory<byte> payload) => Guard(() =>
    {
        var reader = HessianReader.Create(version, payload, keepValues: false);
        var counts = (uint)reader.ReadInt32();
        var headers = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var left = counts >> ArgumentBits; left > 0; left--)
        {
            headers[reader.ReadString()] = reader.ReadNullableString();
        }

        var arguments = new string?[counts & Operation.MaxParameters];
        for (var index = 0; index < arguments.Length; index++)
        {
            var declared = reader.ReadBoolean() ? null : reader.ReadString();
            var token = reader.Read();
            reader.SkipRest(token);
            arguments[index] = declared ?? TypeOf(token);
        }

        var service = new ServiceKey(reader.ReadString(), reader.ReadString(), reader.ReadString());
        var head = new RequestHead(service, reader.ReadString(), reader.ReadBinary(), headers);
        reader.ExpectEnd();
        if (head.Correlation.Length > MaxCorrelation)
        {
            throw new PayloadException($"An ACK of {head.Correlation.Length} bytes, and {MaxCorrelation} are allowed");
        }

        return new ScannedRequest(head, arguments);
    });

    public object?[] ReadArguments(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> parameters) => Guard(() =>
    {
        var reader = HessianReader.Create(version, payload, keepValues: true);
        var counts = (uint)reader.ReadInt32();
        if ((counts & Operation.MaxParameters) != parameters.Count)
        {
            throw new PayloadException($"{counts & Operation.MaxParameters} arguments for {parameters.Count} parameters");
        }

        for (var left = 2 * (long)(counts >> ArgumentBits); left > 0; left--)
        {
            reader.Skip();
        }

        var values = new ValueReader(reader, _known, unknownAsMaps: parameters.Contains(types.Untyped));
        var arguments = new object?[parameters.Count];
        for (var index = 0; index < arguments.Length; index++)
        {
            if (!reader.ReadBoolean())
            {
                reader.Skip();
            }

            arguments[index] = values.Read(parameters[index]);
        }

        return arguments;
    });

    public void WriteRequest(IBufferWriter<byte> output, RequestHead head, IReadOnlyList<TypeShape> parameters, IReadOnlyList<object?> arguments) => Guard(() =>
    {
        if (arguments.Count != parameters.Count || arguments.Count > Operation.MaxParameters)
        {
            throw new PayloadException($"{arguments.Count} arguments for {parameters.Count} parameters");
        }

        var writer = HessianWriter.Create(version, output);
        var values = new ValueWriter(version, writer, types);
        writer.Int32((head.Headers.Count << ArgumentBits) | arguments.Count);
        foreach (var (key, value) in head.Headers)
        {
            writer.String(key);
            values.Write(types.Shape(typeof(string)), value);
        }

        for (var index = 0; index < arguments.Count; index++)
        {
            var (parameter, argument) = (parameters[index], arguments[index]);
            CheckType(parameter, argument);
            if (TypeToSend(parameter, argument) is { } type)
            {
                writer.Boolean(false);
                writer.String(type);
            }
            else
            {
                writer.Boolean(true);
            }

            values.Write(parameter, argument);
        }

        writer.String(head.Service.Name);
        writer.String(head.Service.Version);
        writer.String(head.Service.Catalog);
        writer.String(head.Operation);
        writer.Binary(head.Correlation.Span);
        return 0;
    });

    public ReplyHead ScanReply(ReadOnlyMemory<byte> payload) => Guard(() => ReadReplyHead(HessianReader.Create(version, payload, keepValues: false)));

    public object? ReadResult(ReadOnlyMemory<byte> payload, TypeShape? result) => Guard(() =>
    {
        var reader = HessianReader.Create(version, payload, keepValues: true);
        Expect(reader, succeeded: true);
        return result is null ? null : new ValueReader(reader, _compared, unknownAsMaps: result == types.Untyped).Read(result);
    });

    public RemoteFailure ReadFailure(ReadOnlyMemory<byte> payload, IReadOnlyList<TypeShape> faults) => Guard(() =>
    {
        var reader = HessianReader.Create(version, payload, keepValues: true);
        Expect(reader, succeeded: false);
        return new ValueReader(reader, _compared).ReadFailure(faults);
    });

    public void WriteResult(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, TypeShape? result, object? value) => Guard(() =>
    {
        var writer = HessianWriter.Create(version, output);
        writer.Binary(correlation.Span);
        writer.Boolean(true);
        if (result is null)
        {
            writer.Null();
        }
        else
        {
            CheckType(result, value);
            new ValueWriter(version, writer, types).Write(result, value);
        }

        return 0;
    });

    public void WriteFailure(IBufferWriter<byte> output, ReadOnlyMemory<byte> correlation, RemoteFailure failure) => Guard(() =>
    {
        var writer = HessianWriter.Create(version, output);
        writer.Binary(correlation.Span);
        writer.Boolean(false);
        new ValueWriter(version, writer, types).WriteFailure(failure);
        return 0;
    });

    /// <summary>Reads a payload that is one value without an envelope, such as a registry node.</summary>
    public object? ReadValue(ReadOnlyMemory<byte> payload, TypeShape shape) => Guard(() =>
    {
        var reader = HessianReader.Create(version, payload, keepValues: true);
        var value = new ValueReader(reader, _known).Read(shape);
        reader.ExpectEnd();
        return value;
    });

    public void WriteValue(IBufferWriter<byte> output, TypeShape shape, object? value) => Guard(() =>
    {
        CheckType(shape, value);
        new ValueWriter(version, HessianWriter.Create(version, output), types).Write(shape, value);
        return 0;
    });

    private static ReplyHead ReadReplyHead(HessianReader reader) => new(reader.ReadBinary(), reader.ReadBoolean());

    private static void Expect(HessianReader reader, bool succeeded)
    {
        if (ReadReplyHead(reader).Succeeded != succeeded)
        {
            throw new PayloadException(succeeded ? "The reply is a failure" : "The reply is not a failure");
        }
    }

    /// <summary>
    /// The type name that must precede an argument, or null if Java finds the method by the value's own type.
    /// See docs/dotnet-port/wire-contract.md § Rules for a writer.
    /// </summary>
    private static string? TypeToSend(TypeShape parameter, object? argument) => parameter.Kind switch
    {
        // Java's reader does not know the name "float", and reads the boxed name as well
        TypeKind.Single or TypeKind.Char => parameter.BoxedJavaName,
        TypeKind.SByte or TypeKind.Int16 or TypeKind.List or TypeKind.Set or TypeKind.Map or TypeKind.Any => parameter.JavaName,
        _ => argument is null || (parameter.Kind == TypeKind.Bean && argument.GetType() != parameter.Type) ? parameter.JavaName : null,
    };

    /// <summary>The Java type of a value that came without a declared type.</summary>
    private static string? TypeOf(in Token token) => token.Kind switch
    {
        TokenKind.Boolean => "java.lang.Boolean",
        TokenKind.Int32 => "java.lang.Integer",
        TokenKind.Int64 => "java.lang.Long",
        TokenKind.Double => "java.lang.Double",
        TokenKind.Instant => "java.util.Date",
        TokenKind.String => "java.lang.String",
        TokenKind.Binary => "[B",
        TokenKind.List => JavaNames.FromListType(token.TypeName),
        TokenKind.Map when token.TypeName.Length == 0 => JavaNames.HashMap,
        TokenKind.Map or TokenKind.Object => JavaNames.Find(token.TypeName) switch
        {
            JavaNames.WellKnown.SByte => "java.lang.Byte",
            JavaNames.WellKnown.Int16 => "java.lang.Short",
            JavaNames.WellKnown.Single => "java.lang.Float",
            _ => token.TypeName,
        },
        _ => null,
    };

    private static void CheckType(TypeShape shape, object? value)
    {
        if (value is null ? !shape.AllowsNull : !shape.Type.IsInstanceOfType(value))
        {
            throw new PayloadException($"{value?.GetType().ToString() ?? "Null"} for {shape}");
        }
    }

    /// <summary>
    /// Turns every failure into a <see cref="PayloadException"/>. Reading and writing values runs code of the contract types,
    /// such as property setters and constructors, which can throw anything.
    /// </summary>
    private static T Guard<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception failure) when (failure is not (PayloadException or OutOfMemoryException))
        {
            throw new PayloadException(failure.Message, failure);
        }
    }
}
