using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Kepler.Testing;

/// <summary>The .NET side of <c>oracle.OracleService</c>. Each method isolates one wire behaviour.</summary>
[KeplerService("oracle.OracleService", Version = "1.2.3", Catalog = "cat")]
public interface IOracleService
{
    /// <summary>The attribute matters only to a node that validates.</summary>
    Task<string?> TextAsync([MinLength(3, ErrorMessage = "is too short")] string? value, CancellationToken cancellationToken = default);

    Task<int> AddAsync(int a, int b);

    [KeplerName("pLong")]
    Task<long> LongAsync(long value);

    [KeplerName("pDouble")]
    Task<double> DoubleAsync(double value);

    [KeplerName("pBoolean")]
    Task<bool> BooleanAsync(bool value);

    [KeplerName("pByte")]
    Task<sbyte> ByteAsync(sbyte value);

    [KeplerName("pShort")]
    Task<short> ShortAsync(short value);

    [KeplerName("pFloat")]
    Task<float> FloatAsync(float value);

    [KeplerName("pChar")]
    Task<char> CharAsync(char value);

    [KeplerName("bByte")]
    Task<sbyte?> BoxedByteAsync(sbyte? value);

    [KeplerName("bShort")]
    Task<short?> BoxedShortAsync(short? value);

    [KeplerName("bFloat")]
    Task<float?> BoxedFloatAsync(float? value);

    [KeplerName("bChar")]
    Task<char?> BoxedCharAsync(char? value);

    Task<byte[]> BytesAsync(byte[] value);

    Task<decimal> BigDecimalAsync(decimal value);

    Task<BigInteger> BigIntegerAsync(BigInteger value);

    Task<DateTimeOffset> DateAsync(DateTimeOffset value);

    Task<DateTime> LocalDateTimeAsync(DateTime value);

    Task<OrderState> StateAsync(OrderState value);

    Task<string?[]> ArrayAsync(string?[] value);

    Task<IReadOnlyList<string>> ListAsync(IReadOnlyList<string> value);

    Task<IReadOnlySet<string>> SetAsync(IReadOnlySet<string> value);

    Task<IReadOnlyDictionary<string, int>> MapAsync(IReadOnlyDictionary<string, int> value);

    Task<Order> SharedAsync(Order first, Order second);

    Task<Order> OrderAsync(Order value, IReadOnlyList<string> tags);

    Task<string> OverAsync(string value);

    Task<string> OverAsync(int? value);

    Task NothingAsync();

    Task<string?> NullResultAsync();

    Task<string> UndeclaredJdkAsync(string message);

    Task<string> UndeclaredCustomAsync(string message);

    [KeplerFault(typeof(OrderException))]
    Task<string> DeclaredAsync(string message);

    [KeplerFault(typeof(OrderException))]
    Task<string> DeclaredWithCauseAsync(string message);

    Task<string> SlowAsync(int milliseconds, CancellationToken cancellationToken = default);

    [KeplerGeneric]
    Task<string> GenericAsync(string a, int b);

    [KeplerGeneric]
    Task<Order> GenericSampleAsync();
}

[KeplerType("oracle.Order$State")]
public enum OrderState
{
    [KeplerName("NEW")]
    New,

    [KeplerName("PAID")]
    Paid,
}

[KeplerType("oracle.Order")]
public sealed class Order
{
    public long Id { get; set; }

    public decimal? Total { get; set; }

    public OrderState? State { get; set; }

    public DateTimeOffset? When { get; set; }

    public List<string>? Lines { get; set; } = [];

    [KeplerName("qty")]
    public Dictionary<string, int>? Quantities { get; set; } = [];

    public static Order Sample() => new()
    {
        Id = 42,
        Total = 19.90m,
        State = OrderState.Paid,
        When = DateTimeOffset.FromUnixTimeMilliseconds(1766448000000),
        Lines = ["a", "b"],
        Quantities = new() { ["a"] = 2 },
    };
}

[KeplerType("oracle.OrderException")]
public sealed class OrderException : Exception
{
    public OrderException(string? message)
        : base(message)
    {
    }

    public OrderException(string? message, Exception cause)
        : base(message, cause)
    {
    }
}

/// <summary>Has a property of every type that both stacks support.</summary>
[KeplerType("oracle.Everything")]
[SuppressMessage("Usage", "CA2227", Justification = "The codec sets every property")]
public sealed class Everything
{
    [KeplerName("pBoolean")]
    public bool PrimitiveBoolean { get; set; }

    [KeplerName("pByte")]
    public sbyte PrimitiveByte { get; set; }

    [KeplerName("pShort")]
    public short PrimitiveShort { get; set; }

    [KeplerName("pInt")]
    public int PrimitiveInt { get; set; }

    [KeplerName("pLong")]
    public long PrimitiveLong { get; set; }

    [KeplerName("pFloat")]
    public float PrimitiveFloat { get; set; }

    [KeplerName("pDouble")]
    public double PrimitiveDouble { get; set; }

    [KeplerName("pChar")]
    public char PrimitiveChar { get; set; }

    [KeplerName("bBoolean")]
    public bool? BoxedBoolean { get; set; }

    [KeplerName("bByte")]
    public sbyte? BoxedByte { get; set; }

    [KeplerName("bShort")]
    public short? BoxedShort { get; set; }

    [KeplerName("bInt")]
    public int? BoxedInt { get; set; }

    [KeplerName("bLong")]
    public long? BoxedLong { get; set; }

    [KeplerName("bFloat")]
    public float? BoxedFloat { get; set; }

    [KeplerName("bDouble")]
    public double? BoxedDouble { get; set; }

    [KeplerName("bChar")]
    public char? BoxedChar { get; set; }

    public string? Text { get; set; }

    public byte[]? Bytes { get; set; }

    [KeplerName("decimal")]
    public decimal? Number { get; set; }

    public BigInteger? Big { get; set; }

    public DateTimeOffset? Instant { get; set; }

    public DateTime? Local { get; set; }

    public OrderState? State { get; set; }

    public int[]? Ints { get; set; }

    public short[]? Shorts { get; set; }

    public float[]? Floats { get; set; }

    public string?[]? Texts { get; set; }

    public DateTimeOffset?[]? Dates { get; set; }

    public short?[]? BoxedShorts { get; set; }

    public float?[]? BoxedFloats { get; set; }

    public object?[]? Objects { get; set; }

    public byte[]?[]? Blobs { get; set; }

    public int[]?[]? Grid { get; set; }

    public OrderState?[]? States { get; set; }

    public List<long?>? Longs { get; set; }

    public IList<short>? Smalls { get; set; }

    public List<float?>? Reals { get; set; }

    public IReadOnlyList<decimal>? Decimals { get; set; }

    public HashSet<string>? Names { get; set; }

    public Dictionary<string, int?>? Counts { get; set; }

    public IReadOnlyDictionary<long, List<Order?>?>? Orders { get; set; }

    public Order? Order { get; set; }

    public object? Anything { get; set; }

    public Everything? Next { get; set; }
}
