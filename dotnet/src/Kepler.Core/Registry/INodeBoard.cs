namespace Kepler.Registry;

/// <summary>Port: where nodes show what they are and how they are configured, for operators and their tools, and where these change a node.</summary>
public interface INodeBoard
{
    /// <summary>
    /// Shows this until the board is disposed, whatever happens to the connection. Returns at once: a board that cannot be
    /// reached keeps nobody from working. What is shown for the same sid later takes its place.
    /// </summary>
    /// <param name="settings">Without secrets, because everyone can read it.</param>
    /// <param name="onPush">
    /// Gets what somebody who may do so has written in the place of <paramref name="settings"/>, and returns what is in force then.
    /// Called for one push at a time. It must return soon, and must not wait for the registry.
    /// </param>
    void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush);
}

/// <summary>What a node is.</summary>
/// <param name="Sid">Its name in the registry and on the board.</param>
/// <param name="Port">Zero if it provides nothing.</param>
/// <param name="Facts">More about it, under Java's names. Texts, <see cref="int"/> and <see cref="long"/>.</param>
public sealed record NodeStatus(string Sid, string ProcessId, string Host, int Port, string Group, string Application, IReadOnlyDictionary<string, object> Facts);
