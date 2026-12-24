using System.Collections;

namespace Vela.Runtime;

/// <summary>A map that preserves first-insertion order while retaining O(1) expected key operations.</summary>
/// <typeparam name="TKey">The non-null key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class VelaOrderedMap<TKey, TValue> : IEnumerable<(TKey Key, TValue Value)>
    where TKey : notnull
{
    private readonly LinkedList<(TKey Key, TValue Value)> _entries = [];
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _nodes;

    /// <summary>Initializes an empty insertion-ordered map.</summary>
    public VelaOrderedMap() : this(0) { }

    /// <summary>Initializes an empty insertion-ordered map with room for at least <paramref name="capacity"/> entries.</summary>
    /// <param name="capacity">The initial entry capacity.</param>
    public VelaOrderedMap(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _nodes = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(capacity, EqualityComparer<TKey>.Default);
    }

    /// <summary>Gets the number of entries stored in insertion order.</summary>
    public int Count => _nodes.Count;

    /// <summary>Gets or sets the value associated with <paramref name="key"/> without moving an existing key.</summary>
    /// <param name="key">The key to read or write.</param>
    /// <returns>The associated value.</returns>
    public TValue this[TKey key]
    {
        get => _nodes[key].Value.Value;
        set => Set(key, value);
    }

    /// <summary>Reads a value, raising a catchable Vela failure when the key is absent.</summary>
    /// <param name="key">The key to read.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The associated value.</returns>
    public TValue Get(TKey key, string sourceLocation)
    {
        if (!_nodes.TryGetValue(key, out var node))
        {
            VelaGuards.ThrowKeyNotFound(key, sourceLocation);
        }

        return node.Value.Value;
    }

    /// <summary>Adds a new key at the end or replaces an existing value in its original position.</summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to associate with the key.</param>
    public void Set(TKey key, TValue value)
    {
        if (_nodes.TryGetValue(key, out var node))
        {
            node.Value = (key, value);
            return;
        }

        _nodes[key] = _entries.AddLast((key, value));
    }

    /// <summary>Looks up a value without throwing when the key is absent.</summary>
    /// <param name="key">The key to look up.</param>
    /// <returns>The associated value, or an empty option.</returns>
    public Option<TValue> TryGet(TKey key) => _nodes.TryGetValue(key, out var node) ? Option.Some(node.Value.Value) : Option.None<TValue>();

    /// <summary>Returns the value of <paramref name="key"/>, or <paramref name="fallback"/> when it is absent.</summary>
    public TValue GetOr(TKey key, TValue fallback) => _nodes.TryGetValue(key, out var node) ? node.Value.Value : fallback;

    /// <summary>Returns a new list with the keys, in the order of their first insertion.</summary>
    public VelaVector<TKey> Keys()
    {
        var keys = new VelaVector<TKey>(Count);
        foreach (var entry in this)
        {
            keys.Append(entry.Key);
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

    /// <summary>Determines whether a key is present.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns><see langword="true"/> when present.</returns>
    public bool Contains(TKey key) => _nodes.ContainsKey(key);

    /// <summary>Removes one entry in O(1) expected time.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> when an entry was removed.</returns>
    public bool Remove(TKey key)
    {
        if (!_nodes.Remove(key, out var node))
        {
            return false;
        }

        _entries.Remove(node);
        return true;
    }

    /// <summary>Returns the first inserted key that remains present.</summary>
    /// <returns>The first key, or an empty option.</returns>
    public Option<TKey> FirstKey() => _entries.First is { } node ? Option.Some(node.Value.Key) : Option.None<TKey>();

    /// <summary>Returns the last inserted key that remains present.</summary>
    /// <returns>The last key, or an empty option.</returns>
    public Option<TKey> LastKey() => _entries.Last is { } node ? Option.Some(node.Value.Key) : Option.None<TKey>();

    /// <summary>Ensures hash capacity for at least <paramref name="capacity"/> keys.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = _nodes.EnsureCapacity(capacity);
    }

    /// <summary>Removes all entries.</summary>
    public void Clear()
    {
        _entries.Clear();
        _nodes.Clear();
    }

    /// <summary>Returns entries in first-insertion order.</summary>
    /// <returns>An enumerator over key/value tuples.</returns>
    public LinkedList<(TKey Key, TValue Value)>.Enumerator GetEnumerator() => _entries.GetEnumerator();

    IEnumerator<(TKey Key, TValue Value)> IEnumerable<(TKey Key, TValue Value)>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A map from one key to an ordered list of values, preserving first-seen key order.</summary>
/// <typeparam name="TKey">The non-null key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class VelaMultiMap<TKey, TValue> : IEnumerable<(TKey Key, TValue Value)>
    where TKey : notnull
{
    private readonly Dictionary<TKey, List<TValue>> _values;
    private readonly List<TKey> _keyOrder = [];
    private int _valueCount;

    /// <summary>Initializes an empty multimap.</summary>
    public VelaMultiMap() : this(0) { }

    /// <summary>Initializes an empty multimap with room for at least <paramref name="capacity"/> keys.</summary>
    /// <param name="capacity">The initial key capacity.</param>
    public VelaMultiMap(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _values = new Dictionary<TKey, List<TValue>>(capacity, EqualityComparer<TKey>.Default);
        _keyOrder.EnsureCapacity(capacity);
    }

    /// <summary>Gets the number of distinct keys.</summary>
    public int Count => _values.Count;

    /// <summary>Returns the total number of values stored under all keys.</summary>
    /// <returns>The flattened entry count.</returns>
    public int ValueCount() => _valueCount;

    /// <summary>Appends a value under a key, preserving value insertion order.</summary>
    /// <param name="key">The key to append under.</param>
    /// <param name="value">The value to append.</param>
    public void Add(TKey key, TValue value)
    {
        if (!_values.TryGetValue(key, out var values))
        {
            values = [];
            _values[key] = values;
            _keyOrder.Add(key);
        }

        values.Add(value);
        _valueCount++;
    }

    /// <summary>Returns a snapshot of all values for a key, or an empty list when it is absent.</summary>
    /// <param name="key">The key to read.</param>
    /// <returns>A mutable snapshot that does not alias the multimap storage.</returns>
    public VelaVector<TValue> GetAll(TKey key) => _values.TryGetValue(key, out var values) ? new VelaVector<TValue>(values) : new VelaVector<TValue>();

    /// <summary>Determines whether a key has at least one value.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns><see langword="true"/> when present.</returns>
    public bool ContainsKey(TKey key) => _values.ContainsKey(key);

    /// <summary>Determines whether an exact key/value pair is present.</summary>
    /// <param name="key">The key to test.</param>
    /// <param name="value">The value to test.</param>
    /// <returns><see langword="true"/> when the pair is present.</returns>
    public bool Contains(TKey key, TValue value) => _values.TryGetValue(key, out var values) && values.Contains(value);

    /// <summary>Removes the first matching value under a key.</summary>
    /// <param name="key">The key to update.</param>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> when a value was removed.</returns>
    public bool RemoveOne(TKey key, TValue value)
    {
        if (!_values.TryGetValue(key, out var values) || !values.Remove(value))
        {
            return false;
        }

        _valueCount--;
        if (values.Count == 0)
        {
            _ = _values.Remove(key);
            _ = _keyOrder.Remove(key);
        }

        return true;
    }

    /// <summary>Removes every value under a key.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> when the key existed.</returns>
    public bool RemoveAll(TKey key)
    {
        if (!_values.Remove(key, out var values))
        {
            return false;
        }

        _valueCount -= values.Count;
        _ = _keyOrder.Remove(key);
        return true;
    }

    /// <summary>Returns distinct keys as a snapshot in first-seen order.</summary>
    /// <returns>A mutable key snapshot.</returns>
    public VelaVector<TKey> Keys() => new(_keyOrder);

    /// <summary>Ensures hash capacity for at least <paramref name="capacity"/> distinct keys.</summary>
    /// <param name="capacity">The requested minimum key capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = _values.EnsureCapacity(capacity);
        _ = _keyOrder.EnsureCapacity(capacity);
    }

    /// <summary>Removes all keys and values.</summary>
    public void Clear()
    {
        _values.Clear();
        _keyOrder.Clear();
        _valueCount = 0;
    }

    /// <summary>Returns flattened key/value entries in first-seen key order and value insertion order.</summary>
    /// <returns>An enumerator over a stable snapshot.</returns>
    public IEnumerator<(TKey Key, TValue Value)> GetEnumerator()
    {
        var snapshot = new List<(TKey Key, TValue Value)>(_valueCount);
        foreach (var key in _keyOrder)
        {
            foreach (var value in _values[key])
            {
                snapshot.Add((key, value));
            }
        }

        return snapshot.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A bounded cache that evicts the least recently used entry in O(1) expected time.</summary>
/// <typeparam name="TKey">The non-null key type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class VelaLruCache<TKey, TValue> : IEnumerable<(TKey Key, TValue Value)>
    where TKey : notnull
{
    private readonly LinkedList<(TKey Key, TValue Value)> _entries = [];
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _nodes;

    /// <summary>Initializes a cache that stores at most <paramref name="capacity"/> entries.</summary>
    /// <param name="capacity">The positive maximum entry count.</param>
    public VelaLruCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _nodes = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(capacity, EqualityComparer<TKey>.Default);
    }

    /// <summary>Gets the current entry count.</summary>
    public int Count => _nodes.Count;

    /// <summary>Gets the maximum entry count.</summary>
    public int Capacity { get; }

    /// <summary>Gets or sets a cached value and marks its key most recently used.</summary>
    /// <param name="key">The key to read or write.</param>
    /// <returns>The cached value.</returns>
    public TValue this[TKey key]
    {
        get
        {
            var node = _nodes[key];
            Touch(node);
            return node.Value.Value;
        }
        set => Set(key, value);
    }

    /// <summary>Reads a value and marks it most recently used, raising a Vela failure when absent.</summary>
    /// <param name="key">The key to read.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The cached value.</returns>
    public TValue Get(TKey key, string sourceLocation)
    {
        if (!_nodes.TryGetValue(key, out var node))
        {
            VelaGuards.ThrowKeyNotFound(key, sourceLocation);
        }

        Touch(node);
        return node.Value.Value;
    }

    /// <summary>Adds or replaces a value, marks it most recently used, and evicts the tail when over capacity.</summary>
    /// <param name="key">The key to add or update.</param>
    /// <param name="value">The value to cache.</param>
    public void Set(TKey key, TValue value)
    {
        if (_nodes.TryGetValue(key, out var node))
        {
            node.Value = (key, value);
            Touch(node);
            return;
        }

        _nodes[key] = _entries.AddFirst((key, value));
        if (_nodes.Count > Capacity)
        {
            var tail = _entries.Last!;
            _ = _nodes.Remove(tail.Value.Key);
            _entries.RemoveLast();
        }
    }

    /// <summary>Looks up and touches a value without throwing when its key is absent.</summary>
    /// <param name="key">The key to look up.</param>
    /// <returns>The cached value, or an empty option.</returns>
    public Option<TValue> TryGet(TKey key)
    {
        if (!_nodes.TryGetValue(key, out var node))
        {
            return Option.None<TValue>();
        }

        Touch(node);
        return Option.Some(node.Value.Value);
    }

    /// <summary>Determines whether a key is cached without changing its recency.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns><see langword="true"/> when present.</returns>
    public bool Contains(TKey key) => _nodes.ContainsKey(key);

    /// <summary>Removes a cached entry.</summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> when an entry was removed.</returns>
    public bool Remove(TKey key)
    {
        if (!_nodes.Remove(key, out var node))
        {
            return false;
        }

        _entries.Remove(node);
        return true;
    }

    /// <summary>Pre-sizes hash storage up to the cache capacity; it never raises the entry limit.</summary>
    /// <param name="capacity">The requested hash capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = _nodes.EnsureCapacity(Math.Min(capacity, Capacity));
    }

    /// <summary>Removes all cached entries while retaining the capacity limit.</summary>
    public void Clear()
    {
        _entries.Clear();
        _nodes.Clear();
    }

    /// <summary>Returns entries from most recently used to least recently used.</summary>
    /// <returns>An enumerator over key/value tuples.</returns>
    public LinkedList<(TKey Key, TValue Value)>.Enumerator GetEnumerator() => _entries.GetEnumerator();

    IEnumerator<(TKey Key, TValue Value)> IEnumerable<(TKey Key, TValue Value)>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Touch(LinkedListNode<(TKey Key, TValue Value)> node)
    {
        if (ReferenceEquals(_entries.First, node))
        {
            return;
        }

        _entries.Remove(node);
        _entries.AddFirst(node);
    }
}

/// <summary>A prefix tree over UTF-16 text keys with deterministic ordinal traversal.</summary>
/// <typeparam name="TValue">The value type stored at terminal keys.</typeparam>
public sealed class VelaTrie<TValue> : IEnumerable<(string Key, TValue Value)>
{
    private Node _root = new();

    /// <summary>Gets the number of terminal keys.</summary>
    public int Count { get; private set; }

    /// <summary>Adds or replaces the value at an exact text key; the empty key is stored at the root.</summary>
    /// <param name="key">The exact key.</param>
    /// <param name="value">The value to store.</param>
    public void Set(string key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        var node = _root;
        foreach (var character in key)
        {
            if (!node.Children.TryGetValue(character, out var child))
            {
                child = new Node();
                node.Children[character] = child;
            }

            node = child;
        }

        if (!node.HasValue)
        {
            Count++;
        }

        node.HasValue = true;
        node.Value = value;
    }

    /// <summary>Looks up an exact key without throwing when it is absent or only a prefix.</summary>
    /// <param name="key">The exact key.</param>
    /// <returns>The stored value, or an empty option.</returns>
    public Option<TValue> TryGet(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var node = FindNode(key);
        return node is { HasValue: true } ? Option.Some(node.Value!) : Option.None<TValue>();
    }

    /// <summary>Determines whether an exact terminal key exists.</summary>
    /// <param name="key">The exact key.</param>
    /// <returns><see langword="true"/> when the key was inserted.</returns>
    public bool Contains(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return FindNode(key) is { HasValue: true };
    }

    /// <summary>Removes an exact key and prunes now-unused suffix nodes.</summary>
    /// <param name="key">The exact key.</param>
    /// <returns><see langword="true"/> when a key was removed.</returns>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var removed = RemoveKey(key);
        return removed;
    }

    /// <summary>Returns terminal keys beginning with a prefix in ordinal order.</summary>
    /// <param name="prefix">The prefix to match; empty returns every key.</param>
    /// <returns>A snapshot of matching keys.</returns>
    public VelaVector<string> KeysWithPrefix(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        var keys = new List<string>();
        var node = FindNode(prefix);
        if (node is not null)
        {
            Collect(node, prefix, keys, null);
        }

        return new VelaVector<string>(keys);
    }

    /// <summary>Returns the longest inserted key that is a prefix of the supplied text.</summary>
    /// <param name="text">The text to inspect.</param>
    /// <returns>The longest matching inserted key, or an empty option.</returns>
    public Option<string> LongestPrefix(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var node = _root;
        var best = node.HasValue ? 0 : -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (!node.Children.TryGetValue(text[index], out node))
            {
                break;
            }

            if (node.HasValue)
            {
                best = index + 1;
            }
        }

        return best < 0 ? Option.None<string>() : Option.Some(text[..best]);
    }

    /// <summary>Removes every key and node.</summary>
    public void Clear()
    {
        _root = new Node();
        Count = 0;
    }

    /// <summary>Returns terminal entries in ordinal key order.</summary>
    /// <returns>An enumerator over a stable snapshot.</returns>
    public IEnumerator<(string Key, TValue Value)> GetEnumerator()
    {
        var keys = new List<string>(Count);
        var entries = new List<(string Key, TValue Value)>(Count);
        Collect(_root, string.Empty, keys, entries);
        return entries.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private Node? FindNode(string key)
    {
        var node = _root;
        foreach (var character in key)
        {
            if (!node.Children.TryGetValue(character, out node))
            {
                return null;
            }
        }

        return node;
    }

    private bool RemoveKey(string key)
    {
        var path = new List<(Node Parent, char Character, Node Child)>(key.Length);
        var node = _root;
        foreach (var character in key)
        {
            if (!node.Children.TryGetValue(character, out var child))
            {
                return false;
            }

            path.Add((node, character, child));
            node = child;
        }

        if (!node.HasValue)
        {
            return false;
        }

        node.HasValue = false;
        node.Value = default;
        Count--;
        for (var index = path.Count - 1; index >= 0; index--)
        {
            var (parent, character, child) = path[index];
            if (child.HasValue || child.Children.Count > 0)
            {
                break;
            }

            _ = parent.Children.Remove(character);
        }

        return true;
    }

    private static void Collect(Node node, string prefix, List<string> keys, List<(string Key, TValue Value)>? entries)
    {
        var pending = new Stack<(Node Node, string Prefix)>();
        pending.Push((node, prefix));
        while (pending.TryPop(out var current))
        {
            if (current.Node.HasValue)
            {
                keys.Add(current.Prefix);
                entries?.Add((current.Prefix, current.Node.Value!));
            }

            foreach (var character in current.Node.Children.Keys.OrderDescending())
            {
                pending.Push((current.Node.Children[character], current.Prefix + character));
            }
        }
    }

    private sealed class Node
    {
        public Dictionary<char, Node> Children { get; } = [];

        public bool HasValue { get; set; }

        public TValue? Value { get; set; }
    }
}

