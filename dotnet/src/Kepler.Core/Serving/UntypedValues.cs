using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Serving;

/// <summary>
/// Turns the values of one generic call into the types that an operation declares. Its caller has no such types, and sends
/// lists, maps, numbers and text instead. See docs/dotnet-port/wire-contract.md § Generic calls.
/// </summary>
/// <param name="zone">The time zone of a date that comes as text.</param>
/// <param name="dateFormat">The .NET format of such a date.</param>
/// <param name="maxObjects">As for reading, and for the same reason: one value can be wanted as several types.</param>
internal sealed class UntypedValues(TimeZoneInfo zone, string dateFormat, int maxObjects = 1_000_000)
{
    /// <summary>As for reading. A reference can lead deeper than the request itself nests, so the reader's limit does not cover this.</summary>
    private const int MaxDepth = 128;

    /// <summary>More digits than the largest BigInteger that may cross the wire has. Keeps parsing cheap.</summary>
    private const int MaxDigits = 2500;

    /// <summary>
    /// The largest BigInteger that becomes text or another number. On the wire, many can share their digits, and each would
    /// then get its own copy as text.
    /// </summary>
    private const int MaxShownBytes = 32;

    /// <summary>A decimal with all its digits, a sign and a point is hardly longer.</summary>
    private const int MaxCheapText = 32;

    // What each value has become, so that a shared one stays shared. Without it, thirty lists that each hold the previous one twice would take a billion steps
    private readonly Dictionary<(object Value, TypeShape Target), object> _known = new(new ByIdentity());
    // The same for the text of a number, which can be much longer than the reference that leads to it
    private readonly Dictionary<object, string> _texts = new(ReferenceEqualityComparer.Instance);
    // Null as long as it is about the value itself
    private readonly Step?[] _path = new Step?[MaxDepth];
    private string _root = "";
    private int _depth;

    /// <summary>Where a value is within the one that contains it.</summary>
    private readonly record struct Step(string? Name, int Index);

    /// <param name="root">What to call the value in a message.</param>
    /// <exception cref="RefusedCallException">It does not fit.</exception>
    public object? Convert(object? value, TypeShape target, string root)
    {
        (_root, _depth) = (root, 0);
        try
        {
            return Convert(value, target);
        }
        // Creating a bean runs code of its type, which can throw anything. The message can hold what the caller must not see
        catch (Exception failure) when (failure is not (RefusedCallException or OutOfMemoryException))
        {
            throw new RefusedCallException(FailureCode.InvalidArgument, $"{Place()} cannot be created", failure);
        }
    }

    private object? Convert(object? value, TypeShape target)
    {
        if (value is null)
        {
            return target.AllowsNull ? null : throw Mismatch(value, target);
        }

