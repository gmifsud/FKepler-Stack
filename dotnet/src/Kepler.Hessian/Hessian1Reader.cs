using System.Buffers;
using System.Text;

namespace Kepler.Hessian;

internal sealed class Hessian1Reader(ReadOnlyMemory<byte> payload, bool keepValues) : HessianReader(payload, keepValues)
{
    protected override byte EndTag => (byte)'z';

    protected override Token ReadToken(StringBuilder? text, ArrayBufferWriter<byte>? bytes)
    {
        var tag = ReadByte();
        switch (tag)
        {
            case (byte)'N':
                return new Token { Kind = TokenKind.Null };
            case (byte)'T':
                return new Token { Kind = TokenKind.Boolean, Integer = 1 };
            case (byte)'F':
                return new Token { Kind = TokenKind.Boolean };
            case (byte)'I':
                return new Token { Kind = TokenKind.Int32, Integer = ReadBigEndian32() };
            case (byte)'L':
                return new Token { Kind = TokenKind.Int64, Integer = ReadBigEndian64() };
            case (byte)'D':
                return new Token { Kind = TokenKind.Double, Number = BitConverter.Int64BitsToDouble(ReadBigEndian64()) };
            case (byte)'d':
                return new Token { Kind = TokenKind.Instant, Integer = ReadBigEndian64() };
            case (byte)'S' or (byte)'s':
                for (; tag == 's'; tag = Chunk('S', 's'))
                {
                    ReadUnits(ReadBigEndian16(), text);
                }

                ReadUnits(ReadBigEndian16(), text);
                return new Token { Kind = TokenKind.String };
            case (byte)'B' or (byte)'b':
                for (; tag == 'b'; tag = Chunk('B', 'b'))
                {
                    ReadData(ReadBigEndian16(), bytes);
                }

                ReadData(ReadBigEndian16(), bytes);
                return new Token { Kind = TokenKind.Binary };
            case (byte)'V':
                var type = ReadType();
                if (PeekByte() == 'l')
                {
                    // The length is only a hint: the end tag always follows the items
                    ReadByte();
                    ReadBigEndian32();
                }

                return new Token { Kind = TokenKind.List, TypeName = type, Count = Token.UntilEnd };
            case (byte)'M':
                return new Token { Kind = TokenKind.Map, TypeName = ReadType(), Count = Token.UntilEnd };
            case (byte)'R':
                return Reference(ReadBigEndian32());
            default:
                // Includes XML ('X') and remote references ('r'), which Kepler does not use
                throw Unknown(tag);
        }
    }

    private byte Chunk(char last, char more) => ReadByte() is var tag && (tag == last || tag == more) ? tag : throw Unknown(tag);

    private string ReadType()
    {
        if (PeekByte() != 't')
        {
            return "";
        }

        ReadByte();
        var name = new StringBuilder();
        ReadUnits(ReadBigEndian16(), name);
        return name.ToString();
    }
}
