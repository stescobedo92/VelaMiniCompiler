using System.Buffers;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <content>
/// The sort of numbers on several cores. All of them move the elements to groups by the first digit in which the numbers are
/// different, and then each core sorts some of the groups. A merge would read all the elements again for each pair of parts.
/// </content>
internal static partial class VelaSorting
{
    // With fewer elements, one core sorts them in less time than it takes to divide them.
    private const int LengthForDivision = 32768;

    // How many elements at least has each part that counts and moves its elements.
    private const int LengthOfDivisionPart = 8192;

    /// <summary>Sorts entries by their numbers, using a second array of the same length. Equal numbers keep their order.</summary>
    private static void SortNumbers<TEntry, TNumbers>(TEntry[] entries, TEntry[] scratch, int count, TNumbers numbers, string sourceLocation)
        where TNumbers : struct, INumbers<TEntry>
    {
        if (count >= LengthForDivision && Environment.ProcessorCount > 1)
        {
            Divide(new Division<TEntry>(entries, scratch, 0, count, false), numbers, sourceLocation);
            return;
        }

        var items = entries.AsSpan(0, count);
        var sorted = numbers.Sort(items, scratch.AsSpan(0, count), 64);
        if (sorted != items)
        {
            sorted.CopyTo(items);
        }
    }

    private static void Divide<TEntry, TNumbers>(Division<TEntry> division, TNumbers numbers, string sourceLocation)
        where TNumbers : struct, INumbers<TEntry>
    {
        var count = division.Count;
        var found = new Difference[VelaParallelWork.PartsOf(count)];
        VelaParallelWork.Run(count, new FindDifference<TEntry, TNumbers>(division, numbers, found), null, sourceLocation);
        var different = 0UL;
        var isSorted = true;
        foreach (var part in found)
        {
            different |= part.Bits;
            isSorted &= part.IsSorted;
        }

        if (isSorted)
        {
            if (division.IsForTarget)
            {
                VelaParallelWork.Run(count, new CopyRange<TEntry>(division.Source, division.Target, division.Start), null, sourceLocation);
            }

            return;
        }

        var bits = BitsOf(different);
        var shift = numbers.ShiftOf(bits);
        var groups = 1 << (bits - shift);
        var runs = Math.Min(MaximumRuns, count / LengthOfDivisionPart);
        var places = ArrayPool<int>.Shared.Rent(runs * groups);
        Array.Clear(places, 0, runs * groups);
        VelaParallelWork.Run(runs, new CountGroups<TEntry, TNumbers>(division, numbers, places, runs, groups, shift), null, sourceLocation);

        // The elements of a group come in the order of the parts, so equal ones keep their order.
        var starts = ArrayPool<int>.Shared.Rent(groups + 1);
        var place = division.Start;
        for (var group = 0; group < groups; group++)
        {
            starts[group] = place;
            for (var index = group; index < runs * groups; index += groups)
            {
                (places[index], place) = (place, place + places[index]);
            }
        }

        starts[groups] = place;
        VelaParallelWork.Run(runs, new MoveToGroups<TEntry, TNumbers>(division, numbers, places, runs, groups, shift), null, sourceLocation);
        ArrayPool<int>.Shared.Return(places);

        // Most of the elements can be in one group, when some numbers are far from the other ones. All the cores divide it again.
        var largest = Math.Max(LengthForDivision, count / 16);
        VelaParallelWork.Run(groups, new SortGroups<TEntry, TNumbers>(division, numbers, starts, shift, largest), null, sourceLocation);
        for (var group = 0; group < groups; group++)
        {
            var length = starts[group + 1] - starts[group];
            if (length > largest)
            {
                Divide(new Division<TEntry>(division.Target, division.Source, starts[group], length, !division.IsForTarget), numbers, sourceLocation);
            }
        }

        ArrayPool<int>.Shared.Return(starts);
    }

    /// <summary>Reads the numbers of some entries and sorts a few of them on one core.</summary>
    private interface INumbers<TEntry>
    {
        ulong Read(TEntry entry);

        /// <summary>Returns the first bit of the digit that divides numbers that are different in some of the first bits.</summary>
        int ShiftOf(int bits);

        /// <summary>Sorts entries that are different only in the first bits, and returns which of the two spans has the result.</summary>
        Span<TEntry> Sort(Span<TEntry> entries, Span<TEntry> scratch, int bits);
    }

    /// <summary>The entries that are the values of <see cref="ToDigits"/>, or that have one of them as their key.</summary>
    private readonly struct DigitNumbers<TEntry, TDigits, TShort> : INumbers<TEntry>
        where TDigits : struct, IVelaDigits<TEntry>
        where TShort : struct, IShortSort<TEntry>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Read(TEntry entry) => TDigits.Read(entry);

        // The sort of each group works with whole bytes. The digit has from 5 to 12 bits.
        public int ShiftOf(int bits) => bits < 5 ? 0 : (bits - 5) / 8 * 8;

