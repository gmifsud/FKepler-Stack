using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;
using Kepler.Contracts;

namespace Kepler.Testing;

/// <summary>Makes random values of any type in a catalogue, and compares values by content.</summary>
public static class Values
{
    private const int MaxDepth = 2;

    /// <summary>A value that survives both formats, with nothing that Java or Hessian 2 is known to change.</summary>
    /// <param name="keepsSmallTypes">Whether the format keeps the type of a byte, short or float in a place for any object. Hessian 1 does not.</param>
    public static object? Random(TypeShape shape, Random random, bool keepsSmallTypes, int depth = 0)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(random);
        if (shape.AllowsNull && random.Next(6) == 0)
        {
            return null;
        }

        return shape.Kind switch
        {
            TypeKind.Boolean => random.Next(2) == 0,
            TypeKind.SByte => (sbyte)random.Next(-128, 128),
            TypeKind.Int16 => (short)random.Next(short.MinValue, short.MaxValue + 1),
            TypeKind.Int32 => (int)Integer(random, 31),
            TypeKind.Int64 => Integer(random, 63),
            TypeKind.Single => (float)Double(random),
            TypeKind.Double => Double(random),
            TypeKind.Char => (char)random.Next(char.MaxValue + 1),
            TypeKind.String => Text(random),
            TypeKind.Bytes => Bytes(random, random.Next(20)),
            // Zero has a scale too
            TypeKind.Decimal => new decimal(random.Next(), random.Next(), random.Next(3) == 0 ? random.Next() : 0, random.Next(2) == 0, (byte)random.Next(29)),
            TypeKind.BigInteger => new BigInteger(Bytes(random, random.Next(1, 30))),
            TypeKind.Instant => DateTimeOffset.FromUnixTimeMilliseconds(random.NextInt64(-62_135_596_800_000, 253_402_300_799_999)),
            // Whole seconds: Java shrinks a fraction (KP-WIRE-10)
            TypeKind.LocalDateTime => new DateTime(1, 1, 2, 0, 0, 0, DateTimeKind.Unspecified).AddSeconds(random.NextInt64(300_000_000_000)),
            TypeKind.Enum => random.GetItems(shape.EnumNames.Keys.ToArray(), 1)[0],
            TypeKind.Any => Any(random, keepsSmallTypes),
            TypeKind.Bean => Bean(shape, random, keepsSmallTypes, depth),
            _ => Collection(shape, random, keepsSmallTypes, depth),
        };
    }

    /// <summary>The content of a value as text. Equal text means equal values.</summary>
    public static string Describe(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        char unit => $"'{(int)unit}'",
        float or double => ((IFormattable)value).ToString("R", CultureInfo.InvariantCulture) + value.GetType().Name[0],
        decimal number => number.ToString(CultureInfo.InvariantCulture) + "m",
        DateTime local => local.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset instant => instant.ToUnixTimeMilliseconds() + "ms",
        IDictionary map => $"{{{string.Join(", ", map.Keys.Cast<object>().Select(key => $"{Describe(key)}={Describe(map[key])}").Order(StringComparer.Ordinal))}}}",
        ISet<string> set => $"<{string.Join(", ", set.Order(StringComparer.Ordinal))}>",
        IEnumerable list => $"[{string.Join(", ", list.Cast<object?>().Select(Describe))}]",
        Order or Everything => $"{value.GetType().Name}({string.Join(", ", value.GetType().GetProperties().Select(property => $"{property.Name}={Describe(property.GetValue(value))}"))})",
        _ => $"{Convert.ToString(value, CultureInfo.InvariantCulture)}:{value.GetType().Name}",
    };

    private static object Any(Random random, bool keepsSmallTypes) => random.Next(keepsSmallTypes ? 10 : 7) switch
    {
        0 => (int)Integer(random, 31),
        1 => Integer(random, 63),
        2 => Text(random),
        3 => new List<object?> { 1, "x", null },
        4 => OrderState.Paid,
        5 => Bytes(random, 3),
        6 => Order.Sample(),
        7 => (sbyte)random.Next(-128, 128),
        8 => (short)random.Next(short.MinValue, short.MaxValue + 1),
        _ => random.NextSingle(),
    };

    private static object Bean(TypeShape shape, Random random, bool keepsSmallTypes, int depth)
    {
        var bean = shape.Create!();
        foreach (var member in shape.Members)
        {
            // Stops a bean that contains itself
            var value = depth >= MaxDepth && member.Shape.AllowsNull ? null : Random(member.Shape, random, keepsSmallTypes, depth + 1);
            member.SetValue(bean, value);
        }

        return bean;
    }

    private static object Collection(TypeShape shape, Random random, bool keepsSmallTypes, int depth)
    {
        // Crosses the limit of seven items for the short form
        var count = random.Next(4) == 0 ? random.Next(20) : random.Next(3);
        var collection = shape.Collection!.Create(count);
        for (var index = 0; index < count; index++)
        {
            object? key = index;
            if (shape.Key is not null)
            {
                while ((key = Random(shape.Key, random, keepsSmallTypes)) is null)
                {
                }
            }

            var item = Random(shape.Element!, random, keepsSmallTypes, depth + 1);
            shape.Collection.Add(collection, key, shape.Kind == TypeKind.Set ? item ?? "" : item);
        }

        return collection;
    }

    /// <summary>Spreads over all magnitudes, because each has its own form.</summary>
    private static long Integer(Random random, int bits)
    {
        var magnitude = random.NextInt64() >> random.Next(63 - bits, 64);
        return random.Next(2) == 0 ? magnitude : ~magnitude;
    }

    private static double Double(Random random) => random.Next(6) switch
    {
        0 => random.Next(-3, 4),
        1 => random.Next(-40_000, 40_000),
        2 => random.Next(-1_000_000, 1_000_000) / 1000.0,
        3 => (float)random.NextDouble() * 1e30f,
        4 => double.NaN,
        _ => random.NextSingle(),
    };

    private static byte[] Bytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private static string Text(Random random)
    {
        string[] parts = ["a", "é", "\u4e2d", "\U0001F600", "\0", "\n", "Z", "\ud83d"];
        var text = new StringBuilder();
        for (var left = random.Next(8) == 0 ? random.Next(2000) : random.Next(6); left > 0; left--)
        {
            text.Append(random.GetItems(parts, 1)[0]);
        }

        return text.ToString();
    }
}
