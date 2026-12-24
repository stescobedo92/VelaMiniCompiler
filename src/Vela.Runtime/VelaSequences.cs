using System.Numerics;

namespace Vela.Runtime;

/// <summary>The algorithms that lists and arrays share. They work on the stored elements, without an enumerator.</summary>
public static class VelaSequences
{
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
