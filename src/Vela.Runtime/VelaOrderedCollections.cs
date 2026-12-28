using System.Collections;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

#pragma warning disable CA1711 // PriorityQueue and LinkedList are intentional standard-library API names.

/// <summary>Provides deterministic comparers for ordered Vela collections.</summary>
internal static class VelaOrdering
{
    /// <summary>Returns an ordinal comparer for <see cref="string"/> and the default comparer otherwise.</summary>
    /// <typeparam name="T">The compared type.</typeparam>
    /// <returns>A deterministic comparer for <typeparamref name="T"/>.</returns>
    public static IComparer<T> Comparer<T>() => typeof(T) == typeof(string)
        ? (IComparer<T>)(object)StringComparer.Ordinal
        : System.Collections.Generic.Comparer<T>.Default;
}

/// <summary>Chooses the size of the array that replaces a full one.</summary>
internal static class VelaCapacity
{
    /// <summary>
    /// Returns twice <paramref name="length"/> and at least <paramref name="minimum"/>, without passing the largest array. The
    /// result is never below <paramref name="needed"/>, so asking for more than the largest array fails when it is created.
    /// </summary>
    public static int Next(int length, int minimum, int needed) =>
        Math.Max((int)Math.Min(Math.Max(length * 2L, minimum), Array.MaxLength), needed);
}

