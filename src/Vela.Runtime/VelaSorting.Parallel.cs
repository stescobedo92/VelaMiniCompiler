using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <content>
/// The sorts on several cores. Each core sorts a part of the elements, and then all of them merge the parts by pairs. The
/// result is the one of the sorts on one core, because every step keeps the order of equal elements.
/// </content>
internal static partial class VelaSorting
{
    // With fewer elements, waking up the other threads takes longer than the sort.
    private const int LengthForThreads = 8192;

    // How many parts are sorted at once. More of them would need another merge of all the elements.
    private const int MaximumRuns = 32;

    // The merges are divided into pieces of about this many elements.
    private const int MergeLength = 16384;

    private static bool UsesThreads(int count) => count >= LengthForThreads && Environment.ProcessorCount > 1;

    /// <summary>Sorts values that have an order, as <see cref="Sort"/> does.</summary>
    internal static void SortInParallel<T>(T[] items, int count, string sourceLocation)
    {
        if (!UsesThreads(count))
        {
            Sort(items.AsSpan(0, count));
            return;
        }

        var scratch = ArrayPool<T>.Shared.Rent(count);
        try
        {
            if (typeof(T) == typeof(string))
            {
                MergeInto((string[])(object)items, (string[])(object)scratch, count, default(TextSorter), sourceLocation);
            }
            else
            {
                MergeInto(items, scratch, count, default(ValueSorter<T>), sourceLocation);
            }
        }
        finally
        {
            Return(scratch, count);
        }
    }

    /// <summary>Sorts by a key, which the function gives once for each element.</summary>
    internal static void SortByInParallel<T, TKey, TFunction>(T[] items, int count, TFunction key, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, TKey>
    {
        var entries = ArrayPool<VelaKeyedPosition<TKey>>.Shared.Rent(count);
        var scratch = ArrayPool<VelaKeyedPosition<TKey>>.Shared.Rent(count);
        try
        {
            VelaParallelWork.Run(count, new ReadKeys<T, TKey, TFunction>(items, key, entries), null, sourceLocation);
            if (typeof(TKey) == typeof(string))
            {
                SortRuns((VelaKeyedPosition<string>[])(object)entries, (VelaKeyedPosition<string>[])(object)scratch, count, default(TextKeySorter), sourceLocation);
            }
            else
            {
                SortRuns(entries, scratch, count, default(KeySorter<TKey>), sourceLocation);
            }

            Arrange(items, count, new KeyedPositions<TKey>(entries), sourceLocation);
        }
        finally
        {
            Return(entries, count);
            Return(scratch, count);
        }
    }

    /// <summary>Sorts with a function that compares two elements. Nothing changes when it fails.</summary>
    internal static void SortWithInParallel<T, TOrder>(T[] items, int count, TOrder order, string sourceLocation)
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        var positions = ArrayPool<int>.Shared.Rent(Math.Max(count, 1));
        var scratch = ArrayPool<int>.Shared.Rent(Math.Max(count, 1));
        try
        {
            for (var index = 0; index < count; index++)
            {
                positions[index] = index;
            }

            SortRuns(positions, scratch, count, new PositionSorter<T, TOrder>(items, count, order), sourceLocation);
            Arrange(items, count, new Positions(positions), sourceLocation);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(positions);
            ArrayPool<int>.Shared.Return(scratch);
        }
    }

    /// <summary>Sorts by the numbers of each element, or returns false when they do not decide the order. See <see cref="TrySortByKeys"/>.</summary>
    internal static bool TrySortByKeysInParallel<T, TKeys>(T[] items, int count, string sourceLocation)
        where TKeys : struct, IVelaKeys<T>
    {
        if (!UsesThreads(count))
        {
            return UsesNumbers(count) && TrySortByKeys<T, TKeys>(items.AsSpan(0, count));
        }

        var numbers = ArrayPool<ulong>.Shared.Rent(count);
        var scratch = ArrayPool<ulong>.Shared.Rent(count);
        try
        {
            var limits = new KeyLimits[VelaParallelWork.PartsOf(count)];
            VelaParallelWork.Run(count, new FindLimits<T, TKeys>(items, limits), null, sourceLocation);
            var all = KeyLimits.None;
            foreach (var part in limits)
            {
                all.Include(part);
            }

            var positionBits = BitOperations.Log2((uint)count) + 1;
            if (!all.HaveOrder(TKeys.Count, TKeys.Subtracted) || all.Bits(TKeys.Count) + positionBits > 64)
            {
                return false;
            }

            VelaParallelWork.Run(count, new PackKeys<T, TKeys>(items, numbers, all, positionBits), null, sourceLocation);
            SortRuns(numbers, scratch, count, new NumberSorter(positionBits, all.Bits(TKeys.Count)), sourceLocation);
            Arrange(items, count, new PackedPositions(numbers, positionBits), sourceLocation);
            return true;
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(numbers);
            ArrayPool<ulong>.Shared.Return(scratch);
        }
    }

