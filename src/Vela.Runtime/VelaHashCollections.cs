using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>
/// Provides a hash map for generated Vela programs. Lookup, insertion, and removal are O(1) expected.
/// </summary>
/// <typeparam name="TKey">The non-null key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class VelaHashMap<TKey, TValue>
    : IEnumerable<(TKey Key, TValue Value)>
    where TKey : notnull
{
    // The maps of a request share this one until their first key, because most of them stay empty. Nobody may write to it.
    private static readonly Dictionary<TKey, TValue> NoInput = [];

    private Dictionary<TKey, TValue> _items;

    // A flag costs less in each insertion than a comparison with NoInput.
    private bool _isShared;

    /// <summary>Initializes an empty hash map with the runtime default capacity.</summary>
    public VelaHashMap()
        : this(0)
    {
    }

    /// <summary>Initializes an empty hash map with at least <paramref name="capacity"/> entry slots.</summary>
    /// <param name="capacity">The initial entry capacity.</param>
    public VelaHashMap(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = new Dictionary<TKey, TValue>(capacity, EqualityComparer<TKey>.Default);
    }

    /// <summary>Initializes the map of <see cref="VelaHashMap.ForInput"/>.</summary>
    internal VelaHashMap(bool isShared)
    {
        _items = NoInput;
        _isShared = isShared;
    }

    /// <summary>Gets the number of key-value pairs stored in the map.</summary>
    public int Count => _items.Count;

    /// <summary>Gets or sets the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to read or write.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when the key is not present during a read.</exception>
    public TValue this[TKey key]
    {
        get => _items[key];
        set => Writable()[key] = value;
    }

    /// <summary>Reads the value for <paramref name="key"/>, raising a catchable Vela failure when it is absent.</summary>
    /// <param name="key">The key to read.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TValue Get(TKey key, string sourceLocation)
    {
        if (!_items.TryGetValue(key, out var value))
        {
            VelaGuards.ThrowKeyNotFound(key, sourceLocation);
        }

        return value;
    }

    /// <summary>Adds or replaces the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to associate with the key.</param>
    public void Set(TKey key, TValue value) => Writable()[key] = value;

    /// <summary>Looks up a value without throwing when <paramref name="key"/> is absent.</summary>
    /// <param name="key">The key to look up.</param>
    /// <returns>An option containing the associated value, or an empty option.</returns>
    public Option<TValue> TryGet(TKey key) => _items.TryGetValue(key, out var value)
        ? Option.Some(value)
        : Option.None<TValue>();

    /// <summary>Returns the value of <paramref name="key"/>, or <paramref name="fallback"/> when it is absent.</summary>
    public TValue GetOr(TKey key, TValue fallback) => _items.TryGetValue(key, out var value) ? value : fallback;

    /// <summary>Returns a new list with the keys, in no particular order.</summary>
    public VelaVector<TKey> Keys()
    {
        var keys = new VelaVector<TKey>(_items.Count);
        foreach (var entry in _items)
        {
            keys.Append(entry.Key);
        }

        return keys;
    }

    /// <summary>Returns a new list with the values, in the order of <see cref="Keys"/>.</summary>
    public VelaVector<TValue> Values()
    {
        var values = new VelaVector<TValue>(_items.Count);
        foreach (var entry in _items)
        {
            values.Append(entry.Value);
        }

        return values;
    }

    /// <summary>Determines whether <paramref name="key"/> is present.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns><see langword="true"/> when the key is present; otherwise, <see langword="false"/>.</returns>
    public bool Contains(TKey key) => _items.ContainsKey(key);

    /// <summary>Removes the value associated with <paramref name="key"/>.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> when an entry was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(TKey key) => _items.Remove(key);

    /// <summary>Ensures capacity for at least <paramref name="capacity"/> entries.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = Writable().EnsureCapacity(capacity);
    }

    /// <summary>Removes all entries from the map.</summary>
    public void Clear()
    {
        if (!_isShared)
        {
            _items.Clear();
        }
    }

    /// <summary>Returns an enumerator over the entries as key/value tuples; generated <c>for</c> loops bind to it.</summary>
    /// <returns>A value-type enumerator over the map entries.</returns>
    public Enumerator GetEnumerator() => new(_items.GetEnumerator());

    IEnumerator<(TKey Key, TValue Value)> IEnumerable<(TKey Key, TValue Value)>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Finds the place of a value, or a null reference. The next change of the map makes the place wrong.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref TValue Find(TKey key) => ref CollectionsMarshal.GetValueRefOrNullRef(_items, key);

    private Dictionary<TKey, TValue> Writable() => _isShared ? First() : _items;

    // Out of line, so that the insertions stay small enough for the compiler to put them in the loops that call them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Dictionary<TKey, TValue> First()
    {
        _isShared = false;
        return _items = new Dictionary<TKey, TValue>(VelaInputKeyComparer<TKey>.Instance);
    }

    /// <summary>Enumerates hash-map entries as key/value tuples without allocating an enumerator object.</summary>
    public struct Enumerator : IEnumerator<(TKey Key, TValue Value)>
    {
        private Dictionary<TKey, TValue>.Enumerator _inner;

        internal Enumerator(Dictionary<TKey, TValue>.Enumerator inner) => _inner = inner;

        /// <summary>Gets the current key/value entry.</summary>
        public (TKey Key, TValue Value) Current => (_inner.Current.Key, _inner.Current.Value);

        object IEnumerator.Current => Current;

        /// <summary>Advances to the next entry.</summary>
        /// <returns><see langword="true"/> while entries remain.</returns>
        public bool MoveNext() => _inner.MoveNext();

        void IEnumerator.Reset() => throw new NotSupportedException();

        /// <summary>Releases the wrapped enumerator.</summary>
        public void Dispose() => _inner.Dispose();
    }
}

