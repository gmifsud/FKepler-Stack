using System.Collections.Concurrent;
using Kepler.Messages;

namespace Kepler.Contracts;

/// <summary>How a payload and the registered type that it is read as differ.</summary>
public enum MismatchKind
{
    /// <summary>The payload has a field that the type lacks. What it has is lost.</summary>
    UnknownField,

    /// <summary>The type has a field that the payload lacks. It keeps its default.</summary>
    MissingField,

    /// <summary>The payload has an object of a class that is not registered. What that class adds is lost.</summary>
    UnknownClass,
}

/// <param name="Type">The registered type.</param>
/// <param name="Name">The Java name of the field or class. If a peer has chosen it, it is safe to show.</param>
public sealed record ContractMismatch(MismatchKind Kind, TypeShape Type, string Name);

/// <summary>Port: hears of what gets lost because a contract and a provider do not agree. Nobody else would notice.</summary>
public interface IContractObserver
{
    /// <summary>Told once for each mismatch, however many payloads have it.</summary>
    void Mismatched(ContractMismatch mismatch);

    /// <summary>There were so many that no more are reported.</summary>
    void TooManyMismatches();
}

/// <summary>Tells an observer of each mismatch once. Safe for concurrent use.</summary>
public sealed class ContractDrift(IContractObserver observer)
{
    /// <summary>Peers choose names, so without a limit they could fill the memory and the log.</summary>
    public const int MaxMismatches = 200;

    private const int MaxName = 200;

    private readonly ConcurrentDictionary<(MismatchKind, TypeShape, string), byte> _known = new();
    private int _count;

    public void Report(MismatchKind kind, TypeShape type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        var key = (kind, type, name.Length <= MaxName ? name : name[..MaxName]);
        if (Volatile.Read(ref _count) > MaxMismatches || _known.ContainsKey(key) || !_known.TryAdd(key, 0))
        {
            return;
        }

        var count = Interlocked.Increment(ref _count);
        if (count <= MaxMismatches)
        {
            Tell(new ContractMismatch(kind, type, PeerText.Shown(key.Item3)));
        }
        else if (count == MaxMismatches + 1)
        {
            Tell(null);
        }
    }

    private void Tell(ContractMismatch? mismatch)
    {
        try
        {
            if (mismatch is null)
            {
                observer.TooManyMismatches();
            }
            else
            {
                observer.Mismatched(mismatch);
            }
        }
#pragma warning disable CA1031 // The observer is where this is reported, so there is nobody left to tell. The result matters more
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
