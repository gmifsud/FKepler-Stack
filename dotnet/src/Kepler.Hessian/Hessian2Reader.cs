using System.Buffers;
using System.Text;
using Kepler.Messages;

namespace Kepler.Hessian;

internal sealed class Hessian2Reader(ReadOnlyMemory<byte> payload, bool keepValues) : HessianReader(payload, keepValues)
{
    /// <summary>
    /// Every object repeats the names of its class with a byte or two, and each time they are hashed, and written again if the
    /// object ends up as a map of its fields.
    /// </summary>
    private const int MaxName = 256;

    private readonly List<(string TypeName, int FieldCount, string[] Fields)> _definitions = [];
    private readonly List<string> _types = [];

    protected override byte EndTag => (byte)'Z';

    protected override Token ReadToken(StringBuilder? text, ArrayBufferWriter<byte>? bytes)
    {
        var tag = ReadByte();
        while (tag == 'C')
        {
            ReadDefinition();
            tag = ReadByte();
        }

        switch (tag)
        {
            case <= 0x1f or >= 0x30 and <= 0x33 or (byte)'S' or (byte)'R':
                ReadText(tag, text);
                return new Token { Kind = TokenKind.String };
            case >= 0x20 and <= 0x2f or >= 0x34 and <= 0x37 or (byte)'B' or (byte)'A':
                ReadData(tag, bytes);
                return new Token { Kind = TokenKind.Binary };
            case >= 0x80 and <= 0xd7 or (byte)'I':
                return new Token { Kind = TokenKind.Int32, Integer = ReadInt(tag) };
            case >= 0xd8 and <= 0xef:
                return Int64(tag - 0xe0);
            case >= 0xf0:
                return Int64(((tag - 0xf8) << 8) | ReadByte());
            case >= 0x38 and <= 0x3f:
                return Int64(((tag - 0x3c) << 16) | ReadBigEndian16());
            case 0x59:
                return Int64(ReadBigEndian32());
            case (byte)'L':
                return Int64(ReadBigEndian64());
            case 0x5b:
                return Double(0);
            case 0x5c:
                return Double(1);
            case 0x5d:
                return Double((sbyte)ReadByte());
            case 0x5e:
                return Double((short)ReadBigEndian16());
            case 0x5f:
                return Double(0.001 * ReadBigEndian32());
            case (byte)'D':
                return Double(BitConverter.Int64BitsToDouble(ReadBigEndian64()));
            case 0x4a:
                return new Token { Kind = TokenKind.Instant, Integer = ReadBigEndian64() };
            case 0x4b:
                return new Token { Kind = TokenKind.Instant, Integer = ReadBigEndian32() * 60_000L };
            case (byte)'N':
                return new Token { Kind = TokenKind.Null };
            case (byte)'T':
                return new Token { Kind = TokenKind.Boolean, Integer = 1 };
            case (byte)'F':
                return new Token { Kind = TokenKind.Boolean };
            case 0x51:
                return Reference(ReadInt());
            case 0x55:
                return List(ReadType(), Token.UntilEnd);
            case (byte)'V':
                var type = ReadType();
                return List(type, Count(ReadInt()));
            case 0x57:
                return List("", Token.UntilEnd);
            case 0x58:
                return List("", Count(ReadInt()));
            case >= 0x70 and <= 0x77:
                return List(ReadType(), Count(tag - 0x70));
            case >= 0x78 and <= 0x7f:
                return List("", Count(tag - 0x78));
            case (byte)'M':
                return new Token { Kind = TokenKind.Map, TypeName = ReadType(), Count = Token.UntilEnd };
            case (byte)'H':
                return new Token { Kind = TokenKind.Map, TypeName = "", Count = Token.UntilEnd };
            case >= 0x60 and <= 0x6f:
                return Object(tag - 0x60);
            case (byte)'O':
                return Object(ReadInt());
            default:
                throw Unknown(tag);
        }
    }

    private static Token Int64(long value) => new() { Kind = TokenKind.Int64, Integer = value };

    private static Token Double(double value) => new() { Kind = TokenKind.Double, Number = value };

    private static Token List(string type, int count) => new() { Kind = TokenKind.List, TypeName = type, Count = count };

    private Token Object(int index)
    {
        if (index < 0 || index >= DefinitionCount)
        {
            throw new PayloadException($"Object of class definition {index}, which has not been read");
        }

        var definition = _definitions[index];
        return new Token { Kind = TokenKind.Object, TypeName = definition.TypeName, Fields = definition.Fields, Count = Count(definition.FieldCount) };
    }

    private void ReadDefinition()
    {
        var type = ReadName();
        var count = Count(ReadInt());
        var fields = new List<string>();
        for (var index = 0; index < count; index++)
        {
            if (KeepValues)
            {
                fields.Add(ReadName());
            }
            else
            {
                ReadText(ReadByte(), null);
            }
        }

        // When a value is read again, so are its definitions, and the table already holds them
        if (DefinitionCount++ == _definitions.Count)
        {
            _definitions.Add((type, count, [.. fields]));
        }
    }

    private string ReadType()
    {
        if (!IsText(PeekByte()))
        {
            var index = ReadInt();
            return index >= 0 && index < TypeCount ? _types[index] : throw new PayloadException($"Type {index}, which has not been read");
        }

        var name = ReadName();
        if (TypeCount++ == _types.Count)
        {
            _types.Add(name);
        }

        return name;
    }

    private string ReadName()
    {
        var name = new StringBuilder();
        ReadText(ReadByte(), name);
        return name.Length <= MaxName ? name.ToString() : throw new PayloadException($"A name of {name.Length} characters");
    }

    private int ReadInt() => ReadInt(ReadByte());

    // Must not go through ReadToken: a run of reference tags would then recurse as deep as the payload is long
    private int ReadInt(byte tag) => tag switch
    {
        >= 0x80 and <= 0xbf => tag - 0x90,
        >= 0xc0 and <= 0xcf => ((tag - 0xc8) << 8) | ReadByte(),
        >= 0xd0 and <= 0xd7 => ((tag - 0xd4) << 16) | ReadBigEndian16(),
        (byte)'I' => ReadBigEndian32(),
        _ => throw Unknown(tag),
    };

    private static bool IsText(byte tag) => tag is <= 0x1f or >= 0x30 and <= 0x33 or (byte)'S' or (byte)'R';

    private void ReadText(byte tag, StringBuilder? text)
    {
        for (; tag == 'R'; tag = ReadByte())
        {
            ReadUnits(ReadBigEndian16(), text);
        }

        ReadUnits(tag switch
        {
            <= 0x1f => tag,
            >= 0x30 and <= 0x33 => ((tag - 0x30) << 8) | ReadByte(),
            (byte)'S' => ReadBigEndian16(),
            _ => throw Unknown(tag),
        }, text);
    }

    private void ReadData(byte tag, ArrayBufferWriter<byte>? bytes)
    {
        for (; tag == 'A'; tag = ReadByte())
        {
            ReadData(ReadBigEndian16(), bytes);
        }

        ReadData(tag switch
        {
            >= 0x20 and <= 0x2f => tag - 0x20,
            >= 0x34 and <= 0x37 => ((tag - 0x34) << 8) | ReadByte(),
            (byte)'B' => ReadBigEndian16(),
            _ => throw Unknown(tag),
        }, bytes);
    }
}
