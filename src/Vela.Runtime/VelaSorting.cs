using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>
/// The sorts of lists and arrays. All of them keep the order of equal elements, and none of them can read or write outside the
/// elements, not even with a function that gives contradictory answers.
/// </summary>
/// <remarks>
/// The order is a struct, whose code .NET puts inside the sort. It must not be a generic struct over a type that can be a
/// class: .NET shares the code of all classes, so it would look for the function in a table before each comparison.
/// </remarks>
internal static class VelaSorting
{
    // An insertion sort is faster than the other ones for so few elements.
    private const int RunLength = 20;

    // For each byte of the numbers. With fewer elements, counting the digits takes longer than comparing.
    private const int LengthForDigits = 64;

    /// <summary>Returns whether a sort needs a second array of the same length.</summary>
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

    /// <summary>Sorts values that have an order: numbers, Bool, Date, Instant, simple enums, and Text by its UTF-16 units.</summary>
    internal static void Sort<T>(Span<T> items)
    {
        if (typeof(T) == typeof(string))
        {
            MemoryMarshal.CreateSpan(ref Unsafe.As<T, string>(ref MemoryMarshal.GetReference(items)), items.Length)
                .Sort(static (left, right) => string.CompareOrdinal(left, right));
            return;
        }

        if (!UsesDigits<T>(items.Length))
        {
            items.Sort();
            return;
        }

        var scratch = ArrayPool<T>.Shared.Rent(items.Length);
        SortByDigits<T, ValueDigits<T>>(items, scratch.AsSpan(0, items.Length), DigitsOf<T>());
        ArrayPool<T>.Shared.Return(scratch);
    }

    /// <summary>Sorts positions by their keys. <paramref name="scratch"/> is the same as in <see cref="StableSort"/>.</summary>
    internal static void SortByKey<TKey>(Span<VelaKeyedPosition<TKey>> items, Span<VelaKeyedPosition<TKey>> scratch)
    {
        if (UsesDigits<TKey>(items.Length))
        {
            SortByDigits<VelaKeyedPosition<TKey>, VelaKeyOrder<TKey>>(items, scratch, DigitsOf<TKey>());
        }
        else if (typeof(TKey) == typeof(string))
        {
            StableSort(AsTexts(items), AsTexts(scratch), default(VelaTextKeyOrder));
        }
        else
        {
            StableSort(items, scratch, default(VelaKeyOrder<TKey>));
        }
    }

    private static Span<VelaKeyedPosition<string>> AsTexts<TKey>(Span<VelaKeyedPosition<TKey>> items) => MemoryMarshal.CreateSpan(
        ref Unsafe.As<VelaKeyedPosition<TKey>, VelaKeyedPosition<string>>(ref MemoryMarshal.GetReference(items)), items.Length);

    /// <summary>Sorts without moving equal elements. <paramref name="scratch"/> has the same length, or is empty for a few elements.</summary>
    internal static void StableSort<T, TOrder>(Span<T> items, Span<T> scratch, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        if (items.Length <= RunLength)
        {
            SortRun(items, order);
            return;
        }

        var descents = 0;
        var index = 1;

        // The elements of a list that is almost in order are merged. Any other list leaves this loop after a few of them.
        for (; index < items.Length && descents * 16 <= index + 64; index++)
        {
            descents += order.Invoke(items[index], items[index - 1]) < 0 ? 1 : 0;
        }

        if (index < items.Length)
        {
            Divide(items, scratch, order, 2 * BitOperations.Log2((uint)items.Length));
        }
        else if (descents > 0)
        {
            MergeSort(items, scratch, order);
        }
    }

    /// <summary>
    /// Returns how many bytes has the number that <see cref="ToDigits"/> gives for a type, or 0 if it gives none. Such a type is
    /// sorted by the bytes of its numbers, which takes the same time for each element however many there are.
    /// </summary>
    private static int DigitsOf<T>() =>
        typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(float) || typeof(T) == typeof(DateOnly) ? sizeof(uint)
        : typeof(T) == typeof(long) || typeof(T) == typeof(double) || typeof(T) == typeof(VelaInstant) ? sizeof(ulong)
        : 0;

    private static bool UsesDigits<T>(int count) => DigitsOf<T>() > 0 && count >= LengthForDigits * DigitsOf<T>();

