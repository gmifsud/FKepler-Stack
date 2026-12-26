using Kepler.Contracts;

namespace Kepler.ContractCheck;

/// <summary>A type as ContractText.java writes it, such as <c>int</c>, <c>oracle.Order[]</c> or <c>map&lt;java.lang.String, ?&gt;</c>.</summary>
/// <param name="Class">Of a collection, if it is not the usual interface of its kind, as in <c>list:java.util.ArrayList&lt;int&gt;</c>.</param>
internal sealed record JavaType(string Name, IReadOnlyList<JavaType> Arguments, string? Class = null)
{
    private const string Array = "[]";

    /// <summary>A type parameter of a Java class, or nothing known.</summary>
    private const string Anything = "?";

    private const string JavaObject = "java.lang.Object";
    private const string JavaCollection = "java.util.Collection";

    /// <summary>As many as an array type of Java can have. Without a limit, a text could exhaust the stack.</summary>
    private const int MaxNested = 255;

    public static JavaType Parse(string text)
    {
        if (text.Count(character => character is '<' or '[') > MaxNested)
        {
            throw new FormatException("A type has too many types in it");
        }

        var position = 0;
        var type = Parse(text, ref position);
        return position == text.Length ? type : throw new FormatException($"'{text}' is not a type");
    }

    /// <summary>Whether values of the one arrive as values of the other. Not whether one of them can be null and the other cannot.</summary>
    public bool Matches(TypeShape shape) => Name == Anything || shape.Kind switch
    {
        // Takes every registered type. One that is not registered fails, so it needs no check
        TypeKind.Any => true,
        TypeKind.Array => Name == Array && Arguments[0].Matches(shape.Element!),
        TypeKind.List => Name == "list" && Arguments[0].Matches(shape.Element!),
        TypeKind.Set => Name == "set" && Arguments[0].Matches(shape.Element!),
        TypeKind.Map => Name == "map" && Arguments[0].Matches(shape.Key!) && Arguments[1].Matches(shape.Element!),
        TypeKind.Bytes => Name == Array && Arguments[0].Name == "byte",
        TypeKind.String => Name == shape.JavaName || (Name == Array && Arguments[0].Name == "char"),
        TypeKind.Instant => Name == shape.JavaName || Name is "java.sql.Date" or "java.sql.Time" or "java.sql.Timestamp",
        // Both the primitive and its class
        _ => (Boxed(Name) ?? Name) == shape.BoxedJavaName,
    };

    /// <summary>Whether a result of the one arrives as the other. A list or an array can take the items of a set as well. The reverse would lose items.</summary>
    public bool ArrivesAs(TypeShape shape) => Matches(shape)
        || (shape.Kind is TypeKind.List or TypeKind.Array && Name is "list" or "set" or Array && Arguments[0].Name is not ("byte" or "char") && Arguments[0].Matches(shape.Element!));

    /// <summary>The names of what can be in a value of this type where .NET has an object, and so needs a registered type.</summary>
    public IEnumerable<string> NamesForObjects(TypeShape shape) => shape.Kind switch
    {
        TypeKind.Any => Arguments.SelectMany(argument => argument.NamesForObjects(shape)).Append(Name),
        TypeKind.List or TypeKind.Set or TypeKind.Array when Arguments.Count == 1 => Arguments[0].NamesForObjects(shape.Element!),
        TypeKind.Map when Arguments.Count == 2 => Arguments[0].NamesForObjects(shape.Key!).Concat(Arguments[1].NamesForObjects(shape.Element!)),
        _ => [],
    };

    /// <summary>
    /// How far this parameter is from what the caller sends. Java prefers the nearest, in this order: the same type, its primitive,
    /// one that it derives from, Object, and an array of another type. Null if it does not take it.
    /// </summary>
    public int? DistanceFrom(TypeShape shape, Func<string, string, bool> derives) =>
        !Takes(shape, derives) ? null
        : Name is Anything or JavaObject ? 3
        // A caller names the class of the value, but the declared type for a byte and a short
        : Is(shape, shape.Kind is TypeKind.SByte or TypeKind.Int16 ? shape.JavaName : shape.BoxedJavaName) ? 0
        : Boxed(Name) is not null ? 1
        : Name == Array ? 4 : 2;

