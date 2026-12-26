using System.Buffers;
using System.Buffers.Binary;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Writes one payload. Numbers lists, maps and objects as <see cref="HessianReader"/> does.</summary>
internal abstract class HessianWriter(IBufferWriter<byte> output)
{
    private const int MaxChunk = 0x8000;

    private readonly Dictionary<object, int> _references = new(ReferenceEqualityComparer.Instance);
    private int _slots;
    private int _depth;

    public static HessianWriter Create(HessianVersion version, IBufferWriter<byte> output) =>
        version == HessianVersion.Hessian1 ? new Hessian1Writer(output) : new Hessian2Writer(output);

    public void Null() => Byte((byte)'N');

    public void Boolean(bool value) => Byte(value ? (byte)'T' : (byte)'F');

    public abstract void Int32(int value);

    public abstract void Int64(long value);

    public abstract void Double(double value);

    /// <param name="milliseconds">Since the epoch.</param>
    public abstract void Instant(long milliseconds);

    public void String(ReadOnlySpan<char> value)
    {
        while (value.Length > MaxChunk)
        {
            // Java does not split a surrogate pair either
            var length = char.IsHighSurrogate(value[MaxChunk - 1]) ? MaxChunk - 1 : MaxChunk;
            StringChunk(length, last: false);
            Units(value[..length]);
            value = value[length..];
        }

        StringChunk(value.Length, last: true);
        Units(value);
    }

    public void Binary(ReadOnlySpan<byte> value)
    {
        for (; value.Length > MaxChunk; value = value[MaxChunk..])
        {
            BinaryChunk(MaxChunk, last: false);
            output.Write(value[..MaxChunk]);
        }

        BinaryChunk(value.Length, last: true);
        output.Write(value);
    }

    /// <summary>Writes a reference and returns true if the object has been written before. If not, a Begin method must follow.</summary>
    public bool TryReference(object value)
    {
        if (_references.TryGetValue(value, out var slot))
        {
            Reference(slot);
            return true;
        }

        _references.Add(value, _slots);
        return false;
    }

    /// <param name="type">Null for an untyped list, which Java reads as an ArrayList.</param>
    public void BeginList(string? type, int count)
    {
        Enter();
        ListHead(type, count);
    }

    public void EndList()
    {
        _depth--;
        ListEnd();
    }

    /// <summary>Begins an untyped map, which Java reads as a HashMap. Keys and values follow in turn.</summary>
    public void BeginMap()
    {
        Enter();
        MapHead();
    }

    public void EndMap()
    {
        _depth--;
        MapEnd();
    }

    /// <summary>Begins an object. The fields follow in order, each announced by <see cref="Field"/>.</summary>
    public void BeginObject(string type, IReadOnlyList<string> fields)
    {
        Enter();
        ObjectHead(type, fields);
    }

    public abstract void Field(string name);

    public void EndObject()
    {
        _depth--;
        ObjectEnd();
    }

    protected abstract void StringChunk(int length, bool last);

    protected abstract void BinaryChunk(int length, bool last);

    protected abstract void Reference(int slot);

    protected abstract void ListHead(string? type, int count);

    protected abstract void MapHead();

    protected abstract void ObjectHead(string type, IReadOnlyList<string> fields);

    protected abstract void ListEnd();

    protected abstract void MapEnd();

    protected abstract void ObjectEnd();

    // Counts what the reader counts, so that a peer can read whatever was written
    private void Enter()
    {
        _slots++;
        if (++_depth > HessianReader.MaxDepth)
        {
            throw new PayloadException($"Values nest more than {HessianReader.MaxDepth} deep");
        }
    }

    protected void Byte(int value)
    {
        output.GetSpan(1)[0] = (byte)value;
        output.Advance(1);
    }

    protected void Bytes(int first, int second)
    {
        Byte(first);
        Byte(second);
    }

    protected void BigEndian16(int value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(output.GetSpan(2), (ushort)value);
        output.Advance(2);
    }

    protected void BigEndian32(int value)
    {
        BinaryPrimitives.WriteInt32BigEndian(output.GetSpan(4), value);
        output.Advance(4);
    }

    protected void BigEndian64(long value)
    {
        BinaryPrimitives.WriteInt64BigEndian(output.GetSpan(8), value);
        output.Advance(8);
    }

    /// <summary>Writes each UTF-16 unit on its own. See <see cref="HessianReader.ReadUnits"/>.</summary>
    protected void Units(ReadOnlySpan<char> value)
    {
        var bytes = output.GetSpan((value.Length * 3) + 1);
        var length = 0;
        foreach (var unit in value)
        {
            if (unit < 0x80)
            {
                bytes[length++] = (byte)unit;
            }
            else if (unit < 0x800)
            {
                bytes[length++] = (byte)(0xc0 | (unit >> 6));
                bytes[length++] = (byte)(0x80 | (unit & 0x3f));
            }
            else
            {
                bytes[length++] = (byte)(0xe0 | (unit >> 12));
                bytes[length++] = (byte)(0x80 | ((unit >> 6) & 0x3f));
                bytes[length++] = (byte)(0x80 | (unit & 0x3f));
            }
        }

        output.Advance(length);
    }
}
