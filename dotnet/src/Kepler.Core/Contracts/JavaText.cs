using System.Globalization;
using System.Numerics;
using Kepler.Messages;

namespace Kepler.Contracts;

/// <summary>Numbers as Java writes them.</summary>
public static class JavaText
{
    private const int MaxScale = 28;

    /// <summary>More than this many characters cannot be a sensible decimal. Keeps parsing cheap.</summary>
    private const int MaxDecimal = 128;

    private static readonly BigInteger DecimalLimit = BigInteger.One << 96;

    /// <summary>
    /// The number as <c>Double.toString</c> writes it, such as <c>1.0</c> and <c>1.0E300</c>. A few numbers have other last digits
    /// in Java: the smallest is <c>4.9E-324</c> there and <c>5.0E-324</c> here. Both read as the same number.
    /// </summary>
    public static string Of(double value) => !double.IsFinite(value) ? OfSpecial(value) : Of(value.ToString("R", CultureInfo.InvariantCulture), Math.Abs(value));

    /// <summary>The same for <c>Float.toString</c>.</summary>
    public static string Of(float value) => !float.IsFinite(value) ? OfSpecial(value) : Of(value.ToString("R", CultureInfo.InvariantCulture), Math.Abs(value));

    /// <summary>What <c>BigDecimal.toString</c> gives, except for a number like <c>1E+3</c>: a <see cref="decimal"/> cannot tell it from 1000.</summary>
    public static string Of(decimal value)
    {
        const int SmallestPlain = -6;
        var plain = value.ToString(CultureInfo.InvariantCulture);
        var digits = plain.Replace(".", "", StringComparison.Ordinal).TrimStart('-').TrimStart('0') is { Length: > 0 } some ? some : "0";
        var exponent = digits.Length - 1 - value.Scale;
        return exponent >= SmallestPlain ? plain
            : string.Create(CultureInfo.InvariantCulture, $"{(value < 0 ? "-" : "")}{digits[0]}{(digits.Length > 1 ? "." + digits[1..] : "")}E{exponent}");
    }

    /// <summary>Reads what <c>BigDecimal.toString</c> writes. Fails rather than round.</summary>
    /// <exception cref="PayloadException">It is no number, or a <see cref="decimal"/> cannot hold it.</exception>
    public static decimal ParseDecimal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var exponentAt = text.IndexOfAny(['e', 'E']);
        var mantissa = exponentAt < 0 ? text : text[..exponentAt];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        if (text.Length > MaxDecimal
            || !BigInteger.TryParse(point < 0 ? mantissa : mantissa.Remove(point, 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var digits)
            || !int.TryParse(exponentAt < 0 ? "0" : text[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
        {
            throw new PayloadException("A BigDecimal is not a number");
        }

        var scale = (point < 0 ? 0 : mantissa.Length - point - 1) - (long)exponent;
        if (digits.IsZero)
        {
            return new decimal(0, 0, 0, false, (byte)Math.Clamp(scale, 0, MaxScale));
        }

        // Trailing zeros may take more room than a decimal has, without adding to the value
        for (; (scale > MaxScale || (scale > 0 && BigInteger.Abs(digits) >= DecimalLimit)) && digits % 10 == 0; scale--)
        {
            digits /= 10;
        }

        if (scale is < 0 and >= -MaxScale)
        {
            digits *= BigInteger.Pow(10, (int)-scale);
            scale = 0;
        }

        var magnitude = BigInteger.Abs(digits);
        if (scale is < 0 or > MaxScale || magnitude >= DecimalLimit)
        {
            throw new PayloadException("A BigDecimal has more digits than a decimal holds");
        }

        return new decimal((int)(uint)(magnitude & uint.MaxValue), (int)(uint)((magnitude >> 32) & uint.MaxValue), (int)(uint)(magnitude >> 64), digits.Sign < 0, (byte)scale);
    }

    private static string OfSpecial(double value) => double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity";

    /// <param name="shortest">The fewest digits that identify the number. .NET and Java disagree on where the exponent begins.</param>
    private static string Of(string shortest, double magnitude)
    {
        if (magnitude is 0 or (>= 1e-3 and < 1e7))
        {
            return shortest.Contains('.', StringComparison.Ordinal) ? shortest : shortest + ".0";
        }

        var sign = shortest[0] == '-' ? "-" : "";
        var exponentAt = shortest.IndexOf('E', StringComparison.Ordinal);
        var mantissa = shortest[sign.Length..(exponentAt < 0 ? shortest.Length : exponentAt)];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var all = mantissa.Replace(".", "", StringComparison.Ordinal);
        var digits = all.TrimStart('0');
        var exponent = (point < 0 ? mantissa.Length : point) - (all.Length - digits.Length) - 1
            + (exponentAt < 0 ? 0 : int.Parse(shortest.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        digits = digits.TrimEnd('0');
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{digits[0]}.{(digits.Length > 1 ? digits[1..] : "0")}E{exponent}");
    }
}
