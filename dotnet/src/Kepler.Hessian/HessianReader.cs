using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>
/// Reads one payload, value by value. Hessian describes itself, so this needs no type knowledge and creates no object that
/// the peer names. It never allocates from a length that the peer declares.
/// </summary>
/// <remarks>
/// Lists, maps and objects are numbered over the whole payload, and so are Hessian 2 class definitions and type names.
/// A reader must therefore pass over every value, wanted or not.
/// </remarks>
internal abstract class HessianReader(ReadOnlyMemory<byte> payload, bool keepValues)
{
    /// <summary>How deep values may nest. Protects the stack: this and the writer recurse.</summary>
    public const int MaxDepth = 128;

    /// <summary>
    /// The most lists, maps and objects that one payload may create. An object without fields takes one byte on the wire and
    /// hundreds in memory, so the size of the payload alone is not a limit.
    /// </summary>
    public const int MaxObjects = 1_000_000;

    private readonly ReadOnlyMemory<byte> _payload = payload;

    // Where each list, map and object starts. Only needed to create values
    private readonly List<Mark> _slots = [];
    // And where it ends, once that is known. A value that is read again passes over those inside it without reading them
    private readonly List<Mark> _ends = [];
    private readonly StringBuilder _text = new();
    private int _slotCount;
    private int _depth;

    /// <summary>A place to read from again. The tables only grow, so their sizes restore them.</summary>
    public readonly record struct Mark(int Position, int Slots, int Definitions, int Types);

    public Mark Here => new(Position, _slotCount, DefinitionCount, TypeCount);

    protected int Position { get; private set; }

    /// <summary>False when the caller only passes over the values. Class definitions then keep no field names.</summary>
    protected bool KeepValues { get; } = keepValues;

    protected int DefinitionCount { get; set; }

    protected int TypeCount { get; set; }

    protected int Remaining => _payload.Length - Position;

    public static HessianReader Create(HessianVersion version, ReadOnlyMemory<byte> payload, bool keepValues) =>
        version == HessianVersion.Hessian1 ? new Hessian1Reader(payload, keepValues) : new Hessian2Reader(payload, keepValues);

    /// <summary>Reads the start of the next value. The content of a string or binary value goes to the arguments, if given.</summary>
    public Token Read(StringBuilder? text = null, ArrayBufferWriter<byte>? bytes = null)
    {
        var start = Here;
        var token = ReadToken(text, bytes);
        if (token.Kind is not (TokenKind.List or TokenKind.Map or TokenKind.Object))
        {
            return token;
        }

        var slot = _slotCount++;
        if (KeepValues && slot >= MaxObjects)
        {
            throw new PayloadException($"More than {MaxObjects} objects");
        }

        if (KeepValues && slot == _slots.Count)
        {
            _slots.Add(start);
            _ends.Add(default);
        }

        return new Token { Kind = token.Kind, TypeName = token.TypeName, Fields = token.Fields, Count = token.Count, Slot = slot };
    }

    /// <summary>Tells whether a list or map has another item, and passes over its end if not.</summary>
    /// <param name="token">The list or map.</param>
    /// <param name="done">How many items have been read.</param>
    public bool HasMore(in Token token, int done)
    {
        if (token.Count != Token.UntilEnd)
        {
            return done < token.Count;
        }

        if (PeekByte() != EndTag)
        {
            return true;
        }

        Position++;
        return false;
    }

    /// <summary>Passes over the items of a value whose start has been read.</summary>
    public void SkipRest(in Token token)
    {
        if (token.Kind is not (TokenKind.List or TokenKind.Map or TokenKind.Object))
        {
            return;
        }

        if (KeepValues && _ends[token.Slot] is { Position: > 0 } end)
        {
            Return(end);
            return;
        }

        Enter();
        for (var done = 0; HasMore(token, done); done++)
        {
            Skip();
            if (token.Kind == TokenKind.Map)
            {
                Skip();
            }
        }

        Leave();
        Ended(token);
    }

    /// <summary>Call after the last item of a list, map or object.</summary>
    public void Ended(in Token token)
    {
        if (KeepValues)
        {
            _ends[token.Slot] = Here;
        }
    }

    public void Skip() => SkipRest(Read());

    /// <summary>Reads a value that was passed over before, or read as another type, and then continues where the reader was.</summary>
    public T ReadAgain<T>(int slot, Func<T> read)
    {
        var here = Here;
        Return(_slots[slot]);
        var value = read();
        Return(here);
        return value;
    }