        return target.Kind switch
        {
            TypeKind.Any => value,
            TypeKind.Boolean => value is bool ? value : IsText(value, "true") ? true : IsText(value, "false") ? false : throw Mismatch(value, target),
            TypeKind.SByte => (sbyte)Whole(value, target, sbyte.MinValue, sbyte.MaxValue),
            TypeKind.Int16 => (short)Whole(value, target, short.MinValue, short.MaxValue),
            TypeKind.Int32 => (int)Whole(value, target, int.MinValue, int.MaxValue),
            TypeKind.Int64 => Whole(value, target, long.MinValue, long.MaxValue),
            // From its text, as Java does, because a float must not go through a double
            TypeKind.Single => value is float ? value : float.TryParse(NumberText(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : throw Mismatch(value, target),
            TypeKind.Double => value is double ? value : double.TryParse(NumberText(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : throw Mismatch(value, target),
            TypeKind.Decimal => value is decimal ? value : Decimal(value, target),
            TypeKind.BigInteger => value is BigInteger ? value
                : NumberText(value) is { Length: <= MaxDigits } text && BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number
                : throw Mismatch(value, target),
            TypeKind.Char => value is string { Length: 1 } text ? text[0] : throw Mismatch(value, target),
            TypeKind.String => value is bool flag ? (flag ? "true" : "false") : NumberText(value) ?? throw Mismatch(value, target),
            TypeKind.Instant => value is DateTimeOffset ? value : Instant(value, target),
            TypeKind.Enum => value is Enum && target.EnumNames.ContainsKey(value) ? value : value is string name && target.EnumValues.TryGetValue(name, out var member) ? member : throw Mismatch(value, target),
            TypeKind.Bytes when value is byte[] => value,
            TypeKind.LocalDateTime => value is DateTime ? value : throw Mismatch(value, target),
            TypeKind.Bean or TypeKind.Fault when target.Type.IsInstanceOfType(value) => value,
            _ => Container(value, target),
        };
    }

    private long Whole(object? value, TypeShape target, long min, long max)
    {
        long? whole = value is sbyte or short or int or long ? System.Convert.ToInt64(value, CultureInfo.InvariantCulture)
            : long.TryParse(NumberText(value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed
            : null;
        return whole >= min && whole <= max ? whole.Value : throw Mismatch(value, target);
    }

    private object Decimal(object value, TypeShape target)
    {
        // A field name that becomes a key comes back with every object of its class, and long text takes long to parse
        var isLong = value is string { Length: > MaxCheapText };
        if (isLong && _known.TryGetValue((value, target), out var known))
        {
            return known;
        }

        try
        {
            object number = JavaText.ParseDecimal(NumberText(value) ?? throw Mismatch(value, target));
            return isLong ? _known[(value, target)] = number : number;
        }
        catch (PayloadException)
        {
            throw Mismatch(value, target);
        }
    }

    private DateTimeOffset Instant(object value, TypeShape target)
    {
        long? milliseconds = value is sbyte or short or int or long ? System.Convert.ToInt64(value, CultureInfo.InvariantCulture)
            : value is string digits && long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed
            : null;
        return milliseconds is { } since ? DateTimeOffset.FromUnixTimeMilliseconds(since)
            : value is string text && DateTime.TryParseExact(text, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) ? new DateTimeOffset(local, zone.GetUtcOffset(local))
            : throw Mismatch(value, target);
    }

    private static bool IsText(object value, string expected) => value is string text && text.Equals(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>Text, or a number as Java writes it. Null for anything else.</summary>
    private string? NumberText(object? value) => value switch
    {
        string text => text,
        double number => JavaText.Of(number),
        float number => JavaText.Of(number),
        BigInteger number when number.GetByteCount() > MaxShownBytes => null,
        decimal or BigInteger => CollectionsMarshal.GetValueRefOrAddDefault(_texts, value, out _) ??= Text(value),
        sbyte or short or int or long => Text(value),
        _ => null,
    };

    private static string Text(object number) => number is decimal small ? JavaText.Of(small) : ((IFormattable)number).ToString(null, CultureInfo.InvariantCulture);

    private object Container(object value, TypeShape target)
    {
        if (_known.TryGetValue((value, target), out var known))
        {
            return known;
        }

        if (_depth == MaxDepth)
        {
            throw new RefusedCallException(FailureCode.InvalidArgument, $"The arguments nest more than {MaxDepth} deep");
        }

        if (_known.Count >= maxObjects)
        {
            throw new RefusedCallException(FailureCode.InvalidArgument, $"The arguments hold more than {maxObjects} objects");
        }

        _path[_depth++] = null;
        var result = (target.Kind, value) switch
        {
            (TypeKind.Array or TypeKind.List or TypeKind.Set, List<object?> items) => Items(items, target),
            (TypeKind.Bytes, List<object?> items) => Bytes(items, target),
            (TypeKind.Map, IDictionary map) => Map(map, target),
            (TypeKind.Bean, IDictionary fields) => Bean(fields, target),
            _ => throw Mismatch(value, target),
        };
        _depth--;
        return result;
    }

    private object Items(List<object?> items, TypeShape target)
    {
        // Known before it is filled, because it can contain itself
        var collection = _known[(items, target)] = target.Collection!.Create(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            _path[_depth - 1] = new Step(null, index);
            target.Collection.Add(collection, index, Convert(items[index], target.Element!));
        }

        return collection;
    }

    private byte[] Bytes(List<object?> items, TypeShape target)
    {
        var bytes = new byte[items.Count];
        _known[(items, target)] = bytes;
        for (var index = 0; index < bytes.Length; index++)
        {
            _path[_depth - 1] = new Step(null, index);
            bytes[index] = unchecked((byte)Whole(items[index], target, sbyte.MinValue, sbyte.MaxValue));
        }

        return bytes;
    }

    private object Map(IDictionary map, TypeShape target)
    {
        var result = _known[(map, target)] = target.Collection!.Create(map.Count);
        foreach (DictionaryEntry entry in map)
        {
            _path[_depth - 1] = new Step("(key)", 0);
            var key = Convert(entry.Key, target.Key!);
            _path[_depth - 1] = new Step("(value)", 0);
            target.Collection.Add(result, key, Convert(entry.Value, target.Element!));
        }

        return result;
    }

    private object Bean(IDictionary fields, TypeShape target)
    {
        var bean = _known[(fields, target)] = target.Create!();
        foreach (var member in target.Members)
        {
            // Like Java, leaves a field as it is for null, and ignores fields that the type does not have
            if (fields[member.JavaName] is { } value)
            {
                _path[_depth - 1] = new Step(member.JavaName, 0);
                member.SetValue(bean, Convert(value, member.Shape));
            }
        }

        return bean;
    }

    /// <summary>Says where, but not what: the value can be a secret, and the message goes to a log.</summary>
    private RefusedCallException Mismatch(object? value, TypeShape target)
    {
        var kind = value switch
        {
            null => "null",
            string => "text",
            bool => "a boolean",
            sbyte or short or int or long or float or double or decimal or BigInteger => "a number",
            DateTimeOffset or DateTime => "a date",
            byte[] => "binary",
            List<object?> => "a list",
            IDictionary => "a map",
            _ => "an object",
        };
        return new RefusedCallException(FailureCode.InvalidArgument, $"{Place()} is {kind}, which does not fit {target.JavaName}");
    }

    private string Place()
    {
        var place = new StringBuilder(_root);
        for (var at = 0; at < _depth; at++)
        {
            if (_path[at] is not { } step)
            {
                continue;
            }

            _ = step.Name is null ? place.Append(CultureInfo.InvariantCulture, $"[{step.Index}]") : place.Append('.').Append(step.Name);
        }

        return $"{place}";
    }

    private sealed class ByIdentity : IEqualityComparer<(object Value, TypeShape Target)>
    {
        public bool Equals((object Value, TypeShape Target) x, (object Value, TypeShape Target) y) => ReferenceEquals(x.Value, y.Value) && ReferenceEquals(x.Target, y.Target);

        public int GetHashCode((object Value, TypeShape Target) key) => HashCode.Combine(RuntimeHelpers.GetHashCode(key.Value), RuntimeHelpers.GetHashCode(key.Target));
    }
}