/// <summary>
/// Provides a key-ordered map for generated Vela programs, comparable to C++ std::map,
/// Java TreeMap, and Rust BTreeMap. Reads and updates of existing keys are O(1) expected;
/// inserting or removing a key and reading the first or last key are O(log n).
/// </summary>
/// <remarks>
/// Keys are kept in an ordered tree for the ordering operations and values in a hash map for
/// lookups. Ordered keys are restricted by the compiler to the types with an order, whose default
/// equality agrees with the deterministic ordering comparer.
/// </remarks>
/// <typeparam name="TKey">The non-null, ordered key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class VelaSortedMap<TKey, TValue>
    : IEnumerable<(TKey Key, TValue Value)>
    where TKey : notnull
{
    private readonly SortedSet<TKey> _keys;
    private readonly Dictionary<TKey, TValue> _values;

    /// <summary>Initializes an empty sorted map ordered by the deterministic key comparer.</summary>
    public VelaSortedMap()
    {
        _keys = new SortedSet<TKey>(VelaOrdering.Comparer<TKey>());
        _values = new Dictionary<TKey, TValue>(VelaKeyComparer<TKey>.Instance);
    }

    /// <summary>Gets the number of key-value pairs stored in the map.</summary>
    public int Count => _values.Count;

    /// <summary>Gets or sets the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to read or write.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when the key is not present during a read.</exception>
    public TValue this[TKey key]
    {
        get => _values[key];
        set => Set(key, value);
    }

    /// <summary>Reads the value for <paramref name="key"/>, raising a catchable Vela failure when it is absent.</summary>
    /// <param name="key">The key to read.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    public TValue Get(TKey key, string sourceLocation)
    {
        if (!_values.TryGetValue(key, out var value))
        {
            VelaGuards.ThrowKeyNotFound(key, sourceLocation);
        }

        return value;
    }

    /// <summary>Adds or replaces the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to associate with the key.</param>
    public void Set(TKey key, TValue value)
    {
        // One hash probe for both cases; the ordered tree is touched only when the key is new.
        ref var slot = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_values, key, out var exists);
        slot = value;
        if (!exists)
        {
            _ = _keys.Add(key);
        }
    }

    /// <summary>Looks up a value without throwing when <paramref name="key"/> is absent.</summary>
    /// <param name="key">The key to look up.</param>
    /// <returns>An option containing the associated value, or an empty option.</returns>
    public Option<TValue> TryGet(TKey key) => _values.TryGetValue(key, out var value)
        ? Option.Some(value)
        : Option.None<TValue>();

    /// <summary>Returns the value of <paramref name="key"/>, or <paramref name="fallback"/> when it is absent.</summary>
    public TValue GetOr(TKey key, TValue fallback) => _values.TryGetValue(key, out var value) ? value : fallback;

    /// <summary>Returns a new list with the keys, from the smallest to the largest.</summary>
    public VelaVector<TKey> Keys()
    {
        var keys = new VelaVector<TKey>(Count);
        foreach (var key in _keys)
        {
            keys.Append(key);
        }

        return keys;
    }

    /// <summary>Returns a new list with the values, in the order of their keys.</summary>
    public VelaVector<TValue> Values()
    {
        var values = new VelaVector<TValue>(Count);
        foreach (var entry in this)
        {
            values.Append(entry.Value);
        }

        return values;
    }

    /// <summary>Determines whether <paramref name="key"/> is present.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns><see langword="true"/> when the key is present; otherwise, <see langword="false"/>.</returns>
    public bool Contains(TKey key) => _values.ContainsKey(key);

    /// <summary>Removes the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> when an entry was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(TKey key)
    {
        if (!_values.Remove(key))
        {
            return false;
        }

        _ = _keys.Remove(key);
        return true;
    }

    /// <summary>Returns the smallest key when the map is not empty.</summary>
    /// <returns>An option containing the smallest key, or an empty option.</returns>
    public Option<TKey> FirstKey() => _keys.Count == 0 ? Option.None<TKey>() : Option.Some(_keys.Min!);

    /// <summary>Returns the largest key when the map is not empty.</summary>
    /// <returns>An option containing the largest key, or an empty option.</returns>
    public Option<TKey> LastKey() => _keys.Count == 0 ? Option.None<TKey>() : Option.Some(_keys.Max!);

    /// <summary>Removes all entries from the map.</summary>
    public void Clear()
    {
        _keys.Clear();
        _values.Clear();
    }

    /// <summary>Returns an enumerator over the entries in ascending key order as key/value tuples.</summary>
    /// <returns>A value-type enumerator over the sorted entries.</returns>
    public Enumerator GetEnumerator() => new(_keys.GetEnumerator(), _values);

    IEnumerator<(TKey Key, TValue Value)> IEnumerable<(TKey Key, TValue Value)>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerates sorted-map entries in ascending key order without allocating an enumerator object.</summary>
    public struct Enumerator : IEnumerator<(TKey Key, TValue Value)>
    {
        private SortedSet<TKey>.Enumerator _keys;
        private readonly Dictionary<TKey, TValue> _values;

        internal Enumerator(SortedSet<TKey>.Enumerator keys, Dictionary<TKey, TValue> values)
        {
            _keys = keys;
            _values = values;
        }

        /// <summary>Gets the current key/value entry.</summary>
        public (TKey Key, TValue Value) Current => (_keys.Current, _values[_keys.Current]);

        object IEnumerator.Current => Current;

        /// <summary>Advances to the next entry in ascending key order.</summary>
        /// <returns><see langword="true"/> while entries remain.</returns>
        public bool MoveNext() => _keys.MoveNext();

        void IEnumerator.Reset() => throw new NotSupportedException();

        /// <summary>Releases the wrapped key enumerator.</summary>
        public void Dispose() => _keys.Dispose();
    }
}

