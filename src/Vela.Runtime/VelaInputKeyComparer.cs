using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Vela.Runtime;

/// <summary>
/// Compares numbers that arrive from outside the program, for use as the keys of a map. .NET hashes a number to itself, so
/// a client can choose keys that share one hash, and each insertion then compares all the previous ones. This hash depends
/// on a secret of the process: for any two keys, the probability of a collision is the same as with random ones
/// (multiply-shift hashing). .NET already protects text.
/// </summary>
internal sealed class VelaInputKeyComparer<TKey> : IEqualityComparer<TKey> where TKey : notnull
{
    /// <summary>Gets the comparer, or nothing for the types that need no protection.</summary>
    public static readonly VelaInputKeyComparer<TKey>? Instance =
        typeof(TKey) == typeof(int) || typeof(TKey) == typeof(uint) || typeof(TKey) == typeof(long) ? new() : null;

    // An odd multiplier keeps every bit of the key.
    private readonly ulong _secret = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(sizeof(ulong))) | 1;

    private VelaInputKeyComparer()
    {
    }

    public bool Equals(TKey? x, TKey? y) => EqualityComparer<TKey>.Default.Equals(x, y);

    public int GetHashCode(TKey key)
    {
        var bits = typeof(TKey) == typeof(long) ? Unsafe.BitCast<TKey, ulong>(key) : Unsafe.BitCast<TKey, uint>(key);
        return (int)((bits * _secret) >> 32);
    }
}