    private static void MergeInto<T, TSorter>(T[] items, T[] scratch, int count, TSorter sorter, string sourceLocation)
        where TSorter : struct, ISorter<T> => SortRuns(items, scratch, count, sorter, sourceLocation);

    /// <summary>Sorts entries, using a second array of the same length.</summary>
    private static void SortRuns<TEntry, TSorter>(TEntry[] entries, TEntry[] scratch, int count, TSorter sorter, string sourceLocation)
        where TSorter : struct, ISorter<TEntry>
    {
        if (!UsesThreads(count))
        {
            sorter.Sort(entries.AsSpan(0, count), scratch.AsSpan(0, count));
            return;
        }

        // The number of parts depends on the elements and not on the cores, so that a wrong function gives the same result everywhere.
        var runs = Math.Min(MaximumRuns, 1 << BitOperations.Log2((uint)(count / (LengthForThreads / 4))));
        VelaParallelWork.Run(runs, new SortRunPart<TEntry, TSorter>(entries, scratch, count, runs, sorter), null, sourceLocation);
        var source = entries;
        var target = scratch;
        for (; runs > 1; runs /= 2)
        {
            var pieces = DivideMerges(source, count, runs, sorter);
            VelaParallelWork.Run(pieces.Count, new MergePart<TEntry, TSorter>(source, target, pieces, sorter), null, sourceLocation);
            (source, target) = (target, source);
        }

        if (source != entries)
        {
            VelaParallelWork.Run(count, new CopyPart<TEntry>(source, entries), null, sourceLocation);
        }
    }

    private static int RunStart(int count, int runs, int run) => (int)((long)count * run / runs);

    /// <summary>Divides the merges of all the pairs into pieces that can be done at the same time.</summary>
    private static List<MergePiece> DivideMerges<TEntry, TSorter>(TEntry[] source, int count, int runs, TSorter sorter)
        where TSorter : struct, ISorter<TEntry>
    {
        var pieces = new List<MergePiece>((count / MergeLength) + runs);
        for (var run = 0; run < runs; run += 2)
        {
            var start = RunStart(count, runs, run);
            var middle = RunStart(count, runs, run + 1);
            var end = RunStart(count, runs, run + 2);
            var left = source.AsSpan(start, middle - start);
            var right = source.AsSpan(middle, end - middle);
            var parts = Math.Max(1, (end - start) / MergeLength);
            var fromLeft = 0;
            var fromRight = 0;
            for (var part = 1; part <= parts; part++)
            {
                var length = RunStart(end - start, parts, part);
                var untilLeft = part == parts ? left.Length : FindSplit(left, right, fromLeft, fromRight, length, sorter);
                var untilRight = length - untilLeft;
                pieces.Add(new MergePiece(start + fromLeft, start + untilLeft, middle + fromRight, middle + untilRight, start + fromLeft + fromRight));
                fromLeft = untilLeft;
                fromRight = untilRight;
            }
        }

        return pieces;
    }

