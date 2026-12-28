using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Computes the hash of the keys that have several values, such as tuples and records. .NET combines the values in a way
/// that lets whoever sends the keys choose many with one hash. Here each position has its own secret multiplier, so for any
/// two keys the probability of a collision is about the same as with random ones. Generated code uses this class.
/// </summary>
public static class VelaHash
{
    private static readonly ConcurrentDictionary<Type, object> Tuples = new();

    private static readonly ulong First = Secret();
    private static readonly ulong Second = Secret();
    private static readonly ulong Third = Secret();
    private static readonly ulong Fourth = Secret();

    // An odd multiplier keeps every bit of a value of one word.
    private static readonly ulong Word = Secret() | 1;

    /// <summary>Sets the comparer of a type of tuple. The program calls it before it creates any collection.</summary>
    /// <param name="comparer">The comparer.</param>
    public static void Add<TKey>(VelaTupleComparer<TKey> comparer) where TKey : struct, ITuple => Tuples.TryAdd(typeof(TKey), comparer);

    /// <summary>Returns a hash of one of the values of a key. Only <c>Combine</c> makes the hash of a small number secret.</summary>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Hash<T>(T value)
    {
        if (typeof(T) == typeof(int) || typeof(T) == typeof(uint))
        {
            return Unsafe.BitCast<T, int>(value);
        }

        if (typeof(T) == typeof(long) || typeof(T) == typeof(VelaInstant))
        {
            return Finish(0, Unsafe.BitCast<T, ulong>(value), Word);
        }

        if (typeof(T) == typeof(double))
        {
            return Finish(0, Bits(Unsafe.BitCast<T, double>(value)), Word);
        }

        return typeof(T) == typeof(bool) ? Unsafe.BitCast<T, bool>(value) ? 1 : 0 : HashOther(value);
    }

    /// <summary>Returns the hash of a key with one value.</summary>
    public static int Combine(int first) => Finish(0, (uint)first, First);

    /// <summary>Returns the hash of a key with two values.</summary>
    public static int Combine(int first, int second) => Finish((uint)first * First, (uint)second, Second);

    /// <summary>Returns the hash of a key with three values.</summary>
    public static int Combine(int first, int second, int third) => Finish(((uint)first * First) + ((uint)second * Second), (uint)third, Third);

    /// <summary>Returns the hash of a key with four values. With more, the first one is the hash of the previous ones.</summary>
    public static int Combine(int first, int second, int third, int fourth) =>
        Finish(((uint)first * First) + ((uint)second * Second) + ((uint)third * Third), (uint)fourth, Fourth);

    internal static IEqualityComparer<TKey>? Find<TKey>() =>
        default(TKey) is not ITuple ? null
        : Tuples.TryGetValue(typeof(TKey), out var comparer) ? (IEqualityComparer<TKey>)comparer : new AnyTuple<TKey>();

    // An identifier has 122 bits of the secure generator of the system. Unlike RandomNumberGenerator, it does not load
    // OpenSSL, which most programs do not need. The rotation puts random bits over the ones that are always the same.
    internal static ulong Secret()
    {
        var random = Unsafe.BitCast<Guid, UInt128>(Guid.NewGuid());
        return (ulong)random ^ BitOperations.RotateLeft((ulong)(random >> 64), 32);
    }

    // Both zeros are the same key, and so are all the values that are not a number.
    internal static ulong Bits(double value) => value == 0 ? 0 : BitConverter.DoubleToUInt64Bits(double.IsNaN(value) ? double.NaN : value);

    // Numbers that only differ in the last bits have consecutive hashes, so a program that visits them in order stays in the
    // memory cache. The secret places each group.
    internal static int Finish(ulong sum, ulong last, ulong multiplier)
    {
        const int GroupBits = 6;
        const uint GroupMask = (1u << GroupBits) - 1;
        return (int)((uint)((sum + ((last >> GroupBits) * multiplier)) >> 32) + ((uint)last & GroupMask));
    }

    private static int HashOther<T>(T value)
    {
        if (value is null)
        {
            return 0;
        }

        if (VelaKeyComparer<T>.Number is { } number)
        {
            return number.GetHashCode(value);
        }

        return default(T) is ITuple ? VelaKeyComparer<T>.Instance!.GetHashCode(value) : EqualityComparer<T>.Default.GetHashCode(value);
    }

    /// <summary>The comparer of a type of tuple that only exists inside a generic function, which has to box the values.</summary>
    private sealed class AnyTuple<TKey> : IEqualityComparer<TKey>
    {
        public bool Equals(TKey? x, TKey? y) => EqualityComparer<TKey>.Default.Equals(x, y);

        public int GetHashCode([DisallowNull] TKey key) => HashAny(key);

        private static int HashAny(object? value)
        {
            if (value is not ITuple tuple)
            {
                return value switch
                {
                    long number => Hash(number),
                    double number => Hash(number),
                    decimal number => Hash(number),
                    Guid identifier => Hash(identifier),
                    VelaInstant instant => Hash(instant),
                    _ => value?.GetHashCode() ?? 0
                };
            }

            var hash = HashAny(tuple[0]);
            for (var index = 1; index < tuple.Length; index++)
            {
                hash = Combine(hash, HashAny(tuple[index]));
            }

            return hash;
        }
    }
}

/// <summary>Compares the keys of one type of tuple. The compiler writes one for each type that is a key.</summary>
public abstract class VelaTupleComparer<TKey> : IEqualityComparer<TKey> where TKey : struct, ITuple
{
    /// <inheritdoc />
    public bool Equals(TKey x, TKey y) => EqualityComparer<TKey>.Default.Equals(x, y);

    /// <inheritdoc />
    public abstract int GetHashCode(TKey key);
}
