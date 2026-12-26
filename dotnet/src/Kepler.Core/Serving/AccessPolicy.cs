using System.Security.Cryptography;
using System.Text;
using Kepler.Calls;

namespace Kepler.Serving;

/// <summary>Who may call a service. Decided from the peer and the headers alone, before any argument is created (SEC-002).</summary>
public sealed record AccessPolicy
{
    public static AccessPolicy Open { get; } = new();

    /// <summary>What a caller must send, by header. Empty for nothing.</summary>
    public IReadOnlyDictionary<string, string> Credentials { get; init; } = new Dictionary<string, string>();

    /// <summary>Headers that can hold a secret although this service does not ask for it.</summary>
    public IReadOnlyCollection<string> Secrets { get; init; } = [];

    /// <summary>Whether a peer is refused, whatever it sends. Null if none is.</summary>
    public Func<string, bool>? Refuses { get; init; }

    /// <summary>Whether a header must not go on to the nodes that the service calls.</summary>
    public bool Withholds(string header) => Credentials.ContainsKey(header) || Secrets.Contains(header);

    /// <returns>Null if the call may go on.</returns>
    public FailureCode? Check(string peer, IReadOnlyDictionary<string, string?> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (Refuses?.Invoke(peer) == true)
        {
            return FailureCode.PermissionDenied;
        }

        foreach (var (header, expected) in Credentials)
        {
            if (!IsSame(expected, headers.GetValueOrDefault(header)))
            {
                return FailureCode.Unauthenticated;
            }
        }

        return null;
    }

    /// <summary>Takes the same time wherever the two differ. Hashing hides the length, too.</summary>
    private static bool IsSame(string expected, string? actual) =>
        actual is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
}