    /// <summary>Call before reading the items of a value, and <see cref="Leave"/> after.</summary>
    public void Enter()
    {
        if (++_depth > MaxDepth)
        {
            throw new PayloadException($"Values nest more than {MaxDepth} deep");
        }
    }

    public void Leave() => _depth--;

    public bool ReadBoolean() => Read() is { Kind: TokenKind.Boolean } token ? token.Integer != 0 : throw Unexpected("a boolean");

    public int ReadInt32() => Read() is { Kind: TokenKind.Int32 } token ? (int)token.Integer : throw Unexpected("an int");

    public string ReadString() => ReadNullableString() ?? throw Unexpected("a string");

    public string? ReadNullableString()
    {
        return Read(_text.Clear()).Kind switch
        {
            TokenKind.String => _text.ToString(),
            TokenKind.Null => null,
            _ => throw Unexpected("a string"),
        };
    }

    public byte[] ReadBinary()
    {
        var bytes = new ArrayBufferWriter<byte>();
        return Read(null, bytes).Kind == TokenKind.Binary ? bytes.WrittenSpan.ToArray() : throw Unexpected("binary data");
    }

    public void ExpectEnd()
    {
        if (Remaining != 0)
        {
            throw new PayloadException($"{Remaining} bytes follow the message");
        }
    }

    protected abstract byte EndTag { get; }

    /// <summary>Reads a token without its slot.</summary>
    protected abstract Token ReadToken(StringBuilder? text, ArrayBufferWriter<byte>? bytes);

    protected Token Reference(int index) => index >= 0 && index < _slotCount
        ? new Token { Kind = TokenKind.Reference, Integer = index }
        : throw new PayloadException($"Reference {index} to a value that has not been read");

    /// <summary>Checks a declared number of items. Each takes at least one byte, so a larger number is a lie.</summary>
    protected int Count(int declared) => declared >= 0 && declared <= Remaining
        ? declared
        : throw new PayloadException($"{declared} items declared, but only {Remaining} bytes follow");

    protected byte PeekByte() => Position < _payload.Length ? _payload.Span[Position] : throw Truncated();

    protected byte ReadByte()
    {
        var value = PeekByte();
        Position++;
        return value;
    }

    private ReadOnlySpan<byte> ReadBytes(int count)
    {
        if (count > Remaining)
        {
            throw Truncated();
        }

        var bytes = _payload.Span.Slice(Position, count);
        Position += count;
        return bytes;
    }

    protected void ReadData(int count, ArrayBufferWriter<byte>? bytes)
    {
        var data = ReadBytes(count);
        bytes?.Write(data);
    }

    protected int ReadBigEndian16() => BinaryPrimitives.ReadUInt16BigEndian(ReadBytes(2));

    protected int ReadBigEndian32() => BinaryPrimitives.ReadInt32BigEndian(ReadBytes(4));

    protected long ReadBigEndian64() => BinaryPrimitives.ReadInt64BigEndian(ReadBytes(8));

    /// <summary>
    /// Reads UTF-16 units, each encoded on its own. A character outside the basic plane is two units of three bytes, which is not valid UTF-8.
    /// </summary>
    protected void ReadUnits(int count, StringBuilder? text)
    {
        for (var index = 0; index < count; index++)
        {
            int first = ReadByte();
            var unit = first switch
            {
                < 0x80 => first,
                >= 0xc0 and < 0xe0 => ((first & 0x1f) << 6) | Continuation(),
                >= 0xe0 and < 0xf0 => ((first & 0x0f) << 12) | (Continuation() << 6) | Continuation(),
                _ => throw new PayloadException($"0x{first:x2} does not start a character"),
            };
            text?.Append((char)unit);
        }
    }

    protected PayloadException Unknown(byte tag) => new($"Unknown tag 0x{tag:x2} at {Position - 1}");

    private int Continuation() => ReadByte() is var next && (next & 0xc0) == 0x80
        ? next & 0x3f
        : throw new PayloadException($"0x{next:x2} does not continue a character");

    /// <summary>Goes to a place that was passed before.</summary>
    public void Return(Mark mark) => (Position, _slotCount, DefinitionCount, TypeCount) = mark;

    private PayloadException Unexpected(string expected) => new($"Expected {expected} before {Position}");

    private static PayloadException Truncated() => new("The message is truncated");
}
