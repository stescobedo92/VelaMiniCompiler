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
/// It does it only for some arguments, for which none of its operations can fail. They are as many as a power of two, and the
/// negative ones are also as many as a power of two, or none.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaWholes
{
    /// <summary>Gets the least argument, which is not positive.</summary>
    static virtual long LeastArgument => 0;

    /// <summary>Gets the greatest argument, or zero when the function does not do it.</summary>
    static virtual long GreatestArgument => 0;

    /// <summary>Gets a number that no result is less than. All the results are between -2^55 and 2^55, or Ints when the sum is one.</summary>
    static virtual long LeastResult => -(1L << 55);

    /// <summary>Gets the elements of the shortest loop that is faster two by two.</summary>
    static virtual int LeastCount => 64;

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

    // How far below zero the results of a function can be for an Int sum to take all of them for the least one.
    private const long MaximumReturn = 1L << 16;

    /// <summary>Gets whether the processor has the operations.</summary>
    public static bool IsSupported
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Sse41.IsSupported || AdvSimd.IsSupported;
    }

    /// <summary>Tells whether a function has a version for two numbers and a loop has enough elements for it.</summary>
    /// <param name="count">The number of elements.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong<TFunction>(long count)
        where TFunction : struct, IVelaWholes => TFunction.GreatestArgument > 0 && IsSupported && count >= TFunction.LeastCount;

    /// <summary>Tells whether a variable of a function is as small as the ones that the compiler has thought of.</summary>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSmall(long value) => value == (int)value;

    /// <summary>Returns a number twice.</summary>
    /// <param name="value">The number.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Both(long value) => Vector128.Create(value);

    /// <summary>Multiplies numbers that fit in an Int. The processor must have the operations.</summary>
    /// <remarks>
    /// <see cref="Add"/> has looked for SSE4.1. A native program does not take it for granted, so another test here is not a constant,
    /// and .NET writes each product to memory because of it.
    /// </remarks>
    /// <param name="left">The first factors.</param>
    /// <param name="right">The second factors.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> Multiply(Vector128<long> left, Vector128<long> right) => Sse2.IsSupported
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
        return (Sse2.IsSupported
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
    /// <param name="total">The sum, which is an Int or a Long.</param>
    /// <param name="items">The elements.</param>
    /// <param name="function">The function.</param>
    public static int Add<TSum, TItem, TFunction>(ref TSum total, Span<TItem> items, TFunction function)
        where TSum : unmanaged, IBinaryInteger<TSum>
        where TItem : unmanaged, IBinaryInteger<TItem>
        where TFunction : struct, IVelaWholes
    {
        if (TFunction.GreatestArgument <= 0 || !CanRead<TItem, TFunction>() || !IsSupported || !function.CanPair)
        {
            return 0;
        }

        ref var start = ref MemoryMarshal.GetReference(items);
        var outside = Outside<TItem, TFunction>();
        var sum = long.CreateTruncating(total);
        nint done = 0;
        for (; done <= items.Length - BatchSize; done += BatchSize)
        {
            ref var batch = ref Unsafe.Add(ref start, done);
            var (arguments, least) = (Vector128<long>.Zero, Vector128<short>.Zero);
            var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
            for (nint offset = 0; offset < BatchSize; offset += 4)
            {
                arguments |= Load<TItem, TFunction>(ref batch, offset, out var first, out var second);
                var results = function.InvokeBoth(first);
                var others = function.InvokeBoth(second);
                even += results;
                odd += others;
                least = Least<TSum, TFunction>(least, results, others);
            }

            var next = sum + Vector128.Sum(even + odd);
            if ((arguments & outside) != Vector128<long>.Zero || !IsInside<TSum, TFunction>(sum, next, BatchSize, least))
            {
                total = TSum.CreateTruncating(sum);
                return (int)done;
            }

            sum = next;
        }

        var rest = (items.Length - (int)done) & -4;
        var added = rest == 0 ? 0 : AddGroups<TSum, TItem, TFunction>(ref Unsafe.Add(ref start, done), rest, function, ref sum);
        total = TSum.CreateTruncating(sum);
        return (int)done + added;
    }

    /// <summary>
    /// Adds the results for groups of four elements, up to the first group with an argument outside the limits, and returns how many
    /// elements they are. It adds none if the sum could leave its limits.
    /// </summary>
    /// <remarks>A short row is only here, so one number outside the limits must not waste the work of the numbers before it.</remarks>
    /// <param name="start">The first element.</param>
    /// <param name="count">The number of elements, a multiple of four that is less than a batch.</param>
    /// <param name="function">The function.</param>
    /// <param name="sum">The sum.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AddGroups<TSum, TItem, TFunction>(ref TItem start, int count, TFunction function, ref long sum)
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        var outside = Outside<TItem, TFunction>();
        var least = Vector128<short>.Zero;
        var (even, odd) = (Vector128<long>.Zero, Vector128<long>.Zero);
        nint position = 0;
        for (; position < count; position += 4)
        {
            if ((Load<TItem, TFunction>(ref start, position, out var first, out var second) & outside) != Vector128<long>.Zero)
            {
                break;
            }

            var results = function.InvokeBoth(first);
            var others = function.InvokeBoth(second);
            even += results;
            odd += others;
            least = Least<TSum, TFunction>(least, results, others);
        }

        var next = sum + Vector128.Sum(even + odd);
        if (!IsInside<TSum, TFunction>(sum, next, position, least))
        {
            return 0;
        }

        sum = next;
        return (int)position;
    }

    /// <summary>Tells whether an Int sum needs the least result, because any of them could take it far. It is a constant for each loop.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsLeast<TSum, TFunction>()
        where TFunction : struct, IVelaWholes => typeof(TSum) == typeof(int) && TFunction.LeastResult < -MaximumReturn;

    /// <summary>Returns the least numbers of a vector and two pairs of results, when the sum needs them.</summary>
    /// <remarks>
    /// Each result is an Int, so the second of its four parts has its sign and says how much it is, rounded down to a multiple of 2^16.
    /// SSE2 has this operation for numbers of 16 bits, and not for larger ones.
    /// </remarks>
    /// <param name="least">The least numbers until now.</param>
    /// <param name="first">The first two results.</param>
    /// <param name="second">The other two.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Least<TSum, TFunction>(Vector128<short> least, Vector128<long> first, Vector128<long> second)
        where TFunction : struct, IVelaWholes =>
        NeedsLeast<TSum, TFunction>() ? Vector128.Min(Vector128.Min(least, first.AsInt16()), second.AsInt16()) : least;

    /// <summary>Tells whether a sum cannot leave its limits when some results are added, not even halfway.</summary>
    /// <remarks>
    /// An Int sum can leave its type in the middle of a batch and come back, and the normal loop fails there. The lowest that it can be is
    /// all the negative results below the first sum, and the highest is as far above the last one.
    /// </remarks>
    /// <param name="sum">The sum before them.</param>
    /// <param name="next">The sum after them.</param>
    /// <param name="count">How many they are.</param>
    /// <param name="least">What <see cref="Least"/> returns for them and zeros.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInside<TSum, TFunction>(long sum, long next, long count, Vector128<short> least)
        where TFunction : struct, IVelaWholes
    {
        if (typeof(TSum) != typeof(int))
        {
            return Math.Max(sum, next) <= MaximumLong && Math.Min(sum, next) >= -MaximumLong;
        }

        var negative = count * (NeedsLeast<TSum, TFunction>() ? Math.Min(least.GetElement(1), least.GetElement(5)) * (1L << 16) : Math.Min(TFunction.LeastResult, 0));
        return sum + negative >= int.MinValue && next - negative <= int.MaxValue;
    }

    /// <summary>Returns the elements that are left.</summary>
    /// <param name="array">The array.</param>
    /// <param name="done">How many elements are done.</param>
    public static Span<T> Rest<T>(VelaArray<T> array, int done) => array.Items[done..];

    /// <inheritdoc cref="Rest{T}(VelaArray{T}, int)"/>
    public static Span<T> Rest<T>(VelaVector<T> array, int done) => array.Items[done..];

    /// <summary>Tells whether <see cref="Load"/> can read some elements, which are Int or Long, and test them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanRead<TItem, TFunction>()
        where TFunction : struct, IVelaWholes =>
        typeof(TItem) == typeof(long) || (typeof(TItem) == typeof(int) && TFunction.LeastArgument >= int.MinValue && TFunction.GreatestArgument <= int.MaxValue);

    /// <summary>Returns the bits that a number from <see cref="Load"/> only has for an element that is not an argument.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Outside<TItem, TFunction>()
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        // It is zero when every number is an argument, also for a Long, whose difference is -1.
        var outside = ~unchecked(TFunction.GreatestArgument - TFunction.LeastArgument);
        return typeof(TItem) == typeof(int) ? Vector128.Create((int)outside).AsInt64()
            : HasHighLimits<TFunction>() ? Vector128.Create((int)(outside >> 32)).AsInt64()
            : Vector128.Create(outside);
    }

    /// <summary>Tells whether the high half of a Long is enough to know whether it is an argument, so one vector has the test of four.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasHighLimits<TFunction>()
        where TFunction : struct, IVelaWholes => TFunction.LeastArgument <= -(1L << 32);

    /// <summary>Reads four elements, and returns the bits of their distances from the least argument of a function.</summary>
    /// <param name="start">The first element of the loop.</param>
    /// <param name="position">The first of the four.</param>
    /// <param name="first">The first two elements.</param>
    /// <param name="second">The other two.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Load<TItem, TFunction>(ref TItem start, nint position, out Vector128<long> first, out Vector128<long> second)
        where TItem : unmanaged
        where TFunction : struct, IVelaWholes
    {
        if (typeof(TItem) == typeof(long))
        {
            first = Vector128.LoadUnsafe(ref Unsafe.As<TItem, long>(ref start), (nuint)position);
            second = Vector128.LoadUnsafe(ref Unsafe.As<TItem, long>(ref start), (nuint)position + 2);
            if (TFunction.LeastArgument == 0)
            {
                return first | second;
            }

            if (HasHighLimits<TFunction>())
            {
                var highs = Sse2.IsSupported
                    ? Sse.Shuffle(first.AsSingle(), second.AsSingle(), 0b11_01_11_01).AsInt32()
                    : AdvSimd.Arm64.UnzipOdd(first.AsInt32(), second.AsInt32());
                return (highs - Vector128.Create((int)(TFunction.LeastArgument >> 32))).AsInt64();
            }

            return (first - Vector128.Create(TFunction.LeastArgument)) | (second - Vector128.Create(TFunction.LeastArgument));
        }

        // Without SSE4.1, which a program does not take for granted, .NET computes the signs of each half on its own.
        var items = Vector128.LoadUnsafe(ref Unsafe.As<TItem, int>(ref start), (nuint)position);
        var signs = items >> 31;
        (first, second) = Sse2.IsSupported
            ? (Sse2.UnpackLow(items, signs).AsInt64(), Sse2.UnpackHigh(items, signs).AsInt64())
            : Vector128.Widen(items);
        if (TFunction.LeastArgument == 0)
        {
            return items.AsInt64();
        }

        // Every Int can be an argument.
        return TFunction.LeastArgument == int.MinValue ? Vector128<long>.Zero : (items - Vector128.Create((int)TFunction.LeastArgument)).AsInt64();
    }
}
