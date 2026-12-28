using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime.Tests;

/// <summary>Compares the queues with simple collections that do the same, one operation at a time.</summary>
public sealed class QueueDifferentialTests
{
    [Fact]
    public void PriorityQueueServesNumbersLikeTheLibraryQueue()
    {
        CheckPriorityQueue(static random => random.Next(40), static value => value);
        CheckPriorityQueue(static random => random.Next(), static value => value);
        CheckPriorityQueue(static random => random.NextInt64(long.MinValue, long.MaxValue), static value => value);
        CheckPriorityQueue(static random => (byte)random.Next(256), static value => value);
        CheckPriorityQueue(static random => new DateOnly(2026, 1, 1).AddDays(random.Next(90)), static value => value);
    }

    // These values compare equal and are not the same, so the test sees any change in the order of the heap.
    [Fact]
    public void PriorityQueueKeepsTheOrderOfEqualValues()
    {
        double[] doubles = [0.0, -0.0, 1.5, -1.5, double.NaN, BitConverter.Int64BitsToDouble(0x7FF8000000000001), double.PositiveInfinity, double.NegativeInfinity];
        float[] floats = [0f, -0f, 1.5f, float.NaN, float.NegativeInfinity];
        decimal[] decimals = [1m, 1.0m, 1.00m, 2m, 2.0m, 0m, 0.0m, -1m];

        CheckPriorityQueue(random => doubles[random.Next(doubles.Length)], static value => BitConverter.DoubleToInt64Bits(value));
        CheckPriorityQueue(random => floats[random.Next(floats.Length)], static value => BitConverter.SingleToInt32Bits(value));
        CheckPriorityQueue(random => decimals[random.Next(decimals.Length)], static value => value.ToString(CultureInfo.InvariantCulture));
        CheckPriorityQueue(static random => new string((char)('A' + random.Next(50)), 2), static value => RuntimeHelpers.GetHashCode(value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(64)]
    public void DequeMatchesAListAcrossWrapsAndGrowth(int capacity)
    {
        var random = new Random(1707);
        var expected = new List<string>();
        var deque = new VelaDeque<string>(capacity);
        for (var step = 0; step < 20_000; step++)
        {
            var (before, wasFull) = (deque.Capacity, deque.Count == deque.Capacity);
            var value = step.ToString(CultureInfo.InvariantCulture);
            // It grows and shrinks in turns, so the content goes around the buffer many times.
            switch (random.Next(step / 500 % 2 == 0 ? 9 : 13))
            {
                case 0 or 1 or 2:
                    deque.PushBack(value);
                    expected.Add(value);
                    break;
                case 3 or 4 or 5:
                    deque.PushFront(value);
                    expected.Insert(0, value);
                    break;
                case 6 or 9 or 10:
                    Assert.Equal(expected.Count == 0 ? Option.None<string>() : Option.Some(expected[0]), deque.PeekFront());
                    Assert.Equal(TakeAt(expected, 0), deque.PopFront());
                    break;
                case 7 or 11 or 12:
                    Assert.Equal(expected.Count == 0 ? Option.None<string>() : Option.Some(expected[^1]), deque.PeekBack());
                    Assert.Equal(TakeAt(expected, expected.Count - 1), deque.PopBack());
                    break;
                default:
                    if (step % 40 == 0)
                    {
                        var needed = deque.Count + random.Next(8);
                        deque.Reserve(needed);
                        before = Math.Max(before, needed);
                    }
                    else if (step % 41 == 0)
                    {
                        deque.Clear();
                        expected.Clear();
                    }

                    Assert.Equal(expected, deque);
                    break;
            }

            Assert.Equal(expected.Count, deque.Count);
            Assert.Equal(wasFull && deque.Count > before ? Math.Max(4, before * 2) : before, deque.Capacity);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void RingBufferMatchesAQueueAcrossWraps(int capacity)
    {
        var random = new Random(1708);
        var expected = new Queue<int>();
        var ring = new RingBuffer<int>(capacity);
        for (var step = 0; step < 10_000; step++)
        {
            if (random.Next(step / 300 % 2 == 0 ? 3 : 2) != 0)
            {
                Assert.Equal(expected.Count < capacity, ring.TryEnqueue(step));
                if (expected.Count < capacity)
                {
                    expected.Enqueue(step);
                }
            }
            else
            {
                Assert.Equal(expected.TryPeek(out var next) ? Option.Some(next) : Option.None<int>(), ring.Peek());
                Assert.Equal(expected.TryDequeue(out var first) ? Option.Some(first) : Option.None<int>(), ring.Dequeue());
            }

            Assert.Equal(expected, ring);
        }
    }

    // A buffer of the largest size does not fit in a test, and the sum of a head and an offset does not fit in an Int.
    [Theory]
    [InlineData(4)]
    [InlineData(100)]
    [InlineData((1 << 30) + 1)]
    [InlineData(int.MaxValue)]
    public void PositionsStayInsideTheLargestBuffer(int length)
    {
        int[] places = [0, 1, length / 2, length - 2, length - 1, length];
        foreach (var head in places.Where(place => place < length))
        {
            foreach (var offset in places)
            {
                var expected = (int)(((long)head + offset) % length);
                Assert.Equal(expected, VelaCircular.Slot(head, offset, length));
                Assert.Equal(expected, VelaCircular.FreeSlot(head, offset, length));
            }

            Assert.Equal((int)((head + 1L) % length), VelaCircular.Next(head, length));
        }

        Assert.Equal(0, VelaCircular.Slot(0, 0, 0));
    }

    [Theory]
    [InlineData(0, 4, 1, 4)]
    [InlineData(4, 4, 5, 8)]
    [InlineData(4, 4, 100, 100)]
    [InlineData(1 << 29, 4, (1 << 29) + 1, 1 << 30)]
    public void AFullArrayGrowsToTwiceItsLength(int length, int minimum, int needed, int expected) =>
        Assert.Equal(expected, VelaCapacity.Next(length, minimum, needed));

    // Twice these lengths does not fit in an Int. A full array of the largest size asks for one more, and creating it fails.
    [Fact]
    public void AFullArrayGrowsUpToTheLargestOne()
    {
        Assert.Equal(Array.MaxLength, VelaCapacity.Next(1 << 30, 4, (1 << 30) + 1));
        Assert.Equal(Array.MaxLength, VelaCapacity.Next(Array.MaxLength - 1, Array.MaxLength + 3, Array.MaxLength));
        Assert.Equal(Array.MaxLength + 1, VelaCapacity.Next(Array.MaxLength, Array.MaxLength + 4, Array.MaxLength + 1));
        Assert.Equal(int.MaxValue, VelaCapacity.Next(4, 4, int.MaxValue));
    }

    [Fact]
    public void ReservingAnImpossibleCapacityFailsAndChangesNothing()
    {
        var deque = new VelaDeque<int>();
        var queue = new VelaPriorityQueue<int>();
        deque.PushBack(7);
        queue.Push(7);

        Assert.Throws<ArgumentOutOfRangeException>(() => deque.Reserve(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Reserve(-1));
        Assert.Throws<OutOfMemoryException>(() => deque.Reserve(int.MaxValue));
        Assert.Throws<OutOfMemoryException>(() => queue.Reserve(int.MaxValue));

        Assert.Equal((4, 4), (deque.Capacity, queue.Capacity));
        Assert.Equal([7], deque);
        Assert.Equal([7], queue);
    }

    [Fact]
    public void PriorityQueueKeepsEachValueOnce()
    {
        const int Count = 10_000;
        _ = Fill(1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var queue = Fill(Count);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(Count, queue.Count);
        Assert.InRange(allocated, Count * sizeof(long), (Count * sizeof(long)) + 1024);

        static VelaPriorityQueue<long> Fill(int count)
        {
            var queue = new VelaPriorityQueue<long>(count);
            for (var value = count; value > 0; value--)
            {
                queue.Push(value);
            }

            return queue;
        }
    }

    [Fact]
    public void RemovedValuesCanBeCollected()
    {
        var (collections, removed) = AddAndRemove();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(removed, static reference => Assert.False(reference.IsAlive));
        GC.KeepAlive(collections);

        // No collection is both popped and cleared, because clearing it would hide a value that a pop left there.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static (object[] Collections, WeakReference[] Removed) AddAndRemove()
        {
            var values = Enumerable.Range(0, 8).Select(static index => new string((char)('a' + index), 3)).ToArray();
            var queue = new VelaPriorityQueue<string>();
            queue.Push(values[0]);
            queue.Push(values[1]);
            _ = queue.Pop();
            _ = queue.Pop();
            var clearedQueue = new VelaPriorityQueue<string>();
            clearedQueue.Push(values[2]);
            clearedQueue.Clear();
            var deque = new VelaDeque<string>();
            deque.PushBack(values[3]);
            deque.PushFront(values[4]);
            _ = deque.PopBack();
            _ = deque.PopFront();
            var clearedDeque = new VelaDeque<string>();
            clearedDeque.PushBack(values[5]);
            clearedDeque.Clear();
            var ring = new RingBuffer<string>(4);
            _ = ring.TryEnqueue(values[6]);
            _ = ring.Dequeue();
            var clearedRing = new RingBuffer<string>(4);
            _ = clearedRing.TryEnqueue(values[7]);
            clearedRing.Clear();
            return ([queue, clearedQueue, deque, clearedDeque, ring, clearedRing], Array.ConvertAll(values, static value => new WeakReference(value)));
        }
    }

    private static Option<string> TakeAt(List<string> values, int index)
    {
        if (values.Count == 0)
        {
            return Option.None<string>();
        }

        var value = values[index];
        values.RemoveAt(index);
        return Option.Some(value);
    }

    /// <summary>Runs the same operations here and in the queue of .NET, whose order and capacity Vela 0.14 had.</summary>
    private static void CheckPriorityQueue<T>(Func<Random, T> next, Func<T, object> identity)
        where T : notnull
    {
        foreach (var capacity in (int[])[0, 1, 3, 100])
        {
            var random = new Random(1709 + capacity);
            var comparer = typeof(T) == typeof(string) ? (IComparer<T>)StringComparer.Ordinal : Comparer<T>.Default;
            var expected = new PriorityQueue<T, T>(capacity, comparer);
            var queue = new VelaPriorityQueue<T>(capacity);
            for (var step = 0; step < 6_000; step++)
            {
                var action = random.Next(100);
                if (action < (step / 700 % 2 == 0 ? 65 : 30))
                {
                    var value = next(random);
                    expected.Enqueue(value, value);
                    queue.Push(value);
                }
                else if (action < 97)
                {
                    var found = expected.TryPeek(out var first, out _);
                    var peeked = queue.Peek();
                    var popped = queue.Pop();
                    Assert.Equal(expected.TryDequeue(out _, out _), popped.HasValue);
                    Assert.Equal(found, peeked.HasValue);
                    if (found)
                    {
                        Assert.Equal(identity(first!), identity(peeked.Value));
                        Assert.Equal(identity(first!), identity(popped.Value));
                    }
                }
                else if (action == 97)
                {
                    var snapshot = expected.UnorderedItems.Select(static item => item.Element).ToList();
                    snapshot.Sort(comparer);
                    Assert.Equal(snapshot.Select(identity), queue.Select(identity));
                }
                else if (action == 98)
                {
                    var needed = queue.Count + random.Next(12);
                    _ = expected.EnsureCapacity(needed);
                    queue.Reserve(needed);
                }
                else if (random.Next(10) == 0)
                {
                    expected.Clear();
                    queue.Clear();
                }

                Assert.Equal(expected.Count, queue.Count);
                Assert.Equal(expected.EnsureCapacity(0), queue.Capacity);
            }
        }
    }
}
