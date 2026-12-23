using System.Buffers;

namespace Kepler.Hessian;

internal sealed class Hessian1Writer(IBufferWriter<byte> output) : HessianWriter(output)
{
    public override void Int32(int value)
    {
        Byte('I');
        BigEndian32(value);
    }

    public override void Int64(long value)
    {
        Byte('L');
        BigEndian64(value);
    }

    public override void Double(double value)
    {
        Byte('D');
        BigEndian64(BitConverter.DoubleToInt64Bits(value));
    }

    public override void Instant(long milliseconds)
    {
        Byte('d');
        BigEndian64(milliseconds);
    }

    protected override void ListEnd() => Byte('z');

    protected override void MapEnd() => Byte('z');

    public override void Field(string name) => String(name);

    protected override void ObjectEnd() => Byte('z');

    protected override void StringChunk(int length, bool last)
    {
        Byte(last ? 'S' : 's');
        BigEndian16(length);
    }

    protected override void BinaryChunk(int length, bool last)
    {
        Byte(last ? 'B' : 'b');
        BigEndian16(length);
    }

    protected override void Reference(int slot)
    {
        Byte('R');
        BigEndian32(slot);
    }

    protected override void ListHead(string? type, int count)
    {
        Byte('V');
        if (type is not null)
        {
            Type(type);
        }

        Byte('l');
        BigEndian32(count);
    }

    protected override void MapHead()
    {
        Byte('M');
        Type("");
    }

    protected override void ObjectHead(string type, IReadOnlyList<string> fields)
    {
        Byte('M');
        Type(type);
    }

    private void Type(string name)
    {
        Byte('t');
        BigEndian16(name.Length);
        Units(name);
    }
}