/// <summary>Creates the maps that need more than their constructor.</summary>
public static class VelaHashMap
{
    /// <summary>
    /// Creates an empty map for the keys of a request, a file or another source that the program does not control. Such keys
    /// can have been chosen to make a map slow, so this one hashes numbers with a secret.
    /// </summary>
    public static VelaHashMap<TKey, TValue> ForInput<TKey, TValue>() where TKey : notnull => new(isShared: true);

    /// <summary>Adds to the value of a key, which starts with <paramref name="first"/> if the map does not have it. A sum that fails changes nothing.</summary>
    public static int AddOr<TKey>(VelaHashMap<TKey, int> map, TKey key, int first, int amount, string location) where TKey : notnull
    {
        ref var value = ref map.Find(key);
        if (!Unsafe.IsNullRef(ref value))
        {
            return value = VelaNumeric.Add(value, amount, location);
        }

        var added = VelaNumeric.Add(first, amount, location);
        map.Set(key, added);
        return added;
    }

    /// <inheritdoc cref="AddOr{TKey}(VelaHashMap{TKey, int}, TKey, int, int, string)"/>
    public static long AddOr<TKey>(VelaHashMap<TKey, long> map, TKey key, long first, long amount, string location) where TKey : notnull
    {
        ref var value = ref map.Find(key);
        if (!Unsafe.IsNullRef(ref value))
        {
            return value = VelaNumeric.Add(value, amount, location);
        }

        var added = VelaNumeric.Add(first, amount, location);
        map.Set(key, added);
        return added;
    }

    /// <summary>Adds to the value of a key that the map has.</summary>
    public static int AddTo<TKey>(VelaHashMap<TKey, int> map, TKey key, int amount, string location, string keyLocation) where TKey : notnull
    {
        ref var value = ref map.Find(key);
        if (Unsafe.IsNullRef(ref value))
        {
            VelaGuards.ThrowKeyNotFound(key, keyLocation);
        }

        return value = VelaNumeric.Add(value, amount, location);
    }

    /// <inheritdoc cref="AddTo{TKey}(VelaHashMap{TKey, int}, TKey, int, string, string)"/>
    public static long AddTo<TKey>(VelaHashMap<TKey, long> map, TKey key, long amount, string location, string keyLocation) where TKey : notnull
    {
        ref var value = ref map.Find(key);
        if (Unsafe.IsNullRef(ref value))
        {
            VelaGuards.ThrowKeyNotFound(key, keyLocation);
        }

        return value = VelaNumeric.Add(value, amount, location);
    }
}

/// <summary>
/// Provides a hash set for generated Vela programs. Add, containment, and removal are O(1) expected.
/// </summary>
/// <typeparam name="T">The non-null element type.</typeparam>
public sealed class VelaHashSet<T>
    : IEnumerable<T>
    where T : notnull
{
    private readonly HashSet<T> _items;

    /// <summary>Initializes an empty hash set with the runtime default capacity.</summary>
    public VelaHashSet()
        : this(0)
    {
    }

    /// <summary>Initializes an empty hash set with at least <paramref name="capacity"/> entry slots.</summary>
    /// <param name="capacity">The initial entry capacity.</param>
    public VelaHashSet(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = new HashSet<T>(capacity, EqualityComparer<T>.Default);
    }

    private VelaHashSet(HashSet<T> items) => _items = items;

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

    /// <summary>Ensures capacity for at least <paramref name="capacity"/> entries.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = _items.EnsureCapacity(capacity);
    }

    /// <summary>Returns a new set with the elements of both sets.</summary>
    public VelaHashSet<T> Union(VelaHashSet<T> other)
    {
        // The larger set is copied without computing its hashes again.
        var (larger, smaller) = Count >= other.Count ? (_items, other._items) : (other._items, _items);
        var result = new HashSet<T>(larger, EqualityComparer<T>.Default);
        foreach (var item in smaller)
        {
            _ = result.Add(item);
        }

        return new VelaHashSet<T>(result);
    }

    /// <summary>Returns a new set with the elements that are in both sets.</summary>
    public VelaHashSet<T> Intersect(VelaHashSet<T> other)
    {
        var (larger, smaller) = Count >= other.Count ? (_items, other._items) : (other._items, _items);
        var result = new VelaHashSet<T>();
        foreach (var item in smaller)
        {
            if (larger.Contains(item))
            {
                _ = result.Add(item);
            }
        }

        return result;
    }

    /// <summary>Returns a new set with the elements that are not in <paramref name="other"/>.</summary>
    public VelaHashSet<T> Except(VelaHashSet<T> other)
    {
        var result = new VelaHashSet<T>();
        foreach (var item in _items)
        {
            if (!other._items.Contains(item))
            {
                _ = result.Add(item);
            }
        }

        return result;
    }

    /// <summary>Removes all values from the set.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the set elements.</returns>
    public HashSet<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
