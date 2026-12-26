namespace Kepler.Hessian;

internal enum TokenKind : byte
{
    Null,
    Boolean,
    Int32,
    Int64,
    Double,

    /// <summary>Milliseconds since the epoch.</summary>
    Instant,
    String,
    Binary,

    /// <summary>Items follow, until <see cref="HessianReader.HasMore"/> returns false.</summary>
    List,

    /// <summary>Keys and values follow. On Hessian 1, a bean is a map with a type and string keys.</summary>
    Map,

    /// <summary>Field values follow, in the order of the definition. Hessian 2 only.</summary>
    Object,
    Reference,
}

/// <summary>The start of a value. Reading it does not create the value.</summary>
internal readonly struct Token
{
    public TokenKind Kind { get; init; }

    /// <summary>The value of a boolean, int, long or instant, or the index of a reference.</summary>
    public long Integer { get; init; }

    public double Number { get; init; }

    /// <summary>The type name of a list, map or object. Empty if the peer sent none.</summary>
    public string TypeName { get; init; }

    /// <summary>The field names of an object.</summary>
    public string[] Fields { get; init; }

    /// <summary>The number of items or fields that follow, or <see cref="UntilEnd"/>.</summary>
    public int Count { get; init; }

    /// <summary>The index of a list, map or object, for later references to it.</summary>
    public int Slot { get; init; }

    public const int UntilEnd = -1;
}
