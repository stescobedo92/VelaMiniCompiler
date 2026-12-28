using System.Collections;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

#pragma warning disable CA1711 // Queue and Stack are intentional standard-library API names.

/// <summary>Finds the positions of a circular buffer.</summary>
internal static class VelaCircular
{
    /// <summary>
    /// Returns the position of the element that is <paramref name="offset"/> places after <paramref name="head"/>. A head inside
    /// the buffer and an offset up to its length wrap once at most, so a comparison replaces the division. Subtracting the
    /// length first keeps every step inside the range of <see cref="int"/>, also in the largest buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Slot(int head, int offset, int length)
    {
        var beforeWrap = length - head;
        return offset < beforeWrap ? head + offset : offset - beforeWrap;
    }

    /// <summary>
    /// Returns the same as <see cref="Slot"/> without a jump, for a value that goes in after <paramref name="count"/> others. The
    /// values of a small queue go around its buffer so often that the processor would guess the jump wrong.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FreeSlot(int head, int count, int length)
    {
        var fromEnd = count - (length - head);
        return fromEnd + ((fromEnd >> 31) & length);
    }

    /// <summary>Returns the position after <paramref name="position"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Next(int position, int length)
    {
        var next = position + 1;
        return next == length ? 0 : next;
    }
}

/// <summary>Provides a first-in, first-out queue for generated Vela programs.</summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class VelaQueue<T> : IEnumerable<T>
{
    private readonly Queue<T> _items;

    /// <summary>Initializes an empty queue with the runtime default capacity.</summary>
    public VelaQueue()
        : this(0)
    {
    }

    /// <summary>Initializes an empty queue with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaQueue(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = new Queue<T>(capacity);
    }

    /// <summary>Gets the number of elements stored in the queue.</summary>
    public int Count => _items.Count;

    /// <summary>Gets the number of elements that fit before the next capacity expansion.</summary>
    public int Capacity => _items.EnsureCapacity(0);

    /// <summary>Adds <paramref name="value"/> to the end of the queue.</summary>
    /// <param name="value">The value to enqueue.</param>
    public void Enqueue(T value) => _items.Enqueue(value);

    /// <summary>Removes and returns the oldest value when the queue is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Dequeue() => _items.TryDequeue(out var value)
        ? Option.Some(value)
        : Option.None<T>();

    /// <summary>Returns the oldest value without removing it when the queue is not empty.</summary>
    /// <returns>An option containing the oldest value, or an empty option.</returns>
    public Option<T> Peek() => _items.TryPeek(out var value)
        ? Option.Some(value)
        : Option.None<T>();

    /// <summary>Ensures capacity for at least <paramref name="capacity"/> elements.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = _items.EnsureCapacity(capacity);
    }

    /// <summary>Removes every element from the queue.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the queue elements from oldest to newest.</returns>
    public Queue<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Provides a last-in, first-out stack for generated Vela programs.</summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class VelaStack<T> : IEnumerable<T>
{
    private readonly Stack<T> _items;

    /// <summary>Initializes an empty stack with the runtime default capacity.</summary>
    public VelaStack()
        : this(0)
    {
    }

    /// <summary>Initializes an empty stack with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaStack(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = new Stack<T>(capacity);
    }

    /// <summary>Gets the number of elements stored in the stack.</summary>
    public int Count => _items.Count;

    /// <summary>Adds <paramref name="value"/> to the top of the stack.</summary>
    /// <param name="value">The value to push.</param>
    public void Push(T value) => _items.Push(value);

    /// <summary>Removes and returns the top value when the stack is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Pop() => _items.TryPop(out var value)
        ? Option.Some(value)
        : Option.None<T>();

    /// <summary>Returns the top value without removing it when the stack is not empty.</summary>
    /// <returns>An option containing the top value, or an empty option.</returns>
    public Option<T> Peek() => _items.TryPeek(out var value)
        ? Option.Some(value)
        : Option.None<T>();

    /// <summary>Removes every value from the stack.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the stack elements from top to bottom.</returns>
    public Stack<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Provides a fixed-capacity circular buffer with O(1) enqueue and dequeue operations.</summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class RingBuffer<T> : IEnumerable<T>
{
    private readonly T[] _items;
    private int _head;
    private int _count;

    /// <summary>Initializes a circular buffer with a fixed positive capacity.</summary>
    /// <param name="capacity">The maximum number of elements.</param>
    public RingBuffer(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Ring buffer capacity must be positive.");
        }

        _items = new T[capacity];
    }

    /// <summary>Gets the number of elements currently stored in the buffer.</summary>
    public int Count => _count;

    /// <summary>Gets the maximum number of elements the buffer can store.</summary>
    public int Capacity => _items.Length;

    /// <summary>Attempts to add <paramref name="value"/> to the tail of the buffer.</summary>
    /// <param name="value">The value to enqueue.</param>
    /// <returns><see langword="false"/> when the buffer is full; otherwise, <see langword="true"/>.</returns>
    public bool TryEnqueue(T value)
    {
        var items = _items;
        var count = _count;
        if (count == items.Length)
        {
            return false;
        }

        items[VelaCircular.FreeSlot(_head, count, items.Length)] = value;
        _count = count + 1;
        return true;
    }

    /// <summary>Removes and returns the oldest value when the buffer is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Dequeue()
    {
        var count = _count;
        if (count == 0)
        {
            return Option.None<T>();
        }

        var items = _items;
        var head = _head;
        var value = items[head];
        items[head] = default!;
        _head = VelaCircular.Next(head, items.Length);
        _count = count - 1;
        return Option.Some(value);
    }

    /// <summary>Returns the oldest value without removing it when the buffer is not empty.</summary>
    /// <returns>An option containing the oldest value, or an empty option.</returns>
    public Option<T> Peek() => _count == 0 ? Option.None<T>() : Option.Some(_items[_head]);

    /// <summary>Removes every value from the buffer.</summary>
    public void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        _count = 0;
    }

    /// <summary>Returns an enumerator from the oldest value to the newest value.</summary>
    /// <returns>An enumerator over the current buffer contents.</returns>
    public Enumerator GetEnumerator() => new(_items, _head, _count);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerates a circular buffer snapshot without allocating or dividing per element.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly T[] _buffer;
        private readonly int _head;
        private readonly int _count;
        private int _offset;
        private T _current;

        internal Enumerator(T[] buffer, int head, int count)
        {
            _buffer = buffer;
            _head = head;
            _count = count;
            _offset = -1;
            _current = default!;
        }

        /// <inheritdoc />
        public readonly T Current => _current;

        readonly object? IEnumerator.Current => _current;

        /// <inheritdoc />
        public bool MoveNext()
        {
            if (++_offset >= _count)
            {
                _offset = _count;
                return false;
            }

            _current = _buffer[VelaCircular.Slot(_head, _offset, _buffer.Length)];
            return true;
        }

        /// <inheritdoc />
        public void Reset()
        {
            _offset = -1;
            _current = default!;
        }

        /// <inheritdoc />
        public readonly void Dispose()
        {
        }
    }
}

#pragma warning restore CA1711
