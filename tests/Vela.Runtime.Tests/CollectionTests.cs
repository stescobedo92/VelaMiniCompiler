using System.Globalization;
using System.Runtime.CompilerServices;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class CollectionTests
{
    [Fact]
    public void Vector_BehavesLikeAListInAnyOrderOfOperations()
    {
        var random = new Random(20261222);
        for (var round = 0; round < 200; round++)
        {
            var (vector, list) = (new VelaVector<string?>(random.Next(3)), new List<string?>());
            for (var step = 0; step < 200; step++)
            {
                var (index, value) = (random.Next(list.Count + 1), random.Next(9) == 0 ? null : random.Next(50).ToString(System.Globalization.CultureInfo.InvariantCulture));
                switch (random.Next(10))
                {
                    case 0:
                        vector.Insert(index, value, "test");
                        list.Insert(index, value);
                        break;
                    case 1 when index < list.Count:
                        Assert.Equal(list[index], vector.RemoveAt(index, "test"));
                        list.RemoveAt(index);
                        break;
                    case 2 when list.Count > 0:
                        Assert.Equal(list[^1], vector.Pop().Value);
                        list.RemoveAt(list.Count - 1);
                        break;
                    case 3 when index < list.Count:
                        vector[index] = value;
                        list[index] = value;
                        break;
                    case 4:
                        Assert.Equal(list.Remove(value), ((ICollection<string?>)vector).Remove(value));
                        break;
                    case 5 when random.Next(20) == 0:
                        vector.Clear();
                        list.Clear();
                        break;
                    case 6:
                        vector = random.Next(2) == 0 ? vector.Copy() : new VelaVector<string?>(vector);
                        break;
                    default:
                        vector.Append(value);
                        list.Add(value);
                        break;
                }

                Assert.Equal(list.Count, vector.Count);
                Assert.True(vector.Capacity >= vector.Count);
                Assert.Equal(list.Contains(value), ((ICollection<string?>)vector).Contains(value));
            }

            Assert.Equal(list, vector);
            Assert.False(vector.Pop().HasValue && list.Count == 0);
        }
    }

    [Fact]
    public void Vector_ChecksItsCountAndNotItsCapacity()
    {
        var vector = new VelaVector<int>(8);
        vector.Append(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => vector[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => vector[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => vector[1] = 2);
        Assert.Equal(8, vector.Capacity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Vector_ALoopNoticesEveryChange(int change)
    {
        Check(static value => value);
        Check(Large);

        void Check<T>(Func<int, T> create)
        {
            var vector = new VelaVector<T>([create(1), create(2), create(3)]);
            Assert.Throws<VelaConcurrencyException>(() =>
            {
                foreach (var value in vector)
                {
                    switch (change)
                    {
                        case 0: vector.Append(value); break;
                        case 1: vector[0] = create(9); break;
                        case 2: vector.Pop(); break;
                        case 3: vector.Clear(); break;
                        case 4: vector.Insert(0, create(9), "test"); break;
                        case 5: vector.RemoveAt(0, "test"); break;
                        default: vector.RemoveAt(vector.Count - 1, "test"); break;
                    }
                }
            });
        }
    }

    [Fact]
    public void Vector_ALoopFollowsTheElementsToALargerArray()
    {
        Check(static value => value);
        Check(Text);
        Check(static value => (value, Text(value)));
        Check(Large);

        static void Check<T>(Func<int, T> create)
        {
            // Neither reserving room nor writing in the place of a struct is a change of the vector.
            var vector = new VelaVector<T>([create(1), create(2), create(3)]);
            var read = new List<T>();
            foreach (var value in vector)
            {
                vector.Reserve(vector.Capacity + 1);
                vector.At(0, "test") = create(9);
                vector.At(vector.Count - 1, "test") = create(10 + read.Count);
                read.Add(value);
            }

            Assert.Equal([create(1), create(2), create(11)], read);
        }
    }

    [Fact]
    public void Vector_ALoopReadsASmallElementOnceAndDoesNotKeepACopyOfALargeOne()
    {
        Check(static value => value, isSmall: true);
        Check(Text, isSmall: true);
        Check(static value => (value, Text(value)), isSmall: true);
        Check(Large, isSmall: false);

        static void Check<T>(Func<int, T> create, bool isSmall)
        {
            var vector = new VelaVector<T>([create(4), create(5)]);
            var enumerator = vector.GetEnumerator();
            Assert.True(enumerator.MoveNext());
            Assert.Equal(create(4), enumerator.Current);
            vector.At(0, "test") = create(6);
            Assert.Equal(create(isSmall ? 4 : 6), enumerator.Current);

            Assert.True(enumerator.MoveNext());
            Assert.False(enumerator.MoveNext());
            Assert.False(enumerator.MoveNext());
            Assert.Equal(create(5), enumerator.Current);
        }
    }

    [Fact]
    public void Vector_AnEnumeratorThatHasNotStartedReadsNoMemory() =>
        Assert.Throws<IndexOutOfRangeException>(static () => new VelaVector<(long, long, string)>([Large(4)]).GetEnumerator().Current);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static (long, long, string) Large(int value) => (value, -value, Text(value));

    [Theory]
    [InlineData(0, -1)]
    [InlineData(0, 0)]
    [InlineData(2, -1)]
    [InlineData(2, 2)]
    [InlineData(2, int.MinValue)]
    public void Vector_RemovingAnIndexThatItDoesNotHaveFailsAndChangesNothing(int count, int index)
    {
        var vector = new VelaVector<int>(8);
        for (var value = 0; value < count; value++)
        {
            vector.Append(value);
        }

        var error = Assert.Throws<VelaIndexOutOfRangeException>(() => vector.RemoveAt(index, "list.vela:3:5"));

        Assert.Equal("list.vela:3:5", error.SourceLocation);
        Assert.Equal(Enumerable.Range(0, count), vector);
    }

    [Fact]
    public void Vector_DoesNotKeepWhatItRemoved()
    {
        // Out of line, so that no local variable keeps the objects.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference[] Fill(VelaVector<object> vector)
        {
            var added = Enumerable.Range(0, 5).Select(static _ => new object()).ToArray();
            foreach (var item in added)
            {
                vector.Append(item);
            }

            vector.Pop();
            vector.RemoveAt(0, "test");
            vector.RemoveAt(vector.Count - 1, "test");
            vector.Clear();
            return [.. added.Select(static item => new WeakReference(item))];
        }

        var vector = new VelaVector<object>();
        var references = Fill(vector);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(references, static reference => Assert.False(reference.IsAlive));
        GC.KeepAlive(vector);
    }

    [Fact]
    public void Vector_ProvidesIndexedStorageAndSafePop()
    {
        var values = new VelaVector<int>(1);

        values.Reserve(8);
        values.Append(7);
        values.Append(11);
        values[0] = 9;

        Assert.Equal(2, values.Count);
        Assert.True(values.Capacity >= 8);
        Assert.Equal(11, values.Pop().Value);
        Assert.Equal(9, values.Pop().Value);
        Assert.True(values.Pop().IsNone);
    }

    [Fact]
    public void Collections_AreFastWithKeysThatShareTheirHash()
    {
        // .NET gives each of these lists of keys only one hash.
        const int Count = 60_000;
        var longs = Keys(static index => ((long)index << 32) | (uint)index);
        var doubles = Keys(static index => BitConverter.Int64BitsToDouble(((long)(index + 1) << 32) | (uint)(index + 1)));
        var decimals = Keys(static index => new decimal(index, index, 0, false, 0));
        var identifiers = Keys(static index => new Guid(index, 0, 0, BitConverter.GetBytes((long)index)));
        var instants = Keys(static index => VelaInstant.FromMicroseconds(((long)index << 32) | (uint)index).Value);

        Fill(longs);
        Fill(doubles);
        Fill(decimals);
        Fill(identifiers);
        Fill(instants);

        static TKey[] Keys<TKey>(Func<int, TKey> key) where TKey : notnull
        {
            var keys = Enumerable.Range(0, Count).Select(key).ToArray();
            Assert.Single(keys.Select(static item => item.GetHashCode()).Distinct());
            return keys;
        }

        static void Fill<TKey>(TKey[] keys) where TKey : notnull
        {
            var map = new VelaHashMap<TKey, int>();
            Run("HashMap", key => map.Set(key, 1), () => map.Count);
            var set = new VelaHashSet<TKey>();
            Run("HashSet", key => set.Add(key), () => set.Count);
            var union = new VelaHashSet<TKey>().Union(new VelaHashSet<TKey>());
            Run("Union", key => union.Add(key), () => union.Count);
            var ordered = new VelaOrderedMap<TKey, int>();
            Run("OrderedMap", key => ordered.Set(key, 1), () => ordered.Count);
            var sorted = new VelaSortedMap<TKey, int>();
            Run("SortedMap", key => sorted.Set(key, 1), () => sorted.Count);
            var multiple = new VelaMultiMap<TKey, int>();
            Run("MultiMap", key => multiple.Add(key, 1), () => multiple.Count);
            var cache = new VelaLruCache<TKey, int>(Count);
            Run("LruCache", key => cache.Set(key, 1), () => cache.Count);
            var groups = new VelaUnionFind<TKey>();
            Run("UnionFind", key => groups.MakeSet(key), () => groups.Count);

            void Run(string name, Action<TKey> add, Func<int> count)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                foreach (var key in keys)
                {
                    add(key);
                }

                Assert.Equal(Count, count());
                Assert.True(watch.ElapsedMilliseconds < 1500, $"{name} of {typeof(TKey).Name} took {watch.ElapsedMilliseconds} ms.");
            }
        }
    }

    [Fact]
    public void Numbers_AreFastWhenTheyAreMultiplesOfTheSizeOfTheTable()
    {
        // .NET takes the place of a number from the rest of its division by the size of the table.
        const int Size = 75431;
        Fill(static index => unchecked(index * Size));
        Fill(static index => unchecked((uint)index * Size));
        Fill(static index => (long)index * Size);
        Fill(static index => BitConverter.UInt32BitsToSingle((uint)index * Size));

        static void Fill<TKey>(Func<int, TKey> key) where TKey : notnull
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var set = new VelaHashSet<TKey>();
            var map = new VelaHashMap<TKey, string>();
            for (var index = 0; index < 56_000; index++)
            {
                set.Add(key(index));
                map.Set(key(index), "");
            }

            // Some of these Float are the same key, because they are not a number.
            Assert.InRange(map.Count, 55_000, 56_000);
            Assert.Equal(map.Count, set.Count);
            Assert.True(watch.ElapsedMilliseconds < 1500, $"{typeof(TKey).Name} took {watch.ElapsedMilliseconds} ms.");
        }
    }

    [Fact]
    public void Dates_DoNotShareTheirPlace()
    {
        // The calendar has 1,892 days with the same place in a table of this size.
        const int Size = 1931;
        var places = Enumerable.Range(0, 1892).Select(static index => DateOnly.FromDayNumber(index * Size))
            .GroupBy(static date => (uint)VelaKeyComparer<DateOnly>.Instance!.GetHashCode(date) % Size);
        Assert.InRange(places.Max(static place => place.Count()), 1, 400);
    }

    [Fact]
    public void EachComparer_HasItsOwnSecret()
    {
        Assert.Contains(Enumerable.Range(64, 100),
            static number => VelaKeyComparer<int>.Instance!.GetHashCode(number) != VelaKeyComparer<uint>.Instance!.GetHashCode((uint)number));
        Assert.Null(VelaKeyComparer<string>.Instance);
    }

    [Fact]
    public void EqualNumbers_AreTheSameKey()
    {
        var decimals = new VelaHashSet<decimal> { 1.5m, 0m, decimal.MaxValue, 792281625142643375935439503m, -10m };
        foreach (var other in new[] { 1.50m, 1.5000000000000000000000000000m, 0.000m, -0.0m, 792281625142643375935439503.0m, -10.00m })
        {
            Assert.False(decimals.Add(other), other.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // These need more than 64 bits.
        Assert.True(decimals.Add(1234567890123456789012.5m));
        Assert.False(decimals.Add(1234567890123456789012.500000m));
        Assert.True(decimals.Add(-1234567890123456789012.5m));
        Assert.True(decimals.Add(1.05m));
        Assert.True(decimals.Add(15m));

        var doubles = new VelaHashSet<double> { 0.0, double.NaN };
        Assert.False(doubles.Add(-0.0));
        Assert.False(doubles.Add(BitConverter.Int64BitsToDouble(0x7FF8000000001234)));
        Assert.True(doubles.Add(double.Epsilon));

        var floats = new VelaHashSet<float> { 0f, float.NaN };
        Assert.False(floats.Add(-0f));
        Assert.False(floats.Add(BitConverter.Int32BitsToSingle(0x7FC01234)));
        Assert.True(floats.Add(float.Epsilon));
    }

    [Fact]
    public void InputMap_IsFastWithKeysThatShareTheirHash()
    {
        // In .NET all of these keys have the hash 0, and each insertion would compare the previous ones: 5 seconds in total.
        var map = VelaHashMap.ForInput<long, int>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var index = 0; index < 80_000; index++)
        {
            map.Set(((long)index << 32) | (uint)index, index);
        }

        for (var index = 0; index < 80_000; index++)
        {
            Assert.Equal(index, map.TryGet(((long)index << 32) | (uint)index).Value);
        }

        Assert.InRange(watch.ElapsedMilliseconds, 0, 1500);
        Assert.Equal(Enumerable.Range(0, 80_000), map.Select(static entry => entry.Value));
    }

    [Fact]
    public void InputMap_IsLikeAnyOtherMap()
    {
        Check(static value => value);
        Check(static value => (uint)value);
        Check(static value => (long)value - int.MaxValue);
        Check(static value => value % 2 == 0);
        Check(static value => value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        static void Check<TKey>(Func<int, TKey> key) where TKey : notnull
        {
            var random = new Random(3);
            var other = VelaHashMap.ForInput<TKey, int>();
            for (var round = 0; round < 50; round++)
            {
                var expected = new Dictionary<TKey, int>();
                var map = VelaHashMap.ForInput<TKey, int>();
                for (var step = 0; step < 100; step++)
                {
                    var item = key(random.Next(-20, 20));
                    switch (random.Next(8))
                    {
                        case < 4:
                            map.Set(item, step);
                            expected[item] = step;
                            break;
                        case 4:
                            Assert.Equal(expected.Remove(item), map.Remove(item));
                            break;
                        case 5 when random.Next(10) == 0:
                            map.Clear();
                            expected.Clear();
                            break;
                        case 6:
                            map.Reserve(random.Next(5));
                            break;
                        default:
                            Assert.Equal(expected.TryGetValue(item, out var value), map.TryGet(item).TryGetValue(out var found));
                            Assert.Equal(value, found);
                            Assert.Equal(expected.ContainsKey(item), map.Contains(item));
                            break;
                    }

                    Assert.Equal(expected.Count, map.Count);
                    Assert.Equal(expected.Select(static entry => (entry.Key, entry.Value)), map);
                }
            }

            // All the empty maps share their storage.
            Assert.Empty(other);
        }
    }

    [Fact]
    public void AnEmptyInputMap_IsOneSmallObject()
    {
        _ = VelaHashMap.ForInput<string, int>();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var map = VelaHashMap.ForInput<string, int>();
        Assert.Equal(32, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Empty(map);
    }

    [Fact]
    public void HashCollections_UseExpectedKeyAndSetSemantics()
    {
        var map = new VelaHashMap<string, int>(1);
        map.Set("Ada", 42);
        map["Grace"] = 36;
        map.Reserve(64);

        Assert.Equal(42, map.TryGet("Ada").Value);
        Assert.True(map.TryGet("Unknown").IsNone);
        Assert.True(map.Contains("Grace"));
        Assert.True(map.Remove("Grace"));
        Assert.False(map.Contains("Grace"));

        var set = new VelaHashSet<string>();
        Assert.True(set.Add("file"));
        Assert.False(set.Add("file"));
        Assert.False(set.Contains("FILE"));
        Assert.True(set.Remove("file"));
    }

    [Fact]
    public void QueueAndStack_ReturnOptionsForEmptyOperations()
    {
        var queue = new VelaQueue<int>();
        queue.Enqueue(1);
        queue.Enqueue(2);

        Assert.Equal(1, queue.Peek().Value);
        Assert.Equal(1, queue.Dequeue().Value);
        Assert.Equal(2, queue.Dequeue().Value);
        Assert.True(queue.Dequeue().IsNone);

        var stack = new VelaStack<int>();
        stack.Push(1);
        stack.Push(2);

        Assert.Equal(2, stack.Peek().Value);
        Assert.Equal(2, stack.Pop().Value);
        Assert.Equal(1, stack.Pop().Value);
        Assert.True(stack.Pop().IsNone);
    }

    [Fact]
    public void RingBuffer_WrapsWithoutReallocatingAndRejectsFullInsertion()
    {
        var buffer = new RingBuffer<int>(3);

        Assert.True(buffer.TryEnqueue(1));
        Assert.True(buffer.TryEnqueue(2));
        Assert.True(buffer.TryEnqueue(3));
        Assert.False(buffer.TryEnqueue(4));
        Assert.Equal(1, buffer.Dequeue().Value);
        Assert.True(buffer.TryEnqueue(4));

        Assert.Equal([2, 3, 4], buffer.ToArray());
        Assert.Equal(3, buffer.Capacity);
    }

    [Fact]
    public void Foreach_UsesValueEnumeratorsInCollectionOrder()
    {
        var ring = new RingBuffer<int>(3);
        _ = ring.TryEnqueue(1);
        _ = ring.TryEnqueue(2);
        _ = ring.TryEnqueue(3);
        _ = ring.Dequeue();
        _ = ring.TryEnqueue(4);
        var deque = new VelaDeque<int>(2);
        deque.PushBack(2);
        deque.PushFront(1);
        deque.PushFront(0);
        var vector = new VelaVector<int>();
        vector.Append(5);
        vector.Append(6);
        var array = new VelaArray<int>(2);
        array[0] = 7;
        array[1] = 8;

        Assert.Equal([2, 3, 4], Drain(ring.GetEnumerator()));
        Assert.Equal([0, 1, 2], Drain(deque.GetEnumerator()));
        Assert.Equal([5, 6], Drain(vector.GetEnumerator()));
        Assert.Equal([7, 8], Drain(array.GetEnumerator()));
        Assert.Empty(Drain(new RingBuffer<int>(1).GetEnumerator()));

        var enumerator = ring.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        enumerator.Reset();
        Assert.Equal([2, 3, 4], Drain(enumerator));

        var total = 0;
        foreach (var value in ring)
        {
            total += value;
        }

        Assert.Equal(9, total);
    }

    private static List<T> Drain<TEnumerator, T>(TEnumerator enumerator)
        where TEnumerator : IEnumerator<T>
    {
        var values = new List<T>();
        while (enumerator.MoveNext())
        {
            values.Add(enumerator.Current);
        }

        return values;
    }

    private static List<int> Drain<TEnumerator>(TEnumerator enumerator)
        where TEnumerator : IEnumerator<int> => Drain<TEnumerator, int>(enumerator);

    [Fact]
    public void BitSet_PacksBitsAndGrowsOnlyWhenReserved()
    {
        var bits = new BitSet(65);
        bits.Set(0);
        bits.Set(64);

        Assert.True(bits.Contains(0));
        Assert.True(bits.Contains(64));
        Assert.Throws<ArgumentOutOfRangeException>(() => bits.Set(65));

        bits.Reserve(130);
        bits.Set(129);
        bits.Clear(64);

        Assert.Equal(130, bits.Capacity);
        Assert.True(bits.Contains(129));
        Assert.False(bits.Contains(64));
    }
}