    /// <summary>
    /// Returns how many of the first <paramref name="length"/> elements of the merge come from the left side. The answer is
    /// never before the previous split, not even with a function that gives contradictory answers.
    /// </summary>
    private static int FindSplit<TEntry, TSorter>(ReadOnlySpan<TEntry> left, ReadOnlySpan<TEntry> right, int fromLeft, int fromRight, int length, TSorter sorter)
        where TSorter : struct, ISorter<TEntry>
    {
        var low = Math.Max(fromLeft, length - right.Length);
        var high = Math.Min(left.Length, length - fromRight);
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (sorter.IsBefore(right[length - middle - 1], left[middle]))
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    /// <summary>Moves the elements to the places that a sort found for them.</summary>
    private static void Arrange<T, TPositions>(T[] items, int count, TPositions positions, string sourceLocation)
        where TPositions : struct, IPositions
    {
        var copy = ArrayPool<T>.Shared.Rent(count);
        VelaParallelWork.Run(count, new CopyPart<T>(items, copy), null, sourceLocation);
        VelaParallelWork.Run(count, new ArrangePart<T, TPositions>(copy, items, positions), null, sourceLocation);
        Return(copy, count);
    }

    /// <summary>Sorts a part of the entries and compares two of them.</summary>
    private interface ISorter<TEntry>
    {
        void Sort(Span<TEntry> run, Span<TEntry> scratch);

        bool IsBefore(TEntry left, TEntry right);
    }

    private readonly struct ValueSorter<T> : ISorter<T>
    {
        public void Sort(Span<T> run, Span<T> scratch) => VelaSorting.Sort(run);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsBefore(T left, T right) => DigitsOf<T>() > 0 ? ToDigits(left) < ToDigits(right) : VelaCompare.Compare(left, right) < 0;
    }

    private readonly struct TextSorter : ISorter<string>
    {
        public void Sort(Span<string> run, Span<string> scratch) => VelaSorting.Sort(run);

        public bool IsBefore(string left, string right) => string.CompareOrdinal(left, right) < 0;
    }

    private readonly struct KeySorter<TKey> : ISorter<VelaKeyedPosition<TKey>>
    {
        public void Sort(Span<VelaKeyedPosition<TKey>> run, Span<VelaKeyedPosition<TKey>> scratch)
        {
            if (UsesDigits<TKey>(run.Length))
            {
                SortByDigits<VelaKeyedPosition<TKey>, VelaKeyOrder<TKey>>(run, scratch, DigitsOf<TKey>());
            }
            else
            {
                StableSort(run, scratch, default(VelaKeyOrder<TKey>));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsBefore(VelaKeyedPosition<TKey> left, VelaKeyedPosition<TKey> right) =>
            DigitsOf<TKey>() > 0 ? ToDigits(left.Key) < ToDigits(right.Key) : VelaCompare.Compare(left.Key, right.Key) < 0;
    }

    private readonly struct TextKeySorter : ISorter<VelaKeyedPosition<string>>
    {
        public void Sort(Span<VelaKeyedPosition<string>> run, Span<VelaKeyedPosition<string>> scratch) => StableSort(run, scratch, default(VelaTextKeyOrder));

        public bool IsBefore(VelaKeyedPosition<string> left, VelaKeyedPosition<string> right) => string.CompareOrdinal(left.Key, right.Key) < 0;
    }

    private readonly struct PositionSorter<T, TOrder>(T[] items, int count, TOrder order) : ISorter<int>
        where TOrder : struct, IVelaFunction<T, T, int>
    {
        public void Sort(Span<int> run, Span<int> scratch) => StableSort<T, int, TOrder, ItsPosition>(items.AsSpan(0, count), run, scratch, order);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsBefore(int left, int right) => order.Invoke(items[left], items[right]) < 0;
    }

    /// <summary>Sorts numbers whose last bits are the position of the element, so all of them are different.</summary>
    private readonly struct NumberSorter(int positionBits, int bits) : ISorter<ulong>
    {
        public void Sort(Span<ulong> run, Span<ulong> scratch)
        {
            if (bits == 0)
            {
                return;
            }

            var sorted = SortBits(run, scratch, positionBits, bits);
            if (sorted != run)
            {
                sorted.CopyTo(run);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsBefore(ulong left, ulong right) => left < right;
    }

    /// <summary>The elements that a thread merges: a part of the left side and one of the right side.</summary>
    private readonly record struct MergePiece(int Left, int LeftEnd, int Right, int RightEnd, int Target);

    private readonly struct SortRunPart<TEntry, TSorter>(TEntry[] entries, TEntry[] scratch, int count, int runs, TSorter sorter) : IVelaPart
        where TSorter : struct, ISorter<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            for (var run = (int)start; run < end; run++)
            {
                var first = RunStart(count, runs, run);
                var length = RunStart(count, runs, run + 1) - first;
                sorter.Sort(entries.AsSpan(first, length), scratch.AsSpan(first, length));
            }
        }
    }

    private readonly struct MergePart<TEntry, TSorter>(TEntry[] source, TEntry[] target, List<MergePiece> pieces, TSorter sorter) : IVelaPart
        where TSorter : struct, ISorter<TEntry>
    {
        public void Run(int part, long start, long end)
        {
            for (var index = (int)start; index < end; index++)
            {
                var piece = pieces[index];
                Merge(source.AsSpan(piece.Left, piece.LeftEnd - piece.Left), source.AsSpan(piece.Right, piece.RightEnd - piece.Right), target.AsSpan(piece.Target), sorter);
            }
        }

        private static void Merge(ReadOnlySpan<TEntry> left, ReadOnlySpan<TEntry> right, Span<TEntry> target, TSorter sorter)
        {
            var first = 0;
            var second = 0;
            while (first < left.Length && second < right.Length)
            {
                // The processor cannot guess the side, so both elements are read and only one of the places advances.
                var one = left[first];
                var two = right[second];
                var isRight = sorter.IsBefore(two, one);
                target[first + second] = isRight ? two : one;
                int step = Unsafe.BitCast<bool, byte>(isRight);
                second += step;
                first += 1 - step;
            }

            left[first..].CopyTo(target[(first + second)..]);
            right[second..].CopyTo(target[(left.Length + second)..]);
        }
    }

    private readonly struct CopyPart<T>(T[] source, T[] target) : IVelaPart
    {
        public void Run(int part, long start, long end) => Array.Copy(source, start, target, start, end - start);
    }

    private readonly struct ArrangePart<T, TPositions>(T[] source, T[] target, TPositions positions) : IVelaPart
        where TPositions : struct, IPositions
    {
        public void Run(int part, long start, long end)
        {
            var places = positions;
            var from = source;
            var to = target;
            for (var index = (int)start; index < end; index++)
            {
                to[index] = from[places.Get(index)];
            }
        }
    }

    private readonly struct ReadKeys<T, TKey, TFunction>(T[] items, TFunction key, VelaKeyedPosition<TKey>[] entries) : IVelaPart
        where TFunction : struct, IVelaFunction<T, TKey>
    {
        public void Run(int part, long start, long end)
        {
            var called = key;
            for (var index = (int)start; index < end; index++)
            {
                entries[index] = new VelaKeyedPosition<TKey>(called.Invoke(items[index]), index);
            }
        }
    }

    private readonly struct FindLimits<T, TKeys>(T[] items, KeyLimits[] limits) : IVelaPart
        where TKeys : struct, IVelaKeys<T>
    {
        public void Run(int part, long start, long end)
        {
            var keys = default(TKeys);
            var found = KeyLimits.None;
            for (var index = (int)start; index < end; index++)
            {
                var item = items[index];
                _ = found.First.Include(keys.ReadKey(item, 0));
                if (TKeys.Count > 1)
                {
                    _ = found.Second.Include(keys.ReadKey(item, 1));
                }

                if (TKeys.Count > 2)
                {
                    _ = found.Third.Include(keys.ReadKey(item, 2));
                }
            }

            limits[part] = found;
        }
    }

    private readonly struct PackKeys<T, TKeys>(T[] items, ulong[] numbers, KeyLimits limits, int positionBits) : IVelaPart
        where TKeys : struct, IVelaKeys<T>
    {
        public void Run(int part, long start, long end)
        {
            var keys = default(TKeys);
            var secondBits = limits.Second.Bits;
            var thirdBits = limits.Third.Bits;
            for (var index = (int)start; index < end; index++)
            {
                var item = items[index];
                var number = limits.First.Distance(keys.ReadKey(item, 0));
                if (TKeys.Count > 1)
                {
                    number = (number << secondBits) | limits.Second.Distance(keys.ReadKey(item, 1));
                }

                if (TKeys.Count > 2)
                {
                    number = (number << thirdBits) | limits.Third.Distance(keys.ReadKey(item, 2));
                }

                numbers[index] = (number << positionBits) | (uint)index;
            }
        }
    }

    /// <summary>The limits of the one, two or three numbers that decide an order.</summary>
    private struct KeyLimits
    {
        public NumberLimits First;
        public NumberLimits Second;
        public NumberLimits Third;

        public static KeyLimits None => new() { First = NumberLimits.None, Second = NumberLimits.None, Third = NumberLimits.None };

        public void Include(in KeyLimits other)
        {
            First.Include(other.First);
            Second.Include(other.Second);
            Third.Include(other.Third);
        }

        public readonly int Bits(int count) => First.Bits + (count > 1 ? Second.Bits : 0) + (count > 2 ? Third.Bits : 0);

        public readonly bool HaveOrder(int count, int subtracted) => First.HasOrder((subtracted & 1) != 0)
            && (count < 2 || Second.HasOrder((subtracted & 2) != 0)) && (count < 3 || Third.HasOrder((subtracted & 4) != 0));
    }

    private interface IPositions
    {
        int Get(int index);
    }

    private readonly struct Positions(int[] positions) : IPositions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Get(int index) => positions[index];
    }

    private readonly struct KeyedPositions<TKey>(VelaKeyedPosition<TKey>[] entries) : IPositions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Get(int index) => entries[index].Position;
    }

    private readonly struct PackedPositions(ulong[] numbers, int positionBits) : IPositions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Get(int index) => (int)(numbers[index] & ((1UL << positionBits) - 1));
    }
}
