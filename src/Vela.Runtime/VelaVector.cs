using System.Collections;

namespace Vela.Runtime;

/// <summary>
/// Provides a contiguous, resizable sequence for generated Vela programs.
/// Indexing is O(1); appending and removing the last element are O(1) amortized.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710", Justification = "VelaVector is part of the generated program ABI.")]
public sealed class VelaVector<T> : ICollection<T>
{
    private readonly List<T> _items;

    // ICollection lets the source-generated JSON reader populate Vela lists without reflection.
    bool ICollection<T>.IsReadOnly => false;
    void ICollection<T>.Add(T item) => Append(item);
    bool ICollection<T>.Remove(T item) => _items.Remove(item);
    bool ICollection<T>.Contains(T item) => _items.Contains(item);
    void ICollection<T>.CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <summary>Initializes an empty vector with the runtime default capacity.</summary>
    public VelaVector()
        : this(0)
    {
    }

    /// <summary>Initializes an empty vector with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaVector(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _items = new List<T>(capacity);
    }

    /// <summary>Initializes a vector by copying <paramref name="items"/>.</summary>
    /// <param name="items">The source elements to copy.</param>
    public VelaVector(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = new List<T>(items);
    }

    /// <summary>Gets the number of elements currently stored in the vector.</summary>
    public int Count => _items.Count;

    /// <summary>Gets the number of elements that fit before the next capacity expansion.</summary>
    public int Capacity => _items.Capacity;

    /// <summary>Gets or sets an element by its zero-based index.</summary>
    /// <param name="index">The zero-based element index.</param>
    /// <returns>The element at <paramref name="index"/>.</returns>
    public T this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    /// <summary>Gets an element and preserves the originating Vela source location on a bounds failure.</summary>
    public T Get(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _items.Count, sourceLocation);
        return _items[index];
    }

    /// <summary>Sets an element and preserves the originating Vela source location on a bounds failure.</summary>
    public void Set(int index, T value, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _items.Count, sourceLocation);
        _items[index] = value;
    }

    /// <summary>Appends <paramref name="value"/> to the end of the vector.</summary>
    /// <param name="value">The value to append.</param>
    public void Append(T value) => _items.Add(value);

    /// <summary>Returns another vector with the same elements.</summary>
    public VelaVector<T> Copy() => new(_items);

    /// <summary>Inserts <paramref name="value"/> before the element at <paramref name="index"/>, or at the end.</summary>
    public void Insert(int index, T value, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _items.Count + 1, sourceLocation);
        _items.Insert(index, value);
    }

    /// <summary>Removes and returns the element at <paramref name="index"/>. The elements after it move up.</summary>
    public T RemoveAt(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _items.Count, sourceLocation);
        var value = _items[index];
        _items.RemoveAt(index);
        return value;
    }

    /// <summary>Removes and returns the last element when the vector is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Pop()
    {
        if (_items.Count == 0)
        {
            return Option.None<T>();
        }

        var lastIndex = _items.Count - 1;
        var value = _items[lastIndex];
        _items.RemoveAt(lastIndex);
        return Option.Some(value);
    }

    /// <summary>Ensures that the vector can store at least <paramref name="capacity"/> elements without growing.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _items.Capacity)
        {
            _items.Capacity = capacity;
        }
    }

    /// <summary>Removes every element while retaining the allocated capacity.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the vector elements in index order.</returns>
    public List<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
