using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

/// <summary>A function of a whole number that can compute two results at the same time.</summary>
/// <remarks>
/// It does it only for arguments up to <see cref="Limit"/>, for which none of its operations can fail. The least argument is zero
/// or, if the function is signed, the opposite of the limit less one.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaWholes
{
    /// <summary>Gets the greatest argument, which is one less than a power of two, or zero when the function does not do it.</summary>
    static virtual long Limit => 0;

    /// <summary>Gets whether the arguments can be negative.</summary>
    static virtual bool IsSigned => false;

    /// <summary>Gets a number that no result is less than.</summary>
    static virtual long LeastResult => long.MinValue;

    /// <summary>Gets a number that no result is greater than.</summary>
    static virtual long GreatestResult => long.MaxValue;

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

    // With fewer elements, the call and the tests take almost as long as the normal loop, even when all the numbers are inside
    // the limits.
    private const int LeastElements = 16;

    // A sum inside this limit and another batch cannot leave a Long, not even halfway: each result is below 2^55.
    private const long MaximumLong = 1L << 62;

    // The same for an Int, when the results can have both signs. The sum is then as far from the limits as a batch can take it.
    private const long MaximumIntResult = 1L << 24;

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
    /// <param name="isInt">Whether the sum is an Int.</param>
    public static int Add<TItem, TFunction>(ref long total, Span<TItem> items, TFunction function, bool isInt)
        where TItem : unmanaged, IBinaryInteger<TItem>
        where TFunction : struct, IVelaWholes
    {
        if (TFunction.Limit <= 0 || !IsSupported || items.Length < LeastElements || !function.CanPair)
        {
            return 0;
        }

        var (least, most) = (-MaximumLong, MaximumLong);
        if (isInt)
        {
            (least, most) = (int.MinValue, int.MaxValue);
            if (TFunction.LeastResult < 0)
            {
                // The sum can leave an Int in the middle of a batch and come back. Without negative results it only grows.
                if (TFunction.LeastResult < -MaximumIntResult || TFunction.GreatestResult > MaximumIntResult)
                {
                    return 0;
                }

                least -= BatchSize * TFunction.LeastResult;
                most -= BatchSize * Math.Max(TFunction.GreatestResult, 0);
            }
        }

        var sum = total;
        if (sum < least || sum > most)
        {
            return 0;
        }

        ref var start = ref MemoryMarshal.GetReference(items);
        var outside = Outside<TItem, TFunction>();
        nint done = 0;
        if (items.Length >= BatchSize)
        {
            // Without this test, a loop over negative numbers would do a batch for nothing. The result does not depend on it.
            if (!TFunction.IsSigned && (Load<TItem, TFunction>(ref start, 0, out _, out _) & outside) != Vector128<long>.Zero)
            {
                return 0;
            }

            do
            {
                ref var batch = ref Unsafe.Add(ref start, done);
                var arguments = Vector128<long>.Zero;
                var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
                for (nint offset = 0; offset < BatchSize; offset += 4)
                {
                    arguments |= Load<TItem, TFunction>(ref batch, offset, out var first, out var second);
                    even += function.InvokeBoth(first);
                    odd += function.InvokeBoth(second);
                }

                var next = sum + Vector128.Sum(even + odd);
                if ((arguments & outside) != Vector128<long>.Zero || next < least || next > most)
                {
                    total = sum;
                    return (int)done;
                }

                sum = next;
                done += BatchSize;
            }
            while (done <= items.Length - BatchSize);
        }

        total = sum;
        var rest = (items.Length - (int)done) & -4;
        return (int)done + (rest == 0 ? 0 : AddGroups(ref Unsafe.Add(ref start, done), rest, function, least, most, ref total));
    }

    /// <summary>
    /// Adds the results for groups of four elements, up to the first group with an argument outside the limits, and returns how many
    /// elements they are. It adds none if the sum leaves its limits.
    /// </summary>
    /// <remarks>
    /// A short row is only here, so one number outside the limits must not waste the work of the numbers before it. The elements are
    /// fewer than in a batch, so the sum also stays inside a Long.
    /// </remarks>
    /// <param name="start">The first element.</param>
    /// <param name="count">The number of elements, a multiple of four that is less than a batch.</param>
    /// <param name="function">The function.</param>
    /// <param name="least">The least sum.</param>
    /// <param name="most">The greatest sum.</param>
    /// <param name="total">The sum.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AddGroups<TItem, TFunction>(ref TItem start, int count, TFunction function, long least, long most, ref long total)
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        var outside = Outside<TItem, TFunction>();
        var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
        nint position = 0;
        for (; position < count; position += 4)
        {
            if ((Load<TItem, TFunction>(ref start, position, out var first, out var second) & outside) != Vector128<long>.Zero)
            {
                break;
            }

            even += function.InvokeBoth(first);
            odd += function.InvokeBoth(second);
        }

        var next = total + Vector128.Sum(even + odd);
        if (next < least || next > most)
        {
            return 0;
        }

        total = next;
        return (int)position;
    }

    /// <summary>Returns the elements that are left.</summary>
    /// <param name="array">The array.</param>
    /// <param name="done">How many elements are done.</param>
    public static Span<T> Rest<T>(VelaArray<T> array, int done) => array.Items[done..];

    /// <inheritdoc cref="Rest{T}(VelaArray{T}, int)"/>
    public static Span<T> Rest<T>(VelaVector<T> array, int done) => array.Items[done..];

    /// <summary>Returns the bits that a number from <see cref="Load"/> only has for an argument outside the limits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Outside<TItem, TFunction>()
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        var limit = LimitOf<TItem, TFunction>();
        var outside = TFunction.IsSigned ? ~((2 * limit) + 1) : ~limit;
        return typeof(TItem) == typeof(long) ? Vector128.Create(outside) : Vector128.Create((int)outside).AsInt64();
    }

    /// <summary>Returns the greatest argument that an element can be.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long LimitOf<TItem, TFunction>()
        where TFunction : struct, IVelaWholes =>
        typeof(TItem) == typeof(long) ? TFunction.Limit : Math.Min(TFunction.Limit, int.MaxValue);

    /// <summary>Reads four elements, and returns the bits of all of them, counted from the least argument of a function.</summary>
    /// <param name="start">The first element of the loop, a Long or an Int.</param>
    /// <param name="position">The first of the four.</param>
    /// <param name="first">The first two elements.</param>
    /// <param name="second">The other two.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Load<TItem, TFunction>(ref TItem start, nint position, out Vector128<long> first, out Vector128<long> second)
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        var limit = LimitOf<TItem, TFunction>();
        if (typeof(TItem) == typeof(long))
        {
            first = Vector128.LoadUnsafe(ref Unsafe.As<TItem, long>(ref start), (nuint)position);
            second = Vector128.LoadUnsafe(ref Unsafe.As<TItem, long>(ref start), (nuint)position + 2);
            return TFunction.IsSigned ? (first + Vector128.Create(limit + 1)) | (second + Vector128.Create(limit + 1)) : first | second;
        }

        // Without SSE4.1, which a program does not take for granted, .NET computes the signs of each half on its own.
        var items = Vector128.LoadUnsafe(ref Unsafe.As<TItem, int>(ref start), (nuint)position);
        var signs = items >> 31;
        (first, second) = Sse2.IsSupported
            ? (Sse2.UnpackLow(items, signs).AsInt64(), Sse2.UnpackHigh(items, signs).AsInt64())
            : Vector128.Widen(items);
        if (!TFunction.IsSigned)
        {
            return items.AsInt64();
        }

        // Every Int is inside the greatest limit.
        return limit == int.MaxValue ? Vector128<long>.Zero : (items + Vector128.Create((int)limit + 1)).AsInt64();
    }
}
