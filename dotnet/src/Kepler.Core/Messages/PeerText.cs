namespace Kepler.Messages;

/// <summary>Text that a peer has chosen, before anyone has checked who it is.</summary>
public static class PeerText
{
    private const int MaxShown = 300;

    /// <summary>For a message or a log: it can neither fill it nor forge a line of it.</summary>
    public static string Shown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Create(Math.Min(text.Length, MaxShown), text, (shown, all) =>
        {
            for (var at = 0; at < shown.Length; at++)
            {
                shown[at] = char.IsControl(all[at]) ? '?' : all[at];
            }
        });
    }
}