        public Span<TEntry> Sort(Span<TEntry> entries, Span<TEntry> scratch, int bits)
        {
            var digits = Math.Min((bits + 7) / 8, default(TShort).Digits);
            if (entries.Length >= LengthForDigits * digits)
            {
                return MoveByDigits<TEntry, TDigits>(entries, scratch, digits);
            }

            default(TShort).Sort(entries, scratch);
            return entries;
        }
    }

    /// <summary>Sorts a few entries, for which it is not worth counting digits.</summary>
    private interface IShortSort<TEntry>
    {
        int Digits { get; }

        void Sort(Span<TEntry> entries, Span<TEntry> scratch);
    }

    private readonly struct ShortValues<T> : IShortSort<T>
    {
        public int Digits => DigitsOf<T>();

        public void Sort(Span<T> entries, Span<T> scratch) => entries.Sort();
    }

    private readonly struct ShortKeys<TKey> : IShortSort<VelaKeyedPosition<TKey>>
    {
        public int Digits => DigitsOf<TKey>();

        public void Sort(Span<VelaKeyedPosition<TKey>> entries, Span<VelaKeyedPosition<TKey>> scratch) => StableSort(entries, scratch, default(VelaKeyOrder<TKey>));
    }

    /// <summary>Numbers whose last bits are the position of the element, so all of them are different and start in order.</summary>
    private readonly struct PackedNumbers(int positionBits, int keyBits) : INumbers<ulong>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong Read(ulong entry) => entry;

        public int ShiftOf(int bits) => bits - positionBits <= MaximumDigitBits ? positionBits : bits - MinimumDigitBits;

        public Span<ulong> Sort(Span<ulong> entries, Span<ulong> scratch, int bits)
        {
            var different = Math.Min(bits - positionBits, keyBits);
            if (different == 0)
            {
                return entries;
            }

            if (entries.Length < LengthForNumbers)
            {
                entries.Sort();
                return entries;
            }

            return SortBits(entries, scratch, positionBits, different);
        }
    }

    /// <summary>Some entries to sort.</summary>
    /// <param name="Source">Where they are.</param>
    /// <param name="Target">A second array, with free places at the same positions.</param>
    /// <param name="Start">The first of them.</param>
    /// <param name="Count">How many there are.</param>
    /// <param name="IsForTarget">Whether the result has to be in the second array.</param>
    private readonly record struct Division<TEntry>(TEntry[] Source, TEntry[] Target, int Start, int Count, bool IsForTarget);

    /// <summary>The bits in which some numbers are different, and whether they are in order.</summary>
    private readonly record struct Difference(ulong Bits, bool IsSorted);

    private readonly struct FindDifference<TEntry, TNumbers>(Division<TEntry> division, TNumbers numbers, Difference[] found) : IVelaPart
        where TNumbers : struct, INumbers<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            var reader = numbers;
            var entries = division.Source.AsSpan(division.Start, division.Count);
            var first = reader.Read(entries[0]);
            var previous = start == 0 ? first : reader.Read(entries[(int)start - 1]);
            var different = 0UL;
            var isSorted = true;
            foreach (var entry in entries[(int)start..(int)end])
            {
                var number = reader.Read(entry);
                different |= number ^ first;
                isSorted &= number >= previous;
                previous = number;
            }

            found[part] = new Difference(different, isSorted);
        }
    }

    private readonly struct CountGroups<TEntry, TNumbers>(Division<TEntry> division, TNumbers numbers, int[] places, int runs, int groups, int shift) : IVelaPart
        where TNumbers : struct, INumbers<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            var reader = numbers;
            for (var run = (int)start; run < end; run++)
            {
                var counts = places.AsSpan(run * groups, groups);
                var first = division.Start + RunStart(division.Count, runs, run);
                foreach (var entry in division.Source.AsSpan(first, division.Start + RunStart(division.Count, runs, run + 1) - first))
                {
                    counts[(int)(reader.Read(entry) >> shift) & (counts.Length - 1)]++;
                }
            }
        }
    }

    private readonly struct MoveToGroups<TEntry, TNumbers>(Division<TEntry> division, TNumbers numbers, int[] places, int runs, int groups, int shift) : IVelaPart
        where TNumbers : struct, INumbers<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            var reader = numbers;
            var target = division.Target;
            for (var run = (int)start; run < end; run++)
            {
                var next = places.AsSpan(run * groups, groups);
                var first = division.Start + RunStart(division.Count, runs, run);
                foreach (var entry in division.Source.AsSpan(first, division.Start + RunStart(division.Count, runs, run + 1) - first))
                {
                    target[next[(int)(reader.Read(entry) >> shift) & (next.Length - 1)]++] = entry;
                }
            }
        }
    }

    private readonly struct SortGroups<TEntry, TNumbers>(Division<TEntry> division, TNumbers numbers, int[] starts, int shift, int largest) : IVelaPart
        where TNumbers : struct, INumbers<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            var sorter = numbers;

            // The first digit was the last one when there are no other bits to sort.
            var isDone = sorter.ShiftOf(shift) == shift;
            for (var group = (int)start; group < end; group++)
            {
                var first = starts[group];
                var length = starts[group + 1] - first;
                if (length == 0 || length > largest)
                {
                    continue;
                }

                var moved = division.Target.AsSpan(first, length);
                var other = division.Source.AsSpan(first, length);
                var sorted = isDone || length == 1 ? moved : sorter.Sort(moved, other, shift);
                var result = division.IsForTarget ? moved : other;
                if (sorted != result)
                {
                    sorted.CopyTo(result);
                }
            }
        }
    }

    private readonly struct CopyRange<TEntry>(TEntry[] source, TEntry[] target, int first) : IVelaPart
    {
        public void Run(int part, long start, long end) => Array.Copy(source, first + start, target, first + start, end - start);
    }
}
