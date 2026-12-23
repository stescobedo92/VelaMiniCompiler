using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class CollectionTests
{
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
