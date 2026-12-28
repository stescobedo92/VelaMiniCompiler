using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Compares the numbers, dates and identifiers that are the keys of a collection. .NET computes their hash without a
/// secret, so whoever sends the keys can choose many that share one, and each insertion then compares all the previous
/// ones. This hash depends on a secret of the process: for any two keys, the probability of a collision is about the same
/// as with random ones (multiply-shift hashing). .NET already protects text.
/// </summary>
internal sealed class VelaKeyComparer<TKey> : IEqualityComparer<TKey> where TKey : notnull
{
    // Numbers that only differ in these bits have consecutive hashes, so a program that visits them in order stays in the
    // memory cache. The secret places each group.
    private const int GroupBits = 6;
    private const uint GroupMask = (1u << GroupBits) - 1;

    /// <summary>Gets the comparer, or nothing for the types that keep the one of .NET.</summary>
    public static readonly VelaKeyComparer<TKey>? Instance =
        typeof(TKey) == typeof(int) || typeof(TKey) == typeof(uint) || typeof(TKey) == typeof(long)
        || typeof(TKey) == typeof(float) || typeof(TKey) == typeof(double) || typeof(TKey) == typeof(decimal)
        || typeof(TKey) == typeof(DateOnly) || typeof(TKey) == typeof(VelaInstant) || typeof(TKey) == typeof(Guid) ? new() : null;

    // An odd multiplier keeps every bit of a key of one word.
    private readonly ulong _first = Secret() | 1;
    private readonly ulong _second = Secret();
    private readonly ulong _third = Secret();
    private readonly ulong _fourth = Secret();

    private VelaKeyComparer()
    {
    }

    public bool Equals(TKey? x, TKey? y) => EqualityComparer<TKey>.Default.Equals(x, y);

    public int GetHashCode(TKey key)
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

        var bits = typeof(TKey) == typeof(double) ? Bits(Unsafe.BitCast<TKey, double>(key))
            : typeof(TKey) == typeof(float) ? Bits(Unsafe.BitCast<TKey, float>(key))
            : typeof(TKey) == typeof(DateOnly) ? (uint)Unsafe.BitCast<TKey, DateOnly>(key).DayNumber
            : typeof(TKey) == typeof(long) || typeof(TKey) == typeof(VelaInstant) ? Unsafe.BitCast<TKey, ulong>(key)
            : Unsafe.BitCast<TKey, uint>(key);
        return Hash(bits, 0);
    }

    // Both zeros are the same key, and so are all the values that are not a number.
    private static ulong Bits(double value) => value == 0 ? 0 : BitConverter.DoubleToUInt64Bits(double.IsNaN(value) ? double.NaN : value);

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

        return Hash(low, (high * _second) + (((scale << 1) | (decimal.IsNegative(value) ? 1u : 0)) * _third));
    }

    private int Hash(ulong bits, ulong other) =>
        (int)((uint)((((bits >> GroupBits) * _first) + other) >> 32) + ((uint)bits & GroupMask));

    // An identifier has 122 bits of the secure generator of the system. Unlike RandomNumberGenerator, it does not load
    // OpenSSL, which most programs do not need. The rotation puts random bits over the ones that are always the same.
    private static ulong Secret()
    {
        var random = Unsafe.BitCast<Guid, UInt128>(Guid.NewGuid());
        return (ulong)random ^ BitOperations.RotateLeft((ulong)(random >> 64), 32);
    }
}
