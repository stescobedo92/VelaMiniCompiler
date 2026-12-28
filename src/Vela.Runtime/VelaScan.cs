using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

/// <summary>A comparison of several elements with a value.</summary>
public interface IVelaScanTest
{
    /// <summary>Returns the elements that pass, with all their bits set.</summary>
    static abstract Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value);
}

/// <summary>
/// Moves an index over the elements that pass a comparison, for loops such as <c>while a[i] &lt; pivot { i += 1; }</c>. It
/// compares several elements at once, so the processor does not have to guess when the loop ends. The normal loop comes
/// afterwards: it does the last elements, and reports an index outside the elements.
/// </summary>
public static class VelaScan
{
    /// <summary>Gets the limit that includes a last index. No array has an element with the largest one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int After(int last) => last == int.MaxValue ? last : last + 1;

    /// <summary>Gets the bytes of flags, which are zero when a flag is false.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> Flags(ReadOnlySpan<bool> flags) => MemoryMarshal.AsBytes(flags);

    /// <summary>Moves an index up, over the elements that pass and come before the limit.</summary>
    /// <param name="items">The elements.</param>
    /// <param name="index">The first element to compare. It can be outside the elements.</param>
    /// <param name="limit">The index where the loop stops, which can also be outside.</param>
    /// <param name="value">The value of the comparison.</param>
    /// <param name="forecast">The forecast of the loop around the scan.</param>
    /// <param name="place">The number of the scan in the forecast.</param>
    /// <returns>An index that the loop also reaches. The element there may still pass.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Up<T, TTest>(ReadOnlySpan<T> items, int index, int limit, T value, ref VelaForecast forecast, int place)
        where T : unmanaged
        where TTest : IVelaScanTest
    {
        if (!Sse2.IsSupported || index < 0)
        {
            return index;
        }

        ref var first = ref MemoryMarshal.GetReference(items);
        long position = index;
        for (var last = (long)Math.Min(limit, items.Length) - GroupSize<T>(); position <= last; position += GroupSize<T>())
        {
            var passed = Compare<T, TTest>(ref Unsafe.Add(ref first, (nint)position), value);
            if (passed != All<T>())
            {
                var end = BitOperations.TrailingZeroCount(~passed);
                Remember<T>(ref forecast, place, position - index, end);
                return (int)position + end;
            }
        }

        return (int)position;
    }

    /// <summary>Moves an index down, over the elements that pass and do not come before the least one.</summary>
    /// <param name="items">The elements.</param>
    /// <param name="index">The first element to compare. It can be outside the elements.</param>
    /// <param name="least">The last index that the loop can compare, which can also be outside.</param>
    /// <param name="value">The value of the comparison.</param>
    /// <param name="forecast">The forecast of the loop around the scan.</param>
    /// <param name="place">The number of the scan in the forecast.</param>
    /// <returns>An index that the loop also reaches. The element there may still pass.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Down<T, TTest>(ReadOnlySpan<T> items, int index, int least, T value, ref VelaForecast forecast, int place)
        where T : unmanaged
        where TTest : IVelaScanTest
    {
        if (!Sse2.IsSupported || index >= items.Length)
        {
            return index;
        }

        ref var first = ref MemoryMarshal.GetReference(items);
        var position = (long)index - (GroupSize<T>() - 1);
        for (long last = Math.Max(least, 0); position >= last; position -= GroupSize<T>())
        {
            var passed = Compare<T, TTest>(ref Unsafe.Add(ref first, (nint)position), value);
            if (passed != All<T>())
            {
                var end = BitOperations.Log2(passed ^ All<T>());
                Remember<T>(ref forecast, place, index - position, end);
                return (int)position + end;
            }
        }

        return (int)(position + (GroupSize<T>() - 1));
    }

    /// <summary>
    /// Remembers where a scan ended when the forecast needs it. The normal loop has a jump for each element and this one for
    /// each group, so what counts as hard to guess is the place inside the group.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Remember<T>(ref VelaForecast forecast, int place, long passed, int end)
    {
        if (!forecast.IsSettled)
        {
            forecast.Remember(place, (int)(Math.Min((ulong)passed / (uint)GroupSize<T>(), 3) << 2) | (end & 3));
        }
    }

    // Two elements are too few to be worth a group, so a number of 64 bits uses two vectors.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GroupSize<T>() => Math.Max(Vector128<T>.Count, 4);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint All<T>() => (1U << GroupSize<T>()) - 1;

    /// <summary>Returns a bit for each element of a group, which is set when the element passes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Compare<T, TTest>(ref T group, T value)
        where T : unmanaged
        where TTest : IVelaScanTest
    {
        var values = Vector128.Create(value);
        var passed = TTest.Passes(Vector128.LoadUnsafe(ref group), values).ExtractMostSignificantBits();
        return Vector128<T>.Count >= 4
            ? passed
            : passed | (TTest.Passes(Vector128.LoadUnsafe(ref group, 2), values).ExtractMostSignificantBits() << 2);
    }

    /// <summary>The test <c>element &lt; value</c>.</summary>
    public readonly struct Less : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => Vector128.LessThan(elements, value);
    }

    /// <summary>The test <c>element &lt;= value</c>.</summary>
    public readonly struct LessOrEqual : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => Vector128.LessThanOrEqual(elements, value);
    }

    /// <summary>The test <c>element &gt; value</c>.</summary>
    public readonly struct Greater : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => Vector128.GreaterThan(elements, value);
    }

    /// <summary>The test <c>element &gt;= value</c>.</summary>
    public readonly struct GreaterOrEqual : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => Vector128.GreaterThanOrEqual(elements, value);
    }

    /// <summary>The test <c>element == value</c>.</summary>
    public readonly struct Equal : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => Vector128.Equals(elements, value);
    }

    /// <summary>The test <c>element != value</c>.</summary>
    public readonly struct Different : IVelaScanTest
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<T> Passes<T>(Vector128<T> elements, Vector128<T> value) => ~Vector128.Equals(elements, value);
    }
}