    /// <summary>Returns a number without sign that has the same order as the value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ToDigits<T>(T value)
    {
        if (typeof(T) == typeof(int))
        {
            return (uint)((int)(object)value! ^ int.MinValue);
        }

        if (typeof(T) == typeof(uint))
        {
            return (uint)(object)value!;
        }

        if (typeof(T) == typeof(DateOnly))
        {
            return (uint)((DateOnly)(object)value!).DayNumber;
        }

        if (typeof(T) == typeof(long))
        {
            return (ulong)((long)(object)value! ^ long.MinValue);
        }

        if (typeof(T) == typeof(VelaInstant))
        {
            return (ulong)(((VelaInstant)(object)value!).Microseconds ^ long.MinValue);
        }

        if (typeof(T) == typeof(float))
        {
            // Adding zero makes one number of zero and minus zero. The bits of a negative number have the opposite order.
            var bits = BitConverter.SingleToInt32Bits((float)(object)value! + 0f);
            return (uint)(bits ^ ((bits >> 31) | int.MinValue));
        }

        if (typeof(T) == typeof(double))
        {
            var bits = BitConverter.DoubleToInt64Bits((double)(object)value! + 0d);
            return (ulong)(bits ^ ((bits >> 63) | long.MinValue));
        }

        return 0;
    }

    /// <summary>Sorts by the last byte, then by the one before it, and so on. Each step keeps the order of the previous ones.</summary>
    private static void SortByDigits<T, TDigits>(Span<T> items, Span<T> scratch, int digits)
        where TDigits : struct, IVelaDigits<T>
    {
        const int Values = 256;
        Span<int> places = stackalloc int[digits * Values];
        places.Clear();
        var isSorted = true;
        ulong previous = 0;
        foreach (var item in items)
        {
            var number = TDigits.Read(item);
            isSorted &= number >= previous;
            previous = number;
            for (var digit = 0; digit < places.Length; digit += Values)
            {
                places[digit + (byte)number]++;
                number >>= 8;
            }
        }

        if (isSorted)
        {
            return;
        }

        var source = items;
        var target = scratch;
        for (var digit = 0; digit < digits; digit++)
        {
            var shift = digit * 8;
            var next = places.Slice(digit * Values, Values);
            if (next[(byte)(TDigits.Read(source[0]) >> shift)] == items.Length)
            {
                // Every element has the same byte here.
                continue;
            }

            var place = 0;
            foreach (ref var count in next)
            {
                (count, place) = (place, place + count);
            }

            foreach (var item in source)
            {
                target[next[(byte)(TDigits.Read(item) >> shift)]++] = item;
            }

            var sorted = target;
            target = source;
            source = sorted;
        }

        if (source != items)
        {
            source.CopyTo(items);
        }
    }

    /// <summary>
    /// Separates the elements that are smaller than one of them and does the same with each part. It reads the elements one after
    /// another, so the processor can wait for several of them at the same time, which a merge does not allow. Data that still is
    /// not sorted after <paramref name="depth"/> divisions is merged, which is never slow.
    /// </summary>
    private static void Divide<T, TOrder>(Span<T> items, Span<T> scratch, TOrder order, int depth)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        while (items.Length > RunLength)
        {
            if (depth-- == 0)
            {
                MergeSort(items, scratch[..items.Length], order);
                return;
            }

            var pivot = ChoosePivot(items, order);
            var middle = Partition<T, TOrder, SmallerOnes>(items, scratch, pivot, order);
            if (middle == 0)
            {
                // None is smaller, so the elements that are equal to this one are already the first ones of the result.
                middle = Partition<T, TOrder, NotLargerOnes>(items, scratch, pivot, order);
                items = items[middle..];
                continue;
            }

            Divide(items[middle..], scratch, order, depth);
            items = items[..middle];
        }

