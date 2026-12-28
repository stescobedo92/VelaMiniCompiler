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
    public static bool IsLong(long count) => IsSupported && count >= BatchSize;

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
        if (TFunction.Limit <= 0 || !IsSupported || (isInt && !TFunction.IsNotNegative) || items.Length < BatchSize || !function.CanPair)
        {
            return 0;
        }

        var (least, most) = isInt ? (int.MinValue, int.MaxValue) : (-MaximumLong, MaximumLong);
        var sum = total;
        if (sum < least || sum > most)
        {
            return 0;
        }

        ref var start = ref MemoryMarshal.GetReference(items);
        nint done = 0;
        for (; done <= items.Length - BatchSize; done += BatchSize)
        {
            var arguments = Vector128<long>.Zero;
            var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
            for (var position = done; position < done + BatchSize; position += 4)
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
                break;
            }

            sum = next;
        }

        total = sum;
        return (int)done;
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
