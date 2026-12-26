using System.Globalization;
using System.Numerics;
using Kepler.Calls;

namespace Kepler.Interop.Tests;

/// <summary>Runs every case of <c>expected.tsv</c> through the .NET client, and prints the results as Table.java does.</summary>
internal sealed class ClientTable(IOracleService service, GenericClient generic)
{
    public static readonly ServiceKey Key = new("oracle.OracleService", "1.2.3", "cat");

    /// <summary>As in Table.java.</summary>
    private static readonly string[] TypesWithMessage = ["java.lang.IllegalStateException", "java.sql.SQLException", "oracle.OrderException", "com.kepler.KeplerRemoteException"];

    public async Task<IReadOnlyList<string>> RunAsync()
    {
        var order = Order.Sample();
        (string Name, Func<Task<object?>> Call)[] cases =
        [
            ("text", async () => await service.TextAsync("hi")),
            ("text-empty", async () => await service.TextAsync("")),
            ("text-null", async () => await service.TextAsync(null)),
            ("text-emoji", async () => await service.TextAsync("a\U0001F600b")),
            ("text-long", async () => Digest(await service.TextAsync(LongText()))),
            ("int", async () => await service.AddAsync(2, -3)),
            ("int-min", async () => await service.AddAsync(int.MinValue, 0)),
            ("long", async () => await service.LongAsync(long.MinValue + 1)),
            ("double", async () => await service.DoubleAsync(1.5)),
            ("double-large", async () => await service.DoubleAsync(1e300)),
            ("double-tenth", async () => await service.DoubleAsync(0.1)),
            ("boolean", async () => await service.BooleanAsync(true)),
            ("byte", async () => await service.ByteAsync(-7)),
            ("short", async () => await service.ShortAsync(-300)),
            ("float", async () => await service.FloatAsync(1.5f)),
            ("char", async () => await service.CharAsync('c')),
            ("byte-boxed", async () => await service.BoxedByteAsync(7)),
            ("short-boxed", async () => await service.BoxedShortAsync(300)),
            ("float-boxed", async () => await service.BoxedFloatAsync(1.5f)),
            ("float-null", async () => await service.BoxedFloatAsync(null)),
            ("char-boxed", async () => await service.BoxedCharAsync('c')),
            ("bytes", async () => await service.BytesAsync([0, 1, 255])),
            ("bigdecimal", async () => await service.BigDecimalAsync(-19.90m)),
            ("biginteger", async () => await service.BigIntegerAsync(BigInteger.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture))),
            ("date", async () => await service.DateAsync(DateTimeOffset.FromUnixTimeMilliseconds(1766448000123))),
            ("date-negative", async () => await service.DateAsync(DateTimeOffset.FromUnixTimeMilliseconds(-1))),
            ("localdatetime", async () => await service.LocalDateTimeAsync(new DateTime(2026, 1, 2, 3, 4, 5))),
            ("localdatetime-fraction", async () => await service.LocalDateTimeAsync(new DateTime(2026, 1, 2, 3, 4, 5, 123))),
            ("localdatetime-old-fraction", async () => await service.LocalDateTimeAsync(new DateTime(1960, 1, 2, 3, 4, 5, 123))),
            ("enum", async () => await service.StateAsync(OrderState.Paid)),
            ("array", async () => await service.ArrayAsync(["x", null, "y"])),
            ("list", async () => await service.ListAsync(["x", "y"])),
            ("set", async () => await service.SetAsync(new HashSet<string> { "x" })),
            ("map", async () => await service.MapAsync(new Dictionary<string, int> { ["a"] = 1 })),
            ("bean", async () => await service.OrderAsync(Order.Sample(), ["x", "y"])),
            ("shared-reference", async () => await service.SharedAsync(order, order)),
            ("overload-string", async () => await service.OverAsync("x")),
            ("overload-integer", async () => await service.OverAsync(7)),
            ("void", async () =>
            {
                await service.NothingAsync();
                return null;
            }),
            ("null-result", async () => await service.NullResultAsync()),
            ("undeclared-jdk", async () => await service.UndeclaredJdkAsync("bad")),
            ("undeclared-custom", async () => await service.UndeclaredCustomAsync("cust")),
            ("declared", async () => await service.DeclaredAsync("no-stock")),
            ("declared-with-cause", async () => await service.DeclaredWithCauseAsync("biz")),
            ("generic-array", () => generic.InvokeAsync(Key, "generic", ["java.lang.String", "int"], ["n", 5])),
            ("generic-map", () => generic.InvokeAsync(Key, "generic", new Dictionary<string, object?> { ["a"] = "n", ["b"] = 6 })),
        ];
        return await Task.WhenAll(cases.Select(async each => $"CASE {each.Name}\t{await ResultAsync(each.Call)}"));
    }

    private static async Task<string> ResultAsync(Func<Task<object?>> call)
    {
        try
        {
            return Text(await call());
        }
        catch (KeplerException failure) when (failure.Code != FailureCode.Unknown)
        {
            return $"THROW {failure.Code.ToWire()}";
        }
        catch (KeplerException failure)
        {
            return $"THROW {failure.RemoteType}{(TypesWithMessage.Contains(failure.RemoteType) ? $": {failure.Message.Trim()}" : "")}";
        }
        catch (OrderException failure)
        {
            return $"THROW oracle.OrderException: {failure.Message.Trim()}";
        }
    }

    private static string LongText() => string.Concat(Enumerable.Range(0, 32767).Select(index => (char)('a' + (index % 26)))) + "\U0001F600tail";

    /// <summary>The length and Java's hash code.</summary>
    private static string Digest(string? value) => $"{value!.Length}:{value.Aggregate(0, (hash, unit) => unchecked((31 * hash) + unit))}";

    /// <summary>What Java's <c>toString</c> gives.</summary>
    private static string Text(object? value) => value switch
    {
        null => "null",
        "" => "(empty)",
        string text => string.Concat(text.Select(unit => unit is >= ' ' and < '\x7f' ? $"{unit}" : $"\\u{(int)unit:x4}")),
        bool flag => flag ? "true" : "false",
        double.PositiveInfinity => "Infinity",
        double number => Number(number.ToString("R", CultureInfo.InvariantCulture)),
        float number => Number(number.ToString("R", CultureInfo.InvariantCulture)),
        byte[] bytes => $"[{string.Join(", ", bytes.Select(each => (sbyte)each))}]",
        DateTimeOffset instant => $"{instant.ToUnixTimeMilliseconds()}",
        DateTime local => LocalText(local),
        OrderState state => state == OrderState.Paid ? "PAID" : "NEW",
        IReadOnlyDictionary<string, int> map => $"{{{string.Join(", ", map.Select(entry => $"{entry.Key}={entry.Value}"))}}}",
        Order order => string.Join('|', order.Id, Text(order.Total), Text(order.State), Text(order.When), Text(order.Lines), Text(order.Quantities)),
        IEnumerable<object?> items => $"[{string.Join(", ", items.Select(item => item ?? "null"))}]",
        IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"No text for {value.GetType()}"),
    };

    private static string Number(string text) => text.Replace("E+", ".0E", StringComparison.Ordinal);

    /// <summary>Java prints as many groups of three digits as there are.</summary>
    private static string LocalText(DateTime local)
    {
        var fraction = local.ToString("fffffff", CultureInfo.InvariantCulture) + "00";
        while (fraction.EndsWith("000", StringComparison.Ordinal))
        {
            fraction = fraction[..^3];
        }

        return local.ToString("s", CultureInfo.InvariantCulture) + (fraction.Length > 0 ? $".{fraction}" : "");
    }
}
