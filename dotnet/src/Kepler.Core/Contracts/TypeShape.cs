using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Kepler.Contracts;

/// <summary>How a .NET type corresponds to a Java type. Codecs switch on this.</summary>
[SuppressMessage("Naming", "CA1720", Justification = "The members name .NET types on purpose")]
public enum TypeKind
{
    Boolean,
    SByte,
    Int16,
    Int32,
    Int64,
    Single,
    Double,
    Char,
    String,
    Bytes,

    /// <summary><see cref="decimal"/>, Java <c>BigDecimal</c>.</summary>
    Decimal,
    BigInteger,

    /// <summary><see cref="DateTimeOffset"/>, Java <c>Date</c>.</summary>
    Instant,

    /// <summary><see cref="DateTime"/>, Java <c>LocalDateTime</c>. A clock reading without a zone.</summary>
    LocalDateTime,
    Enum,
    Array,
    List,
    Set,
    Map,

    /// <summary>A class with properties.</summary>
    Bean,

    /// <summary>An exception that a contract declares.</summary>
    Fault,

    /// <summary><see cref="object"/>: any type of the catalogue.</summary>
    Any,
}

/// <summary>One type of the catalogue, with what a codec needs to read and write its values.</summary>
public sealed class TypeShape
{
    private FrozenDictionary<string, MemberShape> _membersByName = FrozenDictionary<string, MemberShape>.Empty;

    internal TypeShape(Type type, TypeKind kind, string javaName)
    {
        Type = type;
        Kind = kind;
        JavaName = javaName;
    }

    public Type Type { get; }

    public TypeKind Kind { get; }

    /// <summary>The Java binary name, such as <c>int</c>, <c>java.lang.Integer</c>, <c>[Ljava.lang.String;</c> or <c>oracle.Order$State</c>.</summary>
    public string JavaName { get; }

    /// <summary>The Java name of the same type as an object: <c>java.lang.Integer</c> for <c>int</c>.</summary>
    public string BoxedJavaName => JavaName switch
    {
        "boolean" => "java.lang.Boolean",
        "byte" => "java.lang.Byte",
        "char" => "java.lang.Character",
        "double" => "java.lang.Double",
        "float" => "java.lang.Float",
        "int" => "java.lang.Integer",
        "long" => "java.lang.Long",
        "short" => "java.lang.Short",
        var name => name,
    };

    /// <summary>Whether null is a value. A Java primitive has none.</summary>
    public bool AllowsNull => !Type.IsValueType || Nullable.GetUnderlyingType(Type) is not null;

    /// <summary>The items of an array, list or set, or the values of a map.</summary>
    public TypeShape? Element { get; internal set; }

    /// <summary>The keys of a map.</summary>
    public TypeShape? Key { get; internal set; }

    /// <summary>Creates and fills arrays, lists, sets and maps.</summary>
    public CollectionOperations? Collection { get; internal init; }

    /// <summary>The properties of a bean or fault.</summary>
    public IReadOnlyList<MemberShape> Members { get; private set; } = [];

    /// <summary>The Java names of <see cref="Members"/>, in the same order.</summary>
    public IReadOnlyList<string> MemberNames { get; private set; } = [];

    /// <summary>The members of an enum, by Java name.</summary>
    public FrozenDictionary<string, object> EnumValues { get; internal init; } = FrozenDictionary<string, object>.Empty;

    /// <summary>The Java names of an enum's members.</summary>
    public FrozenDictionary<object, string> EnumNames { get; internal init; } = FrozenDictionary<object, string>.Empty;

    /// <summary>Creates an empty bean.</summary>
    public Func<object>? Create { get; internal init; }

    /// <summary>Creates a fault from its message.</summary>
    public Func<string?, Exception>? CreateFault { get; internal init; }

    public MemberShape? FindMember(string javaName) => _membersByName.GetValueOrDefault(javaName);

    // Set after construction, because a type can contain itself
    internal void SetMembers(IReadOnlyList<MemberShape> members)
    {
        for (var index = 0; index < members.Count; index++)
        {
            members[index].Index = index;
        }

        Members = members;
        MemberNames = [.. members.Select(member => member.JavaName)];
        _membersByName = members.ToFrozenDictionary(member => member.JavaName, StringComparer.Ordinal);
    }

    public override string ToString() => $"{Type} ({JavaName})";
}

/// <summary>A property of a bean or fault, and the Java field it corresponds to.</summary>
public abstract class MemberShape(string name, string javaName, TypeShape shape)
{
    /// <summary>The name of the property.</summary>
    public string Name { get; } = name;

    public string JavaName { get; } = javaName;

    public TypeShape Shape { get; } = shape;

    /// <summary>Its position in <see cref="TypeShape.Members"/>.</summary>
    public int Index { get; internal set; }

    public abstract object? GetValue(object owner);

    public abstract void SetValue(object owner, object? value);
}

internal sealed class MemberShape<TOwner, TValue>(string javaName, TypeShape shape, System.Reflection.PropertyInfo property)
    : MemberShape(property.Name, javaName, shape) where TOwner : class
{
    private readonly Func<TOwner, TValue> _get = property.GetMethod!.CreateDelegate<Func<TOwner, TValue>>();
    private readonly Action<TOwner, TValue> _set = property.SetMethod!.CreateDelegate<Action<TOwner, TValue>>();

    public override object? GetValue(object owner) => _get((TOwner)owner);

    public override void SetValue(object owner, object? value) => _set((TOwner)owner, (TValue)value!);
}