    private bool Is(TypeShape shape, string name) => shape.Kind == TypeKind.Array
        ? Name == Array && Arguments[0].Is(shape.Element!, shape.Element!.JavaName)
        : (Class ?? Name) == name || (Class is null && Name is "list" or "set" or "map" or Array);

    /// <summary>
    /// Whether Java finds a method with this parameter for such an argument. It looks for the type that the caller names, so it is
    /// stricter than for a value within another. See docs/dotnet-port/wire-contract.md § Rules for a writer.
    /// </summary>
    /// <param name="derives">Whether the first class derives from the second.</param>
    private bool Takes(TypeShape shape, Func<string, string, bool> derives) => shape.Kind switch
    {
        // No encoding of it reaches a Java provider
        TypeKind.Char => false,
        _ when Name is Anything or JavaObject => true,
        TypeKind.Any => false,
        TypeKind.List => Matches(shape) && (Class == JavaCollection || (Class is null && shape.JavaName != JavaCollection)),
        TypeKind.Set => Matches(shape) ? Class is null : Class == JavaCollection && Arguments[0].Matches(shape.Element!),
        TypeKind.Map => Matches(shape) && Class is null,
        TypeKind.Array => Name == Array && Arguments[0].TakesItem(shape.Element!, derives),
        TypeKind.String or TypeKind.Instant => Name == shape.JavaName,
        TypeKind.Bean => Name == shape.JavaName || derives(shape.JavaName, Name),
        _ => Matches(shape),
    };

    /// <summary>Of an array. An <c>int[]</c> is no <c>Integer[]</c>, and no <c>Object[]</c> either.</summary>
    private bool TakesItem(TypeShape shape, Func<string, string, bool> derives) =>
        Boxed(Name) is null && Boxed(shape.JavaName) is null ? shape.Kind == TypeKind.Char ? Name == shape.JavaName : Takes(shape, derives) : Name == shape.JavaName;

    public override string ToString() => Name == Array ? $"{Arguments[0]}{Array}" : Arguments.Count == 0 ? Name : $"{Name}{(Class is null ? "" : $":{Class}")}<{string.Join(", ", Arguments)}>";

    /// <summary>The class of a primitive. Null for any other type.</summary>
    private static string? Boxed(string name) => name switch
    {
        "boolean" => "java.lang.Boolean",
        "byte" => "java.lang.Byte",
        "char" => "java.lang.Character",
        "double" => "java.lang.Double",
        "float" => "java.lang.Float",
        "int" => "java.lang.Integer",
        "long" => "java.lang.Long",
        "short" => "java.lang.Short",
        _ => null,
    };

    private static JavaType Parse(string text, ref int position)
    {
        var end = text.AsSpan(position).IndexOfAny("<>,[") is var length and >= 0 ? position + length : text.Length;
        var parts = text[position..end].Split(':');
        var type = new JavaType(parts[0], [], parts.Length == 2 ? parts[1] : null);
        position = end;
        if (type.Name.Length == 0 || parts.Length > 2)
        {
            throw new FormatException($"'{text}' is not a type");
        }

        if (Skip(text, "<", ref position))
        {
            var arguments = new List<JavaType>();
            do
            {
                arguments.Add(Parse(text, ref position));
            }
            while (Skip(text, ", ", ref position));

            type = Skip(text, ">", ref position) ? type with { Arguments = arguments } : throw new FormatException($"'{text}' is not a type");
        }

        if (type.Name switch { "list" or "set" => 1, "map" => 2, _ => type.Arguments.Count } != type.Arguments.Count)
        {
            throw new FormatException($"'{text}' has a collection with a wrong number of types");
        }

        while (Skip(text, Array, ref position))
        {
            type = new JavaType(Array, [type]);
        }

        return type;
    }

    private static bool Skip(string text, string part, ref int position)
    {
        if (string.CompareOrdinal(text, position, part, 0, part.Length) != 0)
        {
            return false;
        }

        position += part.Length;
        return true;
    }
}