/// <summary>
/// Provides an ordered set for generated Vela programs, comparable to C++ std::set,
/// Java TreeSet, and Rust BTreeSet. Add, containment, and removal are O(log n).
/// Iteration yields values in ascending order.
/// </summary>
/// <typeparam name="T">The non-null, ordered element type.</typeparam>
public sealed class VelaSortedSet<T>
    : IEnumerable<T>
    where T : notnull
{
    private readonly SortedSet<T> _items;

    /// <summary>Initializes an empty sorted set ordered by the deterministic comparer.</summary>
    public VelaSortedSet()
    {
        _items = new SortedSet<T>(VelaOrdering.Comparer<T>());
    }

    /// <summary>Gets the number of elements stored in the set.</summary>
    public int Count => _items.Count;

    /// <summary>Adds <paramref name="value"/> to the set.</summary>
    /// <param name="value">The value to add.</param>
    /// <returns><see langword="true"/> when the value was new; otherwise, <see langword="false"/>.</returns>
    public bool Add(T value) => _items.Add(value);

    /// <summary>Determines whether <paramref name="value"/> is present.</summary>
    /// <param name="value">The value to test.</param>
    /// <returns><see langword="true"/> when the value is present; otherwise, <see langword="false"/>.</returns>
    public bool Contains(T value) => _items.Contains(value);

    /// <summary>Removes <paramref name="value"/> from the set.</summary>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> when the value was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(T value) => _items.Remove(value);

    /// <summary>Returns the smallest value when the set is not empty.</summary>
    /// <returns>An option containing the smallest value, or an empty option.</returns>
    public Option<T> First() => _items.Count == 0 ? Option.None<T>() : Option.Some(_items.Min!);

    /// <summary>Returns the largest value when the set is not empty.</summary>
    /// <returns>An option containing the largest value, or an empty option.</returns>
    public Option<T> Last() => _items.Count == 0 ? Option.None<T>() : Option.Some(_items.Max!);

    /// <summary>Removes all values from the set.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the set elements in ascending order.</returns>
    public SortedSet<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Provides a growable double-ended queue for generated Vela programs, comparable to
/// C++ std::deque, Java ArrayDeque, and Rust VecDeque. Push and pop at both ends are
/// amortized O(1). Iteration runs from the front to the back.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class VelaDeque<T> : IEnumerable<T>
{
    private const int MinimumCapacity = 4;

    private T[] _items;
    private int _head;
    private int _count;

    /// <summary>Initializes an empty deque with the runtime default capacity.</summary>
    public VelaDeque()
        : this(0)
    {
    }

    /// <summary>Initializes an empty deque with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaDeque(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = capacity == 0 ? [] : new T[capacity];
    }

    /// <summary>Gets the number of elements stored in the deque.</summary>
    public int Count => _count;

    /// <summary>Gets the number of elements that fit before the next capacity expansion.</summary>
    public int Capacity => _items.Length;

    /// <summary>Adds <paramref name="value"/> to the front of the deque.</summary>
    /// <param name="value">The value to add.</param>
    public void PushFront(T value)
    {
        var items = _items;
        var count = _count;
        if (count == items.Length)
        {
            items = Grow();
        }

        var head = _head;
        head = (head == 0 ? items.Length : head) - 1;
        items[head] = value;
        _head = head;
        _count = count + 1;
    }

    /// <summary>Adds <paramref name="value"/> to the back of the deque.</summary>
    /// <param name="value">The value to add.</param>
    public void PushBack(T value)
    {
        var items = _items;
        var count = _count;
        if (count == items.Length)
        {
            items = Grow();
        }

        items[VelaCircular.FreeSlot(_head, count, items.Length)] = value;
        _count = count + 1;
    }

    /// <summary>Removes and returns the front value when the deque is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> PopFront()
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

    /// <summary>Removes and returns the back value when the deque is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> PopBack()
    {
        if (_count == 0)
        {
            return Option.None<T>();
        }

        var tail = VelaCircular.Slot(_head, _count - 1, _items.Length);
        var value = _items[tail];
        _items[tail] = default!;
        _count--;
        return Option.Some(value);
    }

    /// <summary>Returns the front value without removing it when the deque is not empty.</summary>
    /// <returns>An option containing the front value, or an empty option.</returns>
    public Option<T> PeekFront() => _count == 0 ? Option.None<T>() : Option.Some(_items[_head]);

    /// <summary>Returns the back value without removing it when the deque is not empty.</summary>
    /// <returns>An option containing the back value, or an empty option.</returns>
    public Option<T> PeekBack() => _count == 0
        ? Option.None<T>()
        : Option.Some(_items[VelaCircular.Slot(_head, _count - 1, _items.Length)]);

    /// <summary>Ensures capacity for at least <paramref name="capacity"/> elements.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _items.Length)
        {
            Resize(capacity);
        }
    }

    /// <summary>Removes every element from the deque.</summary>
    public void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        _count = 0;
    }

    /// <summary>Returns an enumerator from the front value to the back value.</summary>
    /// <returns>An enumerator over the current deque contents.</returns>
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

    // It stays out of the pushes, so that they are small enough to become part of the loop that calls them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private T[] Grow()
    {
        Resize(VelaCapacity.Next(_items.Length, MinimumCapacity, checked(_count + 1)));
        return _items;
    }

    private void Resize(int capacity)
    {
        var next = new T[capacity];
        var beforeWrap = Math.Min(_count, _items.Length - _head);
        Array.Copy(_items, _head, next, 0, beforeWrap);
        Array.Copy(_items, 0, next, beforeWrap, _count - beforeWrap);
        _items = next;
        _head = 0;
    }
}

