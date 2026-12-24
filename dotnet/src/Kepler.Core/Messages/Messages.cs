namespace Kepler.Messages;

/// <summary>A request without its arguments.</summary>
/// <param name="Correlation">Opaque bytes that the reply repeats. Java calls them the ACK.</param>
public sealed record RequestHead(
    ServiceKey Service,
    string Operation,
    ReadOnlyMemory<byte> Correlation,
    IReadOnlyDictionary<string, string?> Headers);

/// <summary>What a codec learns about a request without creating any object the peer names.</summary>
/// <param name="ArgumentTypes">
/// The Java type of each argument: the declared one if the peer sent it, else that of the value.
/// Null if the argument is a back-reference to an earlier value.
/// </param>
public sealed record ScannedRequest(RequestHead Head, IReadOnlyList<string?> ArgumentTypes);

/// <summary>A reply without its value.</summary>
public readonly record struct ReplyHead(ReadOnlyMemory<byte> Correlation, bool Succeeded);

/// <summary>A failure as it travels.</summary>
/// <param name="JavaType">The Java exception's binary name.</param>
/// <param name="Code">A stable code. Null from a Java node, and for a declared fault.</param>
/// <param name="Fault">The exception itself, if the operation declares it.</param>
public sealed record RemoteFailure(string JavaType, string? Message, string? Code = null, Exception? Fault = null)
{
    /// <summary>The exception that carries a failure the operation does not declare.</summary>
    public const string KeplerRemoteException = "com.kepler.KeplerRemoteException";

    /// <summary>
    /// Carries any failure of a generic call, whose caller has no other classes. With a <see cref="Fault"/>, it also names the
    /// types of that exception and holds its fields.
    /// </summary>
    public const string KeplerGenericException = "com.kepler.KeplerGenericException";

    /// <summary>Tells the caller which rules its arguments break.</summary>
    public const string KeplerValidateException = "com.kepler.KeplerValidateException";

    /// <summary>Whether an exception of this Java type can carry a <see cref="Code"/>. Others can have a field of that name with another meaning.</summary>
    public static bool HasCode(string javaType) => javaType is KeplerRemoteException or KeplerGenericException or KeplerValidateException;
}

/// <summary>
/// Bytes that are not a valid message, a value that does not fit its declared type, or a value that the wire format cannot carry.
/// </summary>
/// <param name="message">Often holds names that a peer has chosen, and always ends up in a log. The message of another exception, which it often is, can be null.</param>
public sealed class PayloadException(string message, Exception? inner = null) : Exception(PeerText.Shown(message ?? ""), inner);
