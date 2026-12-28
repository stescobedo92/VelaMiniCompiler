using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Computes the hash of the keys that have several values, such as tuples and records. .NET combines the values in a way
/// that lets whoever sends the keys choose many with one hash. Here each position has its own secret multiplier, so for any
/// two keys the probability of a collision is about the same as with random ones. Generated code uses this class.
/// </summary>
/// <remarks>
/// The last position adds some bits without a secret. That is safe between keys of the same shape. When the shape depends on
/// the value, as in an enum with data, a number that identifies the shape has to be the first position of two or more.
/// </remarks>
public static partial class VelaHash
{
    private static readonly ulong First = Secret();
    private static readonly ulong Second = Secret();
    private static readonly ulong Third = Secret();
    private static readonly ulong Fourth = Secret();

    // An odd multiplier keeps every bit of a value of one word.
    internal static readonly ulong Word = Secret() | 1;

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

        if (typeof(T) == typeof(bool))
        {
            return Unsafe.BitCast<T, bool>(value) ? 1 : 0;
        }

        return typeof(T) == typeof(string) ? value?.GetHashCode() ?? 0 : HashOther(value);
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

    internal static IEqualityComparer<TKey>? Find<TKey>() => default(TKey) is ITuple ? Tuples<TKey>.Comparer ?? new AnyTuple<TKey>() : null;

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

        if (default(T) is ITuple)
        {
            return VelaKeyComparer<T>.Instance!.GetHashCode(value);
        }

        return typeof(T).IsValueType || value.GetType() == typeof(T) ? EqualityComparer<T>.Default.GetHashCode(value) : HashAny(value);
    }

    // An interface does not say the type of its value, and two types can have the same values.
    private static int HashAny(object value) => Combine(value.GetType().GetHashCode(), value switch
    {
        long number => Hash(number),
        double number => Hash(number),
        decimal number => Hash(number),
        Guid identifier => Hash(identifier),
        VelaInstant instant => Hash(instant),
        ITuple tuple => HashItems(tuple),
        _ => value.GetHashCode()
    });

    private static int HashItems(ITuple tuple)
    {
        var hash = 0;
        for (var index = 0; index < tuple.Length; index++)
        {
            hash = Combine(hash, tuple[index] is { } item ? HashAny(item) : 0);
        }

        return hash;
    }
}