/// <summary>
/// Provides a min-heap priority queue for generated Vela programs, comparable to
/// C++ std::priority_queue, Java PriorityQueue, Rust BinaryHeap, and Go container/heap.
/// Push and pop are O(log n); peek is O(1). The smallest value is served first.
/// </summary>
/// <remarks>
/// The heap has four children per node and moves its values exactly as <see cref="PriorityQueue{TElement, TPriority}"/> does,
/// so values that compare equal and still differ, such as <c>0.0</c> and <c>-0.0</c>, leave in the same order. It keeps each
/// value once, because here the value is its own priority.
/// </remarks>
/// <typeparam name="T">The ordered element type.</typeparam>
public sealed class VelaPriorityQueue<T> : IEnumerable<T>
{
    private const int MinimumGrowth = 4;

    private T[] _items;
    private int _count;

    /// <summary>Initializes an empty priority queue with the runtime default capacity.</summary>
    public VelaPriorityQueue()
        : this(0)
    {
    }

    /// <summary>Initializes an empty priority queue with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaPriorityQueue(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = capacity == 0 ? [] : new T[capacity];
    }

    /// <summary>Gets the number of elements stored in the queue.</summary>
    public int Count => _count;

    /// <summary>Gets the number of elements that fit before the next capacity expansion.</summary>
    public int Capacity => _items.Length;

    /// <summary>Adds <paramref name="value"/> to the queue.</summary>
    /// <param name="value">The value to add.</param>
    public void Push(T value)
    {
        if (_count == _items.Length)
        {
            Grow(checked(_count + 1));
        }

        var items = _items;
        var slot = _count++;
        while (slot > 0)
        {
            var parent = (slot - 1) >> 2;
            var above = items[parent];
            if (!VelaCompare.Less(value, above))
            {
                break;
            }

            items[slot] = above;
            slot = parent;
        }

        items[slot] = value;
    }

    /// <summary>Removes and returns the smallest value when the queue is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Pop()
    {
        if (_count == 0)
        {
            return Option.None<T>();
        }

        var first = _items[0];
        var last = _items[--_count];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items[_count] = default!;
        }

        if (_count > 0)
        {
            Sink(_items.AsSpan(0, _count), last);
        }

        return Option.Some(first);
    }

    /// <summary>Returns the smallest value without removing it when the queue is not empty.</summary>
    /// <returns>An option containing the smallest value, or an empty option.</returns>
    public Option<T> Peek() => _count == 0 ? Option.None<T>() : Option.Some(_items[0]);

    /// <summary>Ensures capacity for at least <paramref name="capacity"/> elements.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _items.Length)
        {
            Grow(capacity);
        }
    }

    /// <summary>Removes every element from the queue.</summary>
    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items.AsSpan(0, _count).Clear();
        }

        _count = 0;
    }

    /// <summary>
    /// Returns an enumerator over a sorted snapshot in pop order (smallest first) without draining the queue.
    /// Taking the snapshot costs O(n log n) and allocates one array.
    /// </summary>
    /// <returns>An enumerator over the sorted snapshot.</returns>
    public List<T>.Enumerator GetEnumerator()
    {
        var snapshot = new List<T>(_count);
        snapshot.AddRange(_items.AsSpan(0, _count));
        snapshot.Sort(VelaOrdering.Comparer<T>());
        return snapshot.GetEnumerator();
    }

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Two real numbers need the mask of a vector comparison, because the comparison of VelaCompare has a jump for NaN.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int OneIfLess(T left, T right) =>
        typeof(T) == typeof(double) ? VelaBranchless.One(VelaBranchless.LessOf(left, right)) : VelaBranchless.One(VelaCompare.Less(left, right));

    /// <summary>
    /// Puts <paramref name="value"/> in the empty root of <paramref name="items"/> and moves the smallest children up until it
    /// fits. Among equal children the first one moves.
    /// </summary>
    private static void Sink(Span<T> items, T value)
    {
        var slot = 0;
        while (slot < (items.Length - 1) >> 2)
        {
            // Which child of a pair is smaller is close to a coin toss, so the pairs are compared without a jump.
            var first = (4 * slot) + 1;
            var children = items.Slice(first, 4);
            var left = OneIfLess(children[1], children[0]);
            var right = 2 + OneIfLess(children[3], children[2]);
            var smallest = children[left];
            var other = children[right];
            if (VelaCompare.Less(other, smallest))
            {
                smallest = other;
                left = right;
            }

            if (!VelaCompare.Less(smallest, value))
            {
                items[slot] = value;
                return;
            }

            items[slot] = smallest;
            slot = first + left;
        }

        // Only the last node that has children can have fewer than four, and they have no children.
        if (slot <= (items.Length - 2) >> 2)
        {
            var smallest = (4 * slot) + 1;
            for (var next = smallest + 1; next < items.Length; next++)
            {
                if (VelaCompare.Less(items[next], items[smallest]))
                {
                    smallest = next;
                }
            }

            if (VelaCompare.Less(items[smallest], value))
            {
                items[slot] = items[smallest];
                slot = smallest;
            }
        }

        items[slot] = value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int needed) => Array.Resize(ref _items, VelaCapacity.Next(_items.Length, _items.Length + MinimumGrowth, needed));
}

