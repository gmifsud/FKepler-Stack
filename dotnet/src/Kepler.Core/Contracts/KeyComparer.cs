using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Kepler.Contracts;

/// <summary>
/// Compares keys as .NET does, but with a hash that a peer cannot predict. .NET's own hash of a number is no secret, so a peer
/// could send keys that all collide, and each insertion would then compare with all the others.
/// </summary>
/// <remarks>
/// <see cref="HashCode"/> is not enough. It only adds its secret, so values that are combined can be chosen to cancel each other out.
/// The hash of text is a keyed one that is made for this. A class that defines its own equality keeps its own hash.
/// Where any <see cref="object"/> can be a key, though, the peer chooses the class. Its own comparison may never end for an object that
/// contains itself, so there each such object equals only itself.
/// </remarks>
internal sealed class KeyComparer<T> : IEqualityComparer<T>
{
    /// <summary>Enough for every type here except a large <see cref="BigInteger"/>.</summary>
    private const int UsualSize = 16;

    public static KeyComparer<T> Instance { get; } = new();

    public bool Equals(T? x, T? y) => IsChosenByPeer(x) ? ReferenceEquals(x, y) : EqualityComparer<T>.Default.Equals(x, y);

    public int GetHashCode(T key) => key switch
    {
        null => 0,
        long number => Hash(number),
        // 0.0 equals -0.0, and every NaN equals every other
        double number => Hash(BitConverter.DoubleToInt64Bits(number == 0 ? 0 : double.IsNaN(number) ? double.NaN : number)),
        // 1.0 equals 1.00. Dividing by a one with every digit removes the trailing zeros. 0 equals -0
        decimal number => Hash(number == 0 ? 0 : number / 1.0000000000000000000000000000m),
        DateTimeOffset instant => Hash(instant.UtcTicks),
        DateTime local => Hash(local.Ticks),
        BigInteger number => Hash(number),
        _ when IsChosenByPeer(key) => RuntimeHelpers.GetHashCode(key),
        // At most 32 bits, or text, or the hash of the class itself
        _ => Hash(key.GetHashCode()),
    };

    private static bool IsChosenByPeer(T? key) => typeof(T) == typeof(object) && key is not (null or string or ValueType);

    private static int Hash<TValue>(TValue value) where TValue : unmanaged =>
        string.GetHashCode(MemoryMarshal.Cast<TValue, char>(MemoryMarshal.CreateReadOnlySpan(ref value, 1)));

    private static int Hash(BigInteger number)
    {
        // An even size, because the bytes are hashed in pairs
        var size = (number.GetByteCount() + 1) & ~1;
        var bytes = size <= UsualSize ? stackalloc byte[size] : new byte[size];
        bytes.Clear();
        number.TryWriteBytes(bytes, out _);
        return string.GetHashCode(MemoryMarshal.Cast<byte, char>(bytes));
    }
}