        SortRun(items, order);
    }

    /// <summary>
    /// Moves the elements that belong to the first part before the other ones and returns how many there are. Both parts keep
    /// their order.
    /// </summary>
    private static int Partition<T, TOrder, TPart>(Span<T> items, Span<T> scratch, int pivotIndex, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
        where TPart : struct, IPart
    {
        var pivot = items[pivotIndex];
        var target = scratch[..items.Length];
        var first = 0;
        for (var index = 0; index < items.Length; index++)
        {
            // The processor cannot guess the part, so the place is a sum and not a jump. The second part grows from the end.
            var item = items[index];
            int step = Unsafe.BitCast<bool, byte>(TPart.HasPivot ? order.Invoke(pivot, item) >= 0 : order.Invoke(item, pivot) < 0);
            if (index == pivotIndex)
            {
                // Both parts must be smaller than the whole, whatever the function answers.
                step = TPart.HasPivot ? 1 : 0;
            }

            target[first + ((items.Length - 1 - index) & (step - 1))] = item;
            first += step;
        }

        target[..first].CopyTo(items);
        var rest = target[first..];
        var place = items[first..];
        for (var index = 0; index < place.Length; index++)
        {
            place[index] = rest[rest.Length - 1 - index];
        }

        return first;
    }

    private static int ChoosePivot<T, TOrder>(ReadOnlySpan<T> items, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        var step = items.Length / 8;
        return items.Length < 128
            ? Median(items, 0, 4 * step, 7 * step, order)
            : Median(
                items,
                Median(items, 0, step, 2 * step, order),
                Median(items, 3 * step, 4 * step, 5 * step, order),
                Median(items, 6 * step, 7 * step, items.Length - 1, order),
                order);
    }

    private static int Median<T, TOrder>(ReadOnlySpan<T> items, int first, int second, int third, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        var isBeforeSecond = order.Invoke(items[first], items[second]) < 0;
        if (isBeforeSecond != (order.Invoke(items[first], items[third]) < 0))
        {
            return first;
        }

        return (order.Invoke(items[second], items[third]) < 0) == isBeforeSecond ? second : third;
    }

    /// <summary>Sorts a few elements and merges the results by pairs. Parts that are already in order are only copied.</summary>
    private static void MergeSort<T, TOrder>(Span<T> items, Span<T> scratch, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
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

    private static void SortRun<T, TOrder>(Span<T> items, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        for (var index = 1; index < items.Length; index++)
        {
            var value = items[index];
            var place = index - 1;
            while (place >= 0 && order.Invoke(value, items[place]) < 0)
            {
                items[place + 1] = items[place];
                place--;
            }

            items[place + 1] = value;
        }
    }

    private static void Merge<T, TOrder>(ReadOnlySpan<T> left, ReadOnlySpan<T> right, Span<T> target, TOrder order)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        var first = 0;
        var second = 0;
        if (right.Length > 0 && order.Invoke(right[0], left[^1]) < 0)
        {
            while (first < left.Length && second < right.Length)
            {
                target[first + second] = order.Invoke(right[second], left[first]) < 0 ? right[second++] : left[first++];
            }
        }

        left[first..].CopyTo(target[(first + second)..]);
        right[second..].CopyTo(target[(left.Length + second)..]);
    }

    /// <summary>Says which elements go to the first part when <see cref="Partition"/> divides them.</summary>
    private interface IPart
    {
        static abstract bool HasPivot { get; }
    }

    private readonly struct SmallerOnes : IPart
    {
        public static bool HasPivot => false;
    }

    private readonly struct NotLargerOnes : IPart
    {
        public static bool HasPivot => true;
    }

    private readonly struct ValueDigits<T> : IVelaDigits<T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Read(T item) => ToDigits(item);
    }
}

/// <summary>Gives the number that has the same order as an element.</summary>
internal interface IVelaDigits<T>
{
    static abstract ulong Read(T item);
}

/// <summary>The key of an element and its position in the list, which is what a sort by key moves.</summary>
internal struct VelaKeyedPosition<TKey>(TKey key, int position)
{
    public readonly TKey Key = key;
    public int Position = position;
}

internal readonly struct VelaKeyOrder<TKey> : IVelaFunction<VelaKeyedPosition<TKey>, VelaKeyedPosition<TKey>, int>, IVelaDigits<VelaKeyedPosition<TKey>>
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Read(VelaKeyedPosition<TKey> item) => VelaSorting.ToDigits(item.Key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Invoke(VelaKeyedPosition<TKey> left, VelaKeyedPosition<TKey> right) => VelaCompare.Compare(left.Key, right.Key);
}

/// <summary>Orders by a Text. It is not generic, as <see cref="VelaSorting"/> says.</summary>
internal readonly struct VelaTextKeyOrder : IVelaFunction<VelaKeyedPosition<string>, VelaKeyedPosition<string>, int>
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Invoke(VelaKeyedPosition<string> left, VelaKeyedPosition<string> right) => string.CompareOrdinal(left.Key, right.Key);
}
