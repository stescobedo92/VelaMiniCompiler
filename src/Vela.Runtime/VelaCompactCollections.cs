using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Read-only snapshot of keys and values. Values are copied shallowly.</summary>
public sealed class VelaFrozenMap<TKey, TValue>(VelaHashMap<TKey, TValue> source) where TKey : notnull
{
    private readonly FrozenDictionary<TKey, TValue> _items =
        source.ToFrozenDictionary(static pair => pair.Key, static pair => pair.Value);

    /// <summary>Number of distinct keys at construction.</summary>
    public int Count => _items.Count;

    /// <summary>Tests for a key without retrieving its value.</summary>
    public bool Contains(TKey key) => _items.ContainsKey(key);

    /// <summary>Reads a key or raises a located Vela error.</summary>
    public TValue Get(TKey key, string location)
    {
        if (!_items.TryGetValue(key, out var value))
        {
            VelaGuards.ThrowKeyNotFound(key, location);
        }

        return value;
    }

    /// <summary>Reads a key, returning the supplied fallback when absent.</summary>
    public TValue GetOr(TKey key, TValue fallback) => _items.GetValueOrDefault(key, fallback);
}

/// <summary>Read-only membership snapshot.</summary>
public sealed class VelaFrozenSet<T>(VelaHashSet<T> source) where T : notnull
{
    private readonly FrozenSet<T> _items = source.ToFrozenSet();

    /// <summary>Number of distinct values.</summary>
    public int Count => _items.Count;

    /// <summary>Checks membership without changing the source.</summary>
    public bool Contains(T item) => _items.Contains(item);
}

/// <summary>A fixed window over an array. All accesses retain the original initialization checks.</summary>
public readonly struct VelaSlice<T>
{
    private readonly VelaArray<T> _array;
    private readonly int _start;

    /// <summary>Creates a window with a zero-based start and a length.</summary>
    public VelaSlice(VelaArray<T> array, int start, int length, string location)
    {
        ArgumentNullException.ThrowIfNull(array);
        if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
        {
            throw new VelaFormatException("Slice is outside the array.", location);
        }

        _array = array;
        _start = start;
        Count = length;
    }

    /// <summary>Number of elements in this window.</summary>
    public int Count { get; }

    /// <summary>Reads an element relative to the beginning of the window.</summary>
    public T Get(int index, string location) => _array.Get(_start + Dimensions.Index(index, Count, location), location);

    /// <summary>Writes through to the original array.</summary>
    public void Set(int index, T value, string location) => _array.Set(_start + Dimensions.Index(index, Count, location), value, location);
}

/// <summary>A list with four inline elements and a spill buffer for longer sequences.</summary>
public sealed class VelaSmallList<T>
{
    [InlineArray(4)]
    private struct Buffer
    {
        private T _first;
    }

    private Buffer _inline;
    private VelaVector<T>? _overflow;
    private int _count;

    /// <summary>Number of stored elements.</summary>
    public int Count => _overflow?.Count ?? _count;

    /// <summary>Adds the next element, allocating the spill buffer only on the fifth append.</summary>
    public void Append(T value)
    {
        if (_count < 4)
        {
            _inline[_count++] = value;
            return;
        }

        if (_overflow is null)
        {
            var items = new VelaVector<T>(8);
            for (var i = 0; i < 4; i++)
            {
                items.Append(_inline[i]);
            }

            _inline = default;
            _overflow = items;
        }

        _overflow.Append(value);
    }

    /// <summary>Reads one element with the source location of the Vela call.</summary>
    public T Get(int index, string location) => _overflow is null
        ? _inline[Dimensions.Index(index, _count, location)] : _overflow.Get(index, location);
}

/// <summary>Directed graph in compressed sparse row format. Each row preserves insertion order.</summary>
public sealed class VelaCsrGraph
{
    private readonly int[] _offsets;
    private readonly int[] _edges;

    /// <summary>Copies a list of adjacency lists, validating all destinations.</summary>
    public VelaCsrGraph(VelaVector<VelaVector<int>> rows, string location)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _offsets = new int[Contract.Capacity((long)rows.Count + 1, 1, location)];
        var index = 0;
        long total = 0;
        foreach (var row in rows.Items)
        {
            total += row.Count;
            _offsets[++index] = Contract.Capacity(total, 0, location);
        }

        _edges = new int[(int)total];
        index = 0;
        foreach (var row in rows.Items)
        {
            foreach (var destination in row.Items)
            {
                _edges[index++] = Dimensions.Index(destination, Count, location);
            }
        }
    }

    /// <summary>Number of vertices, including vertices with no outgoing edges.</summary>
    public int Count => _offsets.Length - 1;

    /// <summary>Number of outgoing edges.</summary>
    public int Degree(int vertex, string location)
    {
        Dimensions.Index(vertex, Count, location);
        return _offsets[vertex + 1] - _offsets[vertex];
    }

    /// <summary>Destination of a zero-based outgoing edge.</summary>
    public int Neighbor(int vertex, int edge, string location)
    {
        var degree = Degree(vertex, location);
        return _edges[_offsets[vertex] + Dimensions.Index(edge, degree, location)];
    }
}
