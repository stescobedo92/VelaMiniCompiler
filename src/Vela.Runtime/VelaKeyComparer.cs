using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Compares the numbers, dates and identifiers that are the keys of a collection. .NET computes their hash without a
/// secret, so whoever sends the keys can choose many that share one, and each insertion then compares all the previous
/// ones. This hash depends on a secret of the process: for any two keys, the probability of a collision is about the same
/// as with random ones (multiply-shift hashing). .NET already protects text.
/// </summary>
internal sealed class VelaKeyComparer<TKey> : IEqualityComparer<TKey>
{
    /// <summary>Gets this comparer, or nothing when the key is of another type.</summary>
    public static readonly VelaKeyComparer<TKey>? Number =
        typeof(TKey) == typeof(int) || typeof(TKey) == typeof(uint) || typeof(TKey) == typeof(long)
        || typeof(TKey) == typeof(float) || typeof(TKey) == typeof(double) || typeof(TKey) == typeof(decimal)
        || typeof(TKey) == typeof(DateOnly) || typeof(TKey) == typeof(VelaInstant) || typeof(TKey) == typeof(Guid) ? new() : null;

    /// <summary>Gets the comparer for the keys of a collection, or nothing for the types that keep the one of .NET.</summary>
    public static readonly IEqualityComparer<TKey>? Instance = Number ?? VelaHash.Find<TKey>();

    // An odd multiplier keeps every bit of a key of one word.
    private readonly ulong _first = VelaHash.Secret() | 1;
    private readonly ulong _second = VelaHash.Secret();
    private readonly ulong _third = VelaHash.Secret();
    private readonly ulong _fourth = VelaHash.Secret();

    private VelaKeyComparer()
    {
    }

    public bool Equals(TKey? x, TKey? y) => EqualityComparer<TKey>.Default.Equals(x, y);

    public int GetHashCode([DisallowNull] TKey key)
    {
        if (typeof(TKey) == typeof(Guid))
        {
            var words = Unsafe.BitCast<TKey, UInt128>(key);
            return (int)((((uint)words * _first) + ((uint)(words >> 32) * _second)
                + ((uint)(words >> 64) * _third) + ((uint)(words >> 96) * _fourth)) >> 32);
        }

        if (typeof(TKey) == typeof(decimal))
        {
            return Hash(Unsafe.BitCast<TKey, decimal>(key));
        }

        var bits = typeof(TKey) == typeof(double) ? VelaHash.Bits(Unsafe.BitCast<TKey, double>(key))
            : typeof(TKey) == typeof(float) ? VelaHash.Bits(Unsafe.BitCast<TKey, float>(key))
            : typeof(TKey) == typeof(DateOnly) ? (uint)Unsafe.BitCast<TKey, DateOnly>(key).DayNumber
            : typeof(TKey) == typeof(long) || typeof(TKey) == typeof(VelaInstant) ? Unsafe.BitCast<TKey, ulong>(key)
            : Unsafe.BitCast<TKey, uint>(key);
        return VelaHash.Finish(0, bits, _first);
    }

    private int Hash(decimal value)
    {
        Span<int> parts = stackalloc int[4];
        _ = decimal.GetBits(value, parts);
        if (parts[2] != 0 && value.Scale > 0 && int.IsEvenInteger(parts[0]))
        {
            // 1.5 and 1.50 are the same key. The division removes the zeros at the end, which an odd coefficient cannot have.
            value /= 1.0000000000000000000000000000m;
            _ = decimal.GetBits(value, parts);
        }

        var low = (uint)parts[0] | ((ulong)(uint)parts[1] << 32);
        var high = (uint)parts[2];
        var scale = (uint)value.Scale;
        if (high == 0)
        {
            if (low == 0)
            {
                return 0;
            }

            for (; scale > 0 && low % 10 == 0; scale--)
            {
                low /= 10;
            }
        }

        return VelaHash.Finish((high * _second) + (((scale << 1) | (decimal.IsNegative(value) ? 1u : 0)) * _third), low, _first);
    }
}
