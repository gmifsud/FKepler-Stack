using System.Globalization;
using System.Numerics;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Conversions between .NET values and the form Java gives them on the wire.</summary>
internal static class Numbers
{
    private const int MaxScale = 28;

    /// <summary>More than this many characters cannot be a sensible decimal. Keeps parsing cheap.</summary>
    private const int MaxText = 128;

    /// <summary>
    /// The most bytes in the magnitude of a BigInteger. Any number of references can share one, and each use as a key
    /// takes time in proportion to its size.
    /// </summary>
    public const int MaxMagnitude = 1024;

    /// <summary>Java encodes a LocalDateTime as if it were a clock reading in this zone, whatever the real zone is.</summary>
    private static readonly TimeSpan LocalDateTimeOffset = TimeSpan.FromHours(8);

    private static readonly BigInteger DecimalLimit = BigInteger.One << 96;

    /// <summary>Reads what <c>BigDecimal.toString</c> writes. Fails rather than round.</summary>
    public static decimal ParseDecimal(string text)
    {
        var exponentAt = text.IndexOfAny(['e', 'E']);
        var mantissa = exponentAt < 0 ? text : text[..exponentAt];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        if (text.Length > MaxText
            || !BigInteger.TryParse(point < 0 ? mantissa : mantissa.Remove(point, 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var digits)
            || !TryExponent(exponentAt < 0 ? "0" : text[(exponentAt + 1)..], out var exponent))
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

    public static DateTime LocalDateTime(long milliseconds) =>
        DateTime.SpecifyKind((DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) + LocalDateTimeOffset).UtcDateTime, DateTimeKind.Unspecified);

    public static long LocalDateTime(DateTime value)
    {
        var milliseconds = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), LocalDateTimeOffset).ToUnixTimeMilliseconds();
        return milliseconds >= 0 || milliseconds % 1000 == 0
            ? milliseconds
            : throw new PayloadException("Java cannot read a LocalDateTime before 1970-01-01T08:00 that has a fraction of a second");
    }

    public static PayloadException TooLarge() => new($"A BigInteger has more than {MaxMagnitude * 8} bits");

    private static bool TryExponent(string text, out int exponent) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent);
}
