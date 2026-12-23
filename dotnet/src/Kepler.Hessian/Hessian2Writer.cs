using System.Buffers;

namespace Kepler.Hessian;

internal sealed class Hessian2Writer(IBufferWriter<byte> output) : HessianWriter(output)
{
    private readonly Dictionary<string, int> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _types = new(StringComparer.Ordinal);

    public override void Int32(int value)
    {
        switch (value)
        {
            case >= -0x10 and <= 0x2f:
                Byte(0x90 + value);
                break;
            case >= -0x800 and <= 0x7ff:
                Bytes(0xc8 + (value >> 8), value);
                break;
            case >= -0x40000 and <= 0x3ffff:
                Byte(0xd4 + (value >> 16));
                BigEndian16(value);
                break;
            default:
                Byte('I');
                BigEndian32(value);
                break;
        }
    }

    public override void Int64(long value)
    {
        switch (value)
        {
            case >= -0x08 and <= 0x0f:
                Byte(0xe0 + (int)value);
                break;
            case >= -0x800 and <= 0x7ff:
                Bytes(0xf8 + (int)(value >> 8), (int)value);
                break;
            case >= -0x40000 and <= 0x3ffff:
                Byte(0x3c + (int)(value >> 16));
                BigEndian16((int)value);
                break;
            case >= int.MinValue and <= int.MaxValue:
                Byte(0x59);
                BigEndian32((int)value);
                break;
            default:
                Byte('L');
                BigEndian64(value);
                break;
        }
    }

    public override void Double(double value)
    {
        // Like Java's, these casts saturate and turn NaN into 0. Negative zero loses its sign here, as in Java
        var whole = (int)value;
        var thousandths = (int)(value * 1000);
        if (whole == value && whole is >= short.MinValue and <= short.MaxValue)
        {
            switch (whole)
            {
                case 0 or 1:
                    Byte(0x5b + whole);
                    break;
                case >= sbyte.MinValue and <= sbyte.MaxValue:
                    Bytes(0x5d, whole);
                    break;
                default:
                    Byte(0x5e);
                    BigEndian16(whole);
                    break;
            }
        }
        else if (0.001 * thousandths == value)
        {
            Byte(0x5f);
            BigEndian32(thousandths);
        }
        else
        {
            Byte('D');
            BigEndian64(BitConverter.DoubleToInt64Bits(value));
        }
    }

    public override void Instant(long milliseconds)
    {
        var (minutes, rest) = Math.DivRem(milliseconds, 60_000);
        if (rest == 0 && minutes is >= int.MinValue and <= int.MaxValue)
        {
            Byte(0x4b);
            BigEndian32((int)minutes);
        }
        else
        {
            Byte(0x4a);
            BigEndian64(milliseconds);
        }
    }

    protected override void ListEnd()
    {
        // The head has the number of items
    }

    protected override void MapEnd() => Byte('Z');

    public override void Field(string name)
    {
        // The definition has the names
    }

    protected override void ObjectEnd()
    {
        // The definition has the number of fields
    }

    protected override void StringChunk(int length, bool last)
    {
        switch (length)
        {
            case <= 0x1f when last:
                Byte(length);
                break;
            case <= 0x3ff when last:
                Bytes(0x30 + (length >> 8), length);
                break;
            default:
                Byte(last ? 'S' : 'R');
                BigEndian16(length);
                break;
        }
    }

    protected override void BinaryChunk(int length, bool last)
    {
        switch (length)
        {
            case <= 0x0f when last:
                Byte(0x20 + length);
                break;
            case <= 0x3ff when last:
                Bytes(0x34 + (length >> 8), length);
                break;
            default:
                Byte(last ? 'B' : 'A');
                BigEndian16(length);
                break;
        }
    }

    protected override void Reference(int slot)
    {
        Byte(0x51);
        Int32(slot);
    }

    protected override void ListHead(string? type, int count)
    {
        const int MaxDirect = 7;
        if (type is null)
        {
            Byte(count <= MaxDirect ? 0x78 + count : 0x58);
        }
        else
        {
            Byte(count <= MaxDirect ? 0x70 + count : 'V');
            Type(type);
        }

        if (count > MaxDirect)
        {
            Int32(count);
        }
    }

    protected override void MapHead() => Byte('H');

    protected override void ObjectHead(string type, IReadOnlyList<string> fields)
    {
        if (!_definitions.TryGetValue(type, out var definition))
        {
            definition = _definitions.Count;
            _definitions.Add(type, definition);
            Byte('C');
            String(type);
            Int32(fields.Count);
            foreach (var field in fields)
            {
                String(field);
            }
        }

        if (definition <= 0x0f)
        {
            Byte(0x60 + definition);
        }
        else
        {
            Byte('O');
            Int32(definition);
        }
    }

    private void Type(string name)
    {
        if (_types.TryGetValue(name, out var index))
        {
            Int32(index);
        }
        else
        {
            _types.Add(name, _types.Count);
            String(name);
        }
    }
}
