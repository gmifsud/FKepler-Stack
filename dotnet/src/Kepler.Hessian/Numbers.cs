using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Conversions between .NET values and the form Java gives them on the wire.</summary>
internal static class Numbers
{
    /// <summary>
    /// The most bytes in the magnitude of a BigInteger. Any number of references can share one, and each use as a key
    /// takes time in proportion to its size.
    /// </summary>
    public const int MaxMagnitude = 1024;

    /// <summary>Java encodes a LocalDateTime as if it were a clock reading in this zone, whatever the real zone is.</summary>
    private static readonly TimeSpan LocalDateTimeOffset = TimeSpan.FromHours(8);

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
}
