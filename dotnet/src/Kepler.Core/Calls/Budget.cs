using System.Globalization;
using Kepler.Registry;

namespace Kepler.Calls;

/// <summary>
/// Tells a provider how much time a call has left. The clocks of the nodes need not agree. The header names the instance that it
/// is meant for: Java nodes pass on every header that they do not know, and what was left then is not what is left later.
/// </summary>
internal static class Budget
{
    public const string Header = "kepler.budget";
    private const char Separator = ';';

    /// <summary>Rounded up, so that the caller is the first to know when it ends.</summary>
    public static string For(InstanceId instance, Deadline deadline) =>
        string.Create(CultureInfo.InvariantCulture, $"{(long)Math.Ceiling(deadline.Left.TotalMilliseconds)}{Separator}{instance.Sid}");

    /// <param name="sid">Of this node.</param>
    /// <returns>Null if there is none for this node.</returns>
    public static Deadline? From(IReadOnlyDictionary<string, string?> headers, string sid, TimeProvider time) =>
        headers.GetValueOrDefault(Header) is { } budget
        && budget.IndexOf(Separator, StringComparison.Ordinal) is > 0 and var end
        && budget.AsSpan(end + 1).SequenceEqual(sid)
        && long.TryParse(budget.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            ? new Deadline(TimeSpan.FromMilliseconds(Math.Min(milliseconds, int.MaxValue)), time)
            : null;
}
