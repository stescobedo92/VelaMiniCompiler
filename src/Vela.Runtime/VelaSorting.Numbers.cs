using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <content>
/// The sort of elements by numbers. It keeps only the bits in which the numbers are different and adds the position of the
/// element, which usually fits in 64 bits. A sort of these numbers reads the elements once before it and once after it.
/// </content>
internal static partial class VelaSorting
{
    // With fewer elements, it takes longer to read the numbers and to clear the counters than to compare the elements.
    private const int LengthForNumbers = 192;

    private const int MaximumDigitBits = 11;
    private const int MinimumDigitBits = 8;

    /// <summary>Returns whether <see cref="ToDigits"/> gives a number for each value of a type.</summary>
    internal static bool IsNumber<TKey>() => DigitsOf<TKey>() > 0;

    /// <summary>Returns whether it is worth reading the numbers of so few elements.</summary>
    internal static bool UsesNumbers(int count) => count >= LengthForNumbers;

    /// <summary>
    /// Sorts by the numbers of each element. Returns false, without changing anything, when the numbers do not decide the
    /// order or do not fit, so that the elements have to be compared.
    /// </summary>
    internal static bool TrySortByKeys<T, TKeys>(Span<T> items)
        where TKeys : struct, IVelaKeys<T>
    {
        var count = items.Length;
        var firstRented = ArrayPool<ulong>.Shared.Rent(count);
        var secondRented = ArrayPool<ulong>.Shared.Rent(count);
        var thirdRented = TKeys.Count > 2 ? ArrayPool<ulong>.Shared.Rent(count) : [];
        try
        {
            var first = firstRented.AsSpan(0, count);
            var second = secondRented.AsSpan(0, count);
            var third = thirdRented.AsSpan(0, TKeys.Count > 2 ? count : 0);
            var keys = default(TKeys);
            var firstLimits = NumberLimits.None;
            var secondLimits = NumberLimits.None;
            var thirdLimits = NumberLimits.None;
            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                first[index] = firstLimits.Include(keys.ReadKey(item, 0));
                if (TKeys.Count > 1)
                {
                    second[index] = secondLimits.Include(keys.ReadKey(item, 1));
                }

                if (TKeys.Count > 2)
                {
                    third[index] = thirdLimits.Include(keys.ReadKey(item, 2));
                }
            }

            if (!firstLimits.HasOrder((TKeys.Subtracted & 1) != 0)
                || (TKeys.Count > 1 && !secondLimits.HasOrder((TKeys.Subtracted & 2) != 0))
                || (TKeys.Count > 2 && !thirdLimits.HasOrder((TKeys.Subtracted & 4) != 0)))
            {
                return false;
            }

            var secondBits = TKeys.Count > 1 ? secondLimits.Bits : 0;
            var thirdBits = TKeys.Count > 2 ? thirdLimits.Bits : 0;
            var bits = firstLimits.Bits + secondBits + thirdBits;
            if (bits > 64)
            {
                return false;
            }

            if (TKeys.Count > 1)
            {
                for (var index = 0; index < first.Length; index++)
                {
                    // A shift of 64 bits does nothing, but then there are no other bits.
                    var number = ((first[index] - firstLimits.Minimum) << secondBits) | (second[index] - secondLimits.Minimum);
                    first[index] = TKeys.Count > 2 ? (number << thirdBits) | (third[index] - thirdLimits.Minimum) : number;
                }
            }

            SortByNumbers(items, first, second, TKeys.Count > 1 ? 0 : firstLimits.Minimum, bits);
            return true;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(firstRented);
            ArrayPool<ulong>.Shared.Return(secondRented);
            if (thirdRented.Length > 0)
            {
                ArrayPool<ulong>.Shared.Return(thirdRented);
            }
        }
    }

    /// <summary>Sorts elements by the numbers of <see cref="ToDigits"/>, which are lost.</summary>
    internal static void SortByNumbers<T>(Span<T> items, Span<ulong> numbers, Span<ulong> scratch)
    {
        var minimum = ulong.MaxValue;
        var maximum = ulong.MinValue;
        foreach (var number in numbers)
        {
            minimum = Math.Min(minimum, number);
            maximum = Math.Max(maximum, number);
        }

        SortByNumbers(items, numbers, scratch, minimum, BitsOf(maximum - minimum));
    }

    /// <param name="items">The elements. The ones with the same number keep their order.</param>
    /// <param name="numbers">The number of each element, which is lost.</param>
    /// <param name="scratch">A second array of the same length.</param>
    /// <param name="minimum">The smallest number.</param>
    /// <param name="bits">How many bits the difference with the smallest one needs.</param>
    private static void SortByNumbers<T>(Span<T> items, Span<ulong> numbers, Span<ulong> scratch, ulong minimum, int bits)
    {
        if (bits == 0)
        {
            return;
        }

        var positionBits = BitOperations.Log2((uint)items.Length) + 1;
        if (bits + positionBits > 64)
        {
            SortByWideNumbers(items, numbers, minimum, bits);
            return;
        }

        var isSorted = true;
        ulong previous = 0;
        for (var index = 0; index < numbers.Length; index++)
        {
            var number = ((numbers[index] - minimum) << positionBits) | (uint)index;
            numbers[index] = number;
            isSorted &= number > previous || index == 0;
            previous = number;
        }

        if (isSorted)
        {
            return;
        }

        var sorted = SortBits(numbers, scratch, positionBits, bits);
        var copy = ArrayPool<T>.Shared.Rent(items.Length);
        items.CopyTo(copy);
        var mask = (1UL << positionBits) - 1;
        for (var index = 0; index < items.Length; index++)
        {
            items[index] = copy[(int)(sorted[index] & mask)];
        }

        Return(copy, items.Length);
    }

    /// <summary>Sorts by numbers that leave no place for the position of the element.</summary>
    private static void SortByWideNumbers<T>(Span<T> items, ReadOnlySpan<ulong> numbers, ulong minimum, int bits)
    {
        var count = items.Length;
        var entries = ArrayPool<VelaKeyedPosition<ulong>>.Shared.Rent(count);
        var scratch = ArrayPool<VelaKeyedPosition<ulong>>.Shared.Rent(count);
        for (var index = 0; index < numbers.Length; index++)
        {
            entries[index] = new VelaKeyedPosition<ulong>(numbers[index] - minimum, index);
        }

        var sorted = entries.AsSpan(0, count);
        if (count < LengthForDigits * sizeof(ulong))
        {
            StableSort(sorted, scratch.AsSpan(0, count), default(VelaKeyOrder<ulong>));
        }
        else
        {
            SortByDigits<VelaKeyedPosition<ulong>, VelaKeyOrder<ulong>>(sorted, scratch.AsSpan(0, count), (bits + 7) / 8);
        }

        var copy = ArrayPool<T>.Shared.Rent(count);
        items.CopyTo(copy);
        for (var index = 0; index < items.Length; index++)
        {
            items[index] = copy[sorted[index].Position];
        }

        Return(copy, count);
        ArrayPool<VelaKeyedPosition<ulong>>.Shared.Return(entries);
        ArrayPool<VelaKeyedPosition<ulong>>.Shared.Return(scratch);
    }

    /// <summary>
    /// Sorts by some of the bits, a digit at a time from the last one, and returns the array with the result. Each step
    /// keeps the order of the previous ones.
    /// </summary>
    private static Span<ulong> SortBits(Span<ulong> numbers, Span<ulong> scratch, int firstBit, int bits)
    {
        var widest = Math.Clamp(BitOperations.Log2((uint)numbers.Length) - 2, MinimumDigitBits, MaximumDigitBits);
        var digits = (bits + widest - 1) / widest;
        var width = (bits + digits - 1) / digits;
        var values = 1 << width;
        var rented = ArrayPool<int>.Shared.Rent(digits * values);
        var places = rented.AsSpan(0, digits * values);
        places.Clear();
        var mask = (ulong)values - 1;
        foreach (var number in numbers)
        {
            var rest = number >> firstBit;
            for (var digit = 0; digit < places.Length; digit += values)
            {
                places[digit + (int)(rest & mask)]++;
                rest >>= width;
            }
        }

        var source = numbers;
        var target = scratch;
        for (var digit = 0; digit < digits; digit++)
        {
            var next = places.Slice(digit * values, values);
            var shift = firstBit + (digit * width);
            if (next[(int)((source[0] >> shift) & mask)] == source.Length)
            {
                // Every number has the same digit here.
                continue;
            }

            var place = 0;
            foreach (ref var count in next)
            {
                (count, place) = (place, place + count);
            }

            foreach (var number in source)
            {
                target[next[(int)((number >> shift) & mask)]++] = number;
            }

            var sorted = target;
            target = source;
            source = sorted;
        }

        ArrayPool<int>.Shared.Return(rented);
        return source;
    }

    private static int BitsOf(ulong number) => 64 - BitOperations.LeadingZeroCount(number);

    /// <summary>The smallest and the largest of the numbers that were read, as numbers without sign.</summary>
    private struct NumberLimits
    {
        public static NumberLimits None => new() { Minimum = ulong.MaxValue };

        public ulong Minimum { get; private set; }

        private ulong Maximum { get; set; }

        public readonly int Bits => Maximum < Minimum ? 0 : BitsOf(Maximum - Minimum);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Include(long key)
        {
            var number = (ulong)(key ^ long.MinValue);
            Minimum = Math.Min(Minimum, number);
            Maximum = Math.Max(Maximum, number);
            return number;
        }

        public void Include(in NumberLimits other)
        {
            Minimum = Math.Min(Minimum, other.Minimum);
            Maximum = Math.Max(Maximum, other.Maximum);
        }

        /// <summary>Returns how far a number is from the smallest one.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ulong Distance(long key) => (ulong)(key ^ long.MinValue) - Minimum;

        /// <summary>
        /// Returns whether the numbers have the order that the function gives to the elements: none of them is a NaN, which
        /// has the largest number, or the smallest one in a descending order, and no subtraction fails.
        /// </summary>
        public readonly bool HasOrder(bool isSubtracted) => Minimum != ulong.MinValue && Maximum != ulong.MaxValue
            && (!isSubtracted || Maximum - Minimum <= int.MaxValue);
    }
}