/// <summary>Disjoint-set union with path halving and union by size.</summary>
/// <typeparam name="T">The non-null element type.</typeparam>
public sealed class VelaUnionFind<T> : IEnumerable<T>
    where T : notnull
{
    private readonly Dictionary<T, T> _parents = new(EqualityComparer<T>.Default);
    private readonly Dictionary<T, int> _sizes = new(EqualityComparer<T>.Default);
    private readonly List<T> _order = [];

    /// <summary>Gets the number of elements ever added and not cleared.</summary>
    public int Count => _parents.Count;

    /// <summary>Returns the current number of disjoint sets.</summary>
    /// <returns>The set count.</returns>
    public int SetCount() => _sizes.Count;

    /// <summary>Creates a singleton set when the value is new.</summary>
    /// <param name="value">The element to add.</param>
    /// <returns><see langword="true"/> when a new singleton set was created.</returns>
    public bool MakeSet(T value)
    {
        if (_parents.ContainsKey(value))
        {
            return false;
        }

        _parents[value] = value;
        _sizes[value] = 1;
        _order.Add(value);
        return true;
    }

    /// <summary>Finds the representative of a known element, compressing its path.</summary>
    /// <param name="value">The element to locate.</param>
    /// <returns>The representative, or an empty option for an unknown element.</returns>
    public Option<T> Find(T value) => _parents.ContainsKey(value) ? Option.Some(FindRoot(value)) : Option.None<T>();

    /// <summary>Unions two elements, first creating singleton sets for unknown elements.</summary>
    /// <param name="left">The first element.</param>
    /// <param name="right">The second element.</param>
    /// <returns><see langword="true"/> when two distinct sets merged.</returns>
    public bool Union(T left, T right)
    {
        _ = MakeSet(left);
        _ = MakeSet(right);
        var leftRoot = FindRoot(left);
        var rightRoot = FindRoot(right);
        if (EqualityComparer<T>.Default.Equals(leftRoot, rightRoot))
        {
            return false;
        }

        if (_sizes[leftRoot] < _sizes[rightRoot])
        {
            (leftRoot, rightRoot) = (rightRoot, leftRoot);
        }

        _parents[rightRoot] = leftRoot;
        _sizes[leftRoot] += _sizes[rightRoot];
        _ = _sizes.Remove(rightRoot);
        return true;
    }

    /// <summary>Determines whether two known elements share a set.</summary>
    /// <param name="left">The first element.</param>
    /// <param name="right">The second element.</param>
    /// <returns><see langword="true"/> when both are known and connected.</returns>
    public bool Connected(T left, T right) => _parents.ContainsKey(left)
        && _parents.ContainsKey(right)
        && EqualityComparer<T>.Default.Equals(FindRoot(left), FindRoot(right));

    /// <summary>Removes all elements and sets.</summary>
    public void Clear()
    {
        _parents.Clear();
        _sizes.Clear();
        _order.Clear();
    }

    /// <summary>Returns elements in insertion order.</summary>
    /// <returns>An enumerator over known elements.</returns>
    public List<T>.Enumerator GetEnumerator() => _order.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private T FindRoot(T value)
    {
        var root = value;
        while (!EqualityComparer<T>.Default.Equals(_parents[root], root))
        {
            root = _parents[root];
        }

        while (!EqualityComparer<T>.Default.Equals(_parents[value], root))
        {
            var next = _parents[value];
            _parents[value] = root;
            value = next;
        }

        return root;
    }
}
