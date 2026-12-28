using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

/// <summary>A function of a whole number that can compute two results at the same time.</summary>
/// <remarks>It does it only for arguments from zero to <see cref="Limit"/>, for which none of its operations can fail.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaWholes
{
    /// <summary>Gets the greatest argument, which is one less than a power of two, or zero when the function does not do it.</summary>
    static virtual long Limit => 0;

    /// <summary>Gets whether no result is negative.</summary>
    static virtual bool IsNotNegative => false;

    /// <summary>Gets whether the variables of the function are small enough.</summary>
    bool CanPair => false;

    /// <summary>Computes two results.</summary>
    /// <param name="argument">The two arguments.</param>
    Vector128<long> InvokeBoth(Vector128<long> argument) => default;
}

/// <summary>Adds whole numbers two by two.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaWholes
{
    // How many elements are added between two tests of their size.
    private const int BatchSize = 64;

    // With fewer elements, the call and the tests take almost as long as the normal loop.
    private const int LeastElements = 16;

    // A sum inside this limit and another batch cannot leave a Long, not even halfway: each result is below 2^55.
    private const long MaximumLong = 1L << 62;

    /// <summary>Gets whether the processor has the operations.</summary>
    public static bool IsSupported
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Sse41.IsSupported || AdvSimd.IsSupported;
    }

    /// <summary>Tells whether a loop has enough elements.</summary>
    /// <param name="count">The number of elements.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(long count) => IsSupported && count >= LeastElements;

    /// <summary>Tells whether a variable of a function is as small as the ones that the compiler has thought of.</summary>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSmall(long value) => value == (int)value;

    /// <summary>Returns a number twice.</summary>
    /// <param name="value">The number.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Both(long value) => Vector128.Create(value);

    /// <summary>Multiplies numbers that fit in an Int.</summary>
    /// <param name="left">The first factors.</param>
    /// <param name="right">The second factors.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Multiply(Vector128<long> left, Vector128<long> right) => Sse41.IsSupported
        ? Sse41.Multiply(left.AsInt32(), right.AsInt32())
        : AdvSimd.MultiplyWideningLower(AdvSimd.ExtractNarrowingLower(left), AdvSimd.ExtractNarrowingLower(right));

    /// <summary>Divides numbers from zero to 2^31 - 1 by a constant, which the compiler turns into a multiplication.</summary>
    /// <param name="value">The numbers.</param>
    /// <param name="factor">2^<paramref name="shift"/> divided by the constant, plus one.</param>
    /// <param name="shift">31 plus the number of bits of the constant less one.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Quotient(Vector128<long> value, long factor, int shift)
    {
        // The variable is necessary. With AVX-512, code that the JIT has not optimized yet reads a wrong operand when the
        // vector is created inside the call to Multiply.
        var factors = Vector128.Create(factor);
        return (Sse41.IsSupported
            ? Sse2.Multiply(value.AsUInt32(), factors.AsUInt32())
            : AdvSimd.MultiplyWideningLower(AdvSimd.ExtractNarrowingLower(value.AsUInt64()), AdvSimd.ExtractNarrowingLower(factors.AsUInt64())))
            .AsInt64() >>> shift;
    }

    /// <summary>Returns the remainders of numbers from zero to 2^31 - 1 divided by a constant.</summary>
    /// <param name="value">The numbers.</param>
    /// <param name="divisor">The constant.</param>
    /// <param name="factor">2^<paramref name="shift"/> divided by the constant, plus one.</param>
    /// <param name="shift">31 plus the number of bits of the constant less one.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Remainder(Vector128<long> value, long divisor, long factor, int shift) =>
        value - Multiply(Quotient(value, factor, shift), Vector128.Create(divisor));

    /// <summary>
    /// Adds the results of a function for the first elements of a loop, as long as their arguments and the sum are inside the
    /// limits, and returns how many they are. The normal loop does the rest, and reports the failures.
    /// </summary>
    /// <param name="total">The sum.</param>
    /// <param name="items">The elements.</param>
    /// <param name="function">The function.</param>
    /// <param name="isInt">Whether the sum is an Int, for a function without negative results.</param>
    public static int Add<TItem, TFunction>(ref long total, Span<TItem> items, TFunction function, bool isInt)
        where TItem : unmanaged, IBinaryInteger<TItem>
        where TFunction : struct, IVelaWholes
    {
        if (TFunction.Limit <= 0 || !IsSupported || (isInt && !TFunction.IsNotNegative) || items.Length < LeastElements || !function.CanPair)
        {
            return 0;
        }

        var (least, most) = isInt ? (int.MinValue, int.MaxValue) : (-MaximumLong, MaximumLong);
        var sum = total;
        if (sum < least || sum > most)
        {
            return 0;
        }

        // Numbers that are often outside the limits, such as the negative ones, would make a batch a waste of time.
        ref var start = ref MemoryMarshal.GetReference(items);
        if (!StartsInside<TItem, TFunction>(ref start))
        {
            return 0;
        }

        nint done = 0;
        while (done <= items.Length - BatchSize)
        {
            if (!TryAdd(ref start, done, done + BatchSize, function, least, most, ref sum))
            {
                total = sum;
                return (int)done;
            }

            done += BatchSize;
        }

        // The last batch has the groups of four that are left, so its results also stay far from the limits of a Long.
        var end = items.Length & -4;
        if (done < end && TryAdd(ref start, done, end, function, least, most, ref sum))
        {
            done = end;
        }

        total = sum;
        return (int)done;
    }

    /// <summary>Tells whether the first elements, as many as a vector has, are inside the limits of a function.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StartsInside<TItem, TFunction>(ref TItem start)
        where TItem : unmanaged, IBinaryInteger<TItem>
        where TFunction : struct, IVelaWholes =>
        (Vector128.LoadUnsafe(ref start) & Vector128.Create(TItem.CreateTruncating(~TFunction.Limit))) == Vector128<TItem>.Zero;

    /// <summary>
    /// Adds the results for some elements, or returns false and leaves the sum as it was when an argument or the new sum is outside
    /// the limits.
    /// </summary>
    /// <param name="start">The first element of the loop.</param>
    /// <param name="position">The first element to add.</param>
    /// <param name="end">The element after the last one, which is a multiple of four away.</param>
    /// <param name="function">The function.</param>
    /// <param name="least">The least sum.</param>
    /// <param name="most">The greatest sum.</param>
    /// <param name="sum">The sum.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryAdd<TItem, TFunction>(ref TItem start, nint position, nint end, TFunction function, long least, long most, ref long sum)
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        var arguments = Vector128<long>.Zero;
        var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
        for (; position < end; position += 4)
        {
            var first = Load(ref start, position);
            var second = Load(ref start, position + 2);
            arguments |= first | second;
            even += function.InvokeBoth(first);
            odd += function.InvokeBoth(second);
        }

        var next = sum + Vector128.Sum(even + odd);
        if (((arguments[0] | arguments[1]) & ~TFunction.Limit) != 0 || next < least || next > most)
        {
            return false;
        }

        sum = next;
        return true;
    }

    /// <summary>Returns the elements that are left.</summary>
    /// <param name="array">The array.</param>
    /// <param name="done">How many elements are done.</param>
    public static Span<T> Rest<T>(VelaArray<T> array, int done) => array.Items[done..];

    /// <inheritdoc cref="Rest{T}(VelaArray{T}, int)"/>
    public static Span<T> Rest<T>(VelaVector<T> array, int done) => array.Items[done..];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Load<TItem>(ref TItem start, nint position)
        where TItem : unmanaged
    {
        ref var item = ref Unsafe.Add(ref start, position);
        if (typeof(TItem) == typeof(long))
        {
            return Vector128.LoadUnsafe(ref Unsafe.As<TItem, long>(ref item));
        }

        return Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.As<TItem, byte>(ref item))).AsInt32());
    }
}