/// <summary>
/// Provides a doubly linked list for generated Vela programs, comparable to C++ std::list,
/// Java LinkedList, and Rust LinkedList. Push and pop at both ends are O(1); value search
/// and removal are O(n). Iteration runs from the front to the back.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class VelaLinkedList<T> : IEnumerable<T>
{
    private readonly LinkedList<T> _items = new();

    /// <summary>Gets the number of elements stored in the list.</summary>
    public int Count => _items.Count;

    /// <summary>Adds <paramref name="value"/> to the front of the list.</summary>
    /// <param name="value">The value to add.</param>
    public void PushFront(T value) => _items.AddFirst(value);

    /// <summary>Adds <paramref name="value"/> to the back of the list.</summary>
    /// <param name="value">The value to add.</param>
    public void PushBack(T value) => _items.AddLast(value);

    /// <summary>Removes and returns the front value when the list is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> PopFront()
    {
        var first = _items.First;
        if (first is null)
        {
            return Option.None<T>();
        }

        _items.RemoveFirst();
        return Option.Some(first.Value);
    }

    /// <summary>Removes and returns the back value when the list is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> PopBack()
    {
        var last = _items.Last;
        if (last is null)
        {
            return Option.None<T>();
        }

        _items.RemoveLast();
        return Option.Some(last.Value);
    }

    /// <summary>Returns the front value without removing it when the list is not empty.</summary>
    /// <returns>An option containing the front value, or an empty option.</returns>
    public Option<T> PeekFront() => _items.First is { } first ? Option.Some(first.Value) : Option.None<T>();

    /// <summary>Returns the back value without removing it when the list is not empty.</summary>
    /// <returns>An option containing the back value, or an empty option.</returns>
    public Option<T> PeekBack() => _items.Last is { } last ? Option.Some(last.Value) : Option.None<T>();

    /// <summary>Determines whether <paramref name="value"/> is present.</summary>
    /// <param name="value">The value to test.</param>
    /// <returns><see langword="true"/> when the value is present; otherwise, <see langword="false"/>.</returns>
    public bool Contains(T value) => _items.Contains(value);

    /// <summary>Removes the first occurrence of <paramref name="value"/> from the list.</summary>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> when a value was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(T value) => _items.Remove(value);

    /// <summary>Removes every element from the list.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the list elements from front to back.</returns>
    public LinkedList<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

#pragma warning restore CA1711
