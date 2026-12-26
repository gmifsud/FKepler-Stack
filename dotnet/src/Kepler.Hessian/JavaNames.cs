using System.Collections.Frozen;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Java names that have a meaning on the wire.</summary>
internal static class JavaNames
{
    public const string BigDecimal = "java.math.BigDecimal";
    public const string BigInteger = "java.math.BigInteger";
    public const string LocalDateTime = "java.time.LocalDateTime";
    public const string ArrayList = "java.util.ArrayList";
    public const string HashMap = "java.util.HashMap";
    public const string HashSet = "java.util.HashSet";

    /// <summary>The class of an array starts with this.</summary>
    public const char Array = '[';

    /// <summary>Java's limit.</summary>
    private const int MaxDimensions = 255;

    public const string StackTrace = "[java.lang.StackTraceElement";

    /// <summary>The field of BigDecimal, LocalDateTime and the SQL dates.</summary>
    public const string ValueField = "value";

    /// <summary>The field of an enum.</summary>
    public const string NameField = "name";

    public const string MessageField = "detailMessage";
    public const string CodeField = "code";
    public const string StackTraceField = "stackTrace";

    /// <summary>Whether every Java exception has the field. A .NET exception has its own counterparts.</summary>
    public static bool IsOfThrowable(string field) => field is MessageField or StackTraceField or "cause" or "suppressedExceptions";

    // Of KeplerGenericException
    public const string ClassesField = "classes";
    public const string FieldsField = "fields";

    public const string SignField = "signum";
    public const string MagnitudeField = "mag";

    /// <summary>The field of the handles.</summary>
    public const string HandleField = "_value";

    // Hessian 2 sends a boxed Byte, Short or Float as an object of these classes. Kepler repackaged Hessian, so the prefix is on the wire
    public const string ByteHandle = Relocated + "ByteHandle";
    public const string ShortHandle = Relocated + "ShortHandle";
    public const string FloatHandle = Relocated + "FloatHandle";

    private const string Relocated = "com.kepler." + Original;
    private const string Original = "com.caucho.hessian.io.";

    private static readonly FrozenDictionary<string, WellKnown> WellKnownTypes = new Dictionary<string, WellKnown>
    {
        [BigDecimal] = WellKnown.Decimal,
        [BigInteger] = WellKnown.BigInteger,
        [LocalDateTime] = WellKnown.LocalDateTime,
        ["java.sql.Date"] = WellKnown.Instant,
        ["java.sql.Time"] = WellKnown.Instant,
        ["java.sql.Timestamp"] = WellKnown.Instant,
        [ByteHandle] = WellKnown.SByte,
        [ShortHandle] = WellKnown.Int16,
        [FloatHandle] = WellKnown.Single,
        [Original + "ByteHandle"] = WellKnown.SByte,
        [Original + "ShortHandle"] = WellKnown.Int16,
        [Original + "FloatHandle"] = WellKnown.Single,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Objects that stand for a scalar.</summary>
    public enum WellKnown
    {
        None,
        SByte,
        Int16,
        Single,
        Decimal,
        BigInteger,
        Instant,
        LocalDateTime,
    }

    public static WellKnown Find(string javaName) => WellKnownTypes.GetValueOrDefault(javaName);

    /// <summary>The binary name of the type that Hessian calls <paramref name="listType"/>.</summary>
    public static string FromListType(string listType)
    {
        if (listType.Length == 0)
        {
            return ArrayList;
        }

        // The peer chooses this name, so it must not decide how deep this method recurses
        var dimensions = listType.AsSpan().IndexOfAnyExcept(Array);
        if (dimensions is < 0 or > MaxDimensions)
        {
            throw new PayloadException("A list has an impossible type");
        }

        return dimensions == 0 ? listType : listType[..dimensions] + listType[dimensions..] switch
        {
            "boolean" => "Z",
            "byte" => "B",
            "double" => "D",
            "float" => "F",
            "int" => "I",
            "long" => "J",
            "short" => "S",
            "string" => "Ljava.lang.String;",
            "object" => "Ljava.lang.Object;",
            "date" => "Ljava.util.Date;",
            var item => $"L{item};",
        };
    }

    /// <summary>The name that a Hessian list uses for an array of the given items.</summary>
    public static string ArrayOf(TypeShape item) => Array + item switch
    {
        // A byte[] is not a list by itself, so it has no items
        { Kind: TypeKind.Bytes } => Array + "byte",
        { Kind: TypeKind.Array } => ArrayOf(item.Element!),
        { Kind: TypeKind.String } => "string",
        { Kind: TypeKind.Any } => "object",
        { Kind: TypeKind.Instant } => "date",
        _ => item.JavaName,
    };
}
