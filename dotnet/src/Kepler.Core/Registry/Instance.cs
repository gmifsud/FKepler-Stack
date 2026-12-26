namespace Kepler.Registry;

/// <summary>
/// Identifies one process that provides services. Java compares only host, process and port. The port compares
/// <paramref name="Sid"/> too, so a restarted container is a new instance even if it keeps the other three.
/// </summary>
/// <param name="ProcessId">Unique for each process start. Not necessarily the operating system's number.</param>
/// <param name="Sid">The node's name in Java's status and configuration trees. It can be configured, and so survive a restart.</param>
public sealed record InstanceId(string Host, int Port, string ProcessId, string Sid);

/// <summary>One service, as one process provides it.</summary>
public sealed record Instance(ServiceKey Service, InstanceId Id)
{
    /// <summary>Restricts which calls the instance receives. Empty for none.</summary>
    public string Tag { get; init; } = "";

    /// <summary>The share of calls that the instance receives. Zero while others have more than zero means none.</summary>
    public int Weight { get; init; }

    public string Location { get; init; } = "";

    /// <summary>What a caller must send if the instance checks tokens. Every reader of the registry can see it.</summary>
    public string Token { get; init; } = "";

    public string Application { get; init; } = "";

    public string Group { get; init; } = "";

    /// <summary>Leaves out the token, because this text goes to logs.</summary>
    public override string ToString() => $"{Service} at {Id.Host}:{Id.Port}";
}
