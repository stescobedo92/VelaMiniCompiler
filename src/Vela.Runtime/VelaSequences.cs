using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>An order that the compiler of .NET can put inside a sort, which a comparer object or a delegate prevents.</summary>
internal interface IVelaOrder<T>
{
    int Compare(T left, T right);
}

/// <summary>The algorithms that lists and arrays share. They work on the stored elements, without an enumerator.</summary>
public static class VelaSequences
{
    // An insertion sort is faster than a merge for so few elements.
    private const int RunLength = 16;

    /// <summary>Adds the numbers of a list. It fails only when the result does not fit in the type of the elements.</summary>
    public static T Sum<T>(this VelaVector<T> list, string sourceLocation)
        where T : INumber<T>
    {
        ReadOnlySpan<T> items = list.Items;
        try
        {
            if (typeof(T) == typeof(int) || typeof(T) == typeof(uint))
            {
                // No list is long enough to pass 64 bits.
                return T.CreateChecked(Add<T, long>(items));
            }

            if (typeof(T) == typeof(double) || typeof(T) == typeof(float))
            {
                var total = T.CreateTruncating(Add<T, double>(items));
                return T.IsFinite(total) ? total : throw new VelaOverflowException("sum", sourceLocation);
            }

            return typeof(T) == typeof(long) ? T.CreateChecked(Add<T, Int128>(items)) : AddChecked(items);
        }
        catch (OverflowException error)
        {
            throw new VelaOverflowException("sum", sourceLocation, error);
        }
    }

    /// <summary>Sorts values that have an order: numbers, Bool, Date, simple enums, and Text by its UTF-16 units.</summary>
    internal static void Sort<T>(Span<T> items)
    {
        if (typeof(T) == typeof(string))
        {
            MemoryMarshal.CreateSpan(ref Unsafe.As<T, string>(ref MemoryMarshal.GetReference(items)), items.Length)
                .Sort(static (left, right) => string.CompareOrdinal(left, right));
            return;
        }

        items.Sort();
    }

    /// <summary>Returns the first position whose element is equal, in sorted elements.</summary>
    internal static Option<int> BinarySearch<T>(ReadOnlySpan<T> items, T value)
    {
        var start = 0;
        var length = items.Length;
        while (length > 0)
        {
            var half = length >>> 1;
            if (VelaCompare.Compare(items[start + half], value) < 0)
            {
                start += half + 1;
                length -= half + 1;
            }
            else
            {
                length = half;
            }
        }

        return start < items.Length && VelaCompare.Compare(items[start], value) == 0 ? Option.Some(start) : Option.None<int>();
    }

    /// <summary>Sorts without moving equal elements. <paramref name="scratch"/> has the same length, or is empty for one run.</summary>
    internal static void StableSort<T, TOrder>(Span<T> items, Span<T> scratch, TOrder order)
        where TOrder : struct, IVelaOrder<T>
    {
        for (var start = 0; start < items.Length; start += RunLength)
        {
            SortRun(items.Slice(start, Math.Min(RunLength, items.Length - start)), order);
        }

        var source = items;
        var target = scratch;
        for (long width = RunLength; width < items.Length; width *= 2)
        {
            for (long start = 0; start < items.Length; start += 2 * width)
            {
                var middle = (int)Math.Min(start + width, items.Length);
                var end = (int)Math.Min(start + (2 * width), items.Length);
                Merge(source[(int)start..middle], source[middle..end], target[(int)start..end], order);
            }

            var merged = target;
            target = source;
            source = merged;
        }

        if (source != items)
        {
            source.CopyTo(items);
        }
    }

    /// <summary>Returns whether <see cref="StableSort"/> needs space to merge.</summary>
    internal static bool NeedsScratch(int count) => count > RunLength;

    /// <summary>Gives a shared array back without keeping its references alive.</summary>
    internal static void Return<T>(T[] rented, int used)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(rented, 0, used);
        }

        ArrayPool<T>.Shared.Return(rented);
    }

    private static void SortRun<T, TOrder>(Span<T> items, TOrder order)
        where TOrder : struct, IVelaOrder<T>
    {
        for (var index = 1; index < items.Length; index++)
        {
            var value = items[index];
            var place = index - 1;
            while (place >= 0 && order.Compare(value, items[place]) < 0)
            {
                items[place + 1] = items[place];
                place--;
            }

            items[place + 1] = value;
        }
    }

    private static void Merge<T, TOrder>(ReadOnlySpan<T> left, ReadOnlySpan<T> right, Span<T> target, TOrder order)
        where TOrder : struct, IVelaOrder<T>
    {
        var first = 0;
        var second = 0;

        // Halves that are already in order, as in a list that was sorted before, are only copied.
        if (right.Length > 0 && order.Compare(right[0], left[^1]) < 0)
        {
            while (first < left.Length && second < right.Length)
            {
                target[first + second] = order.Compare(right[second], left[first]) < 0 ? right[second++] : left[first++];
            }
        }

        left[first..].CopyTo(target[(first + second)..]);
        right[second..].CopyTo(target[(left.Length + second)..]);
    }

    /// <summary>Adds in four parts, which the processor computes at the same time. The parts do not depend on the processor.</summary>
    private static TSum Add<T, TSum>(ReadOnlySpan<T> items)
        where T : INumberBase<T>
        where TSum : struct, INumberBase<TSum>
    {
        TSum first = default, second = default, third = default, fourth = default;
        while (items.Length >= 4)
        {
            first += TSum.CreateTruncating(items[0]);
            second += TSum.CreateTruncating(items[1]);
            third += TSum.CreateTruncating(items[2]);
            fourth += TSum.CreateTruncating(items[3]);
            items = items[4..];
        }

        foreach (var item in items)
        {
            first += TSum.CreateTruncating(item);
        }

        return first + second + (third + fourth);
    }

    private static T AddChecked<T>(ReadOnlySpan<T> items)
        where T : INumberBase<T>
    {
        var total = T.Zero;
        foreach (var item in items)
        {
            total = checked(total + item);
        }

        return total;
    }
}
