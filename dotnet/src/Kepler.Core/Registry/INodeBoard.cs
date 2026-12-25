namespace Kepler.Registry;

/// <summary>Where nodes show what they are and how they are configured, for operators and their tools.</summary>
public interface INodeBoard
{
    /// <summary>
    /// Shows this until the board is disposed, whatever happens to the connection. Returns at once: a board that cannot be
    /// reached keeps nobody from working. What is shown for the same sid later takes its place.
    /// </summary>
    /// <param name="settings">Without secrets, because everyone can read it.</param>
    void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings);
}

/// <summary>What a node is.</summary>
/// <param name="Sid">Its name in the registry and on the board.</param>
/// <param name="Port">Zero if it provides nothing.</param>
/// <param name="Facts">More about it, under Java's names. Texts, <see cref="int"/> and <see cref="long"/>.</param>
public sealed record NodeStatus(string Sid, string ProcessId, string Host, int Port, string Group, string Application, IReadOnlyDictionary<string, object> Facts);
