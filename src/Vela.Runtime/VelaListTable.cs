using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// A list of lists that has the count and the elements of the inner lists itself, next to each other. The compiler uses it
/// when only one variable can reach them, so nobody sees that they are not objects.
/// </summary>
/// <remarks>
/// A program that visits a graph goes to a different list each time. Without an object for each list there is one place less
/// to wait for, and the garbage collector has nothing to follow from the table except the elements.
/// </remarks>
/// <typeparam name="T">The type of the elements of the inner lists.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class VelaListTable<T>
{
    private VelaListRow<T>[] _rows;
    private int _count;

    /// <summary>Creates an empty table.</summary>
    public VelaListTable() => _rows = [];

    /// <summary>Creates an empty table with room for some lists.</summary>
    /// <param name="capacity">How many lists fit before the table grows.</param>
    public VelaListTable(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _rows = capacity == 0 ? [] : new VelaListRow<T>[capacity];
    }

    /// <summary>Gets the number of lists.</summary>
    public int Count => _count;

    /// <summary>Gets the lists, for a loop that does not add any.</summary>
    public Span<VelaListRow<T>> Rows => new(_rows, 0, _count);

    /// <summary>Gets the lists and the places after them, which have no elements.</summary>
    internal VelaListRow<T>[] Storage
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _rows;
    }

    /// <summary>Adds an empty list.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append()
    {
        var rows = _rows;
        var count = _count;
        if ((uint)count < (uint)rows.Length)
        {
            _count = count + 1;
            rows[count] = new VelaListRow<T>([], 0);
        }
        else
        {
            AppendAndGrow([], 0);
        }
    }

    /// <summary>Adds the elements of a list that nobody else has.</summary>
    /// <param name="list">The list, which is not used afterwards.</param>
    public void Append(VelaVector<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (_count < _rows.Length)
        {
            _rows[_count++] = new VelaListRow<T>(list.Storage, list.Count);
        }
        else
        {
            AppendAndGrow(list.Storage, list.Count);
        }
    }

    /// <summary>Gets a list, which is only right until the table gets another one.</summary>
    /// <param name="index">The index of the list.</param>
    /// <param name="sourceLocation">The place in the program that a failure names.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref VelaListRow<T> Get(int index, string sourceLocation)
    {
        if ((uint)index >= (uint)_count)
        {
            VelaGuards.ThrowIndexOutOfRange(index, _count, sourceLocation);
        }

        return ref _rows[index];
    }

    /// <summary>Makes room for some lists.</summary>
    /// <param name="capacity">How many lists have to fit.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _rows.Length)
        {
            Array.Resize(ref _rows, capacity);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AppendAndGrow(T[] items, int count)
    {
        Array.Resize(ref _rows, _rows.Length == 0 ? 4 : Math.Max((int)Math.Min(_rows.Length * 2L, Array.MaxLength), checked(_count + 1)));
        _rows[_count++] = new VelaListRow<T>(items, count);
    }
}

/// <summary>A list inside a <see cref="VelaListTable{T}"/>. A copy of it would lose the changes, so generated code uses its place.</summary>
/// <typeparam name="T">The type of the elements.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
[SuppressMessage("Performance", "CA1815", Justification = "Nothing compares the places of a table.")]
public struct VelaListRow<T>
{
    private T[] _items;
    private int _count;

    // Changes with the elements, so that a loop over the list notices that somebody modified it.
    private int _version;

    internal VelaListRow(T[] items, int count)
    {
        _items = items;
        _count = count;
    }

    /// <summary>Gets the number of elements.</summary>
    public readonly int Count => _count;

    internal readonly T[] Storage
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _items;
    }

    internal readonly int Version => _version;

    /// <summary>Adds an element to the end.</summary>
    /// <param name="value">The element.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(T value)
    {
        var items = _items;
        var count = _count;
        _version++;
        if ((uint)count < (uint)items.Length)
        {
            _count = count + 1;
            items[count] = value;
        }
        else
        {
            _items = VelaVector<T>.Larger(items, count);
            _items[count] = value;
            _count = count + 1;
        }
    }

    /// <summary>Removes and returns the last element when there is one.</summary>
    /// <returns>An option with the element, or an empty one.</returns>
    public Option<T> Pop()
    {
        if (_count == 0)
        {
            return Option.None<T>();
        }

        var last = _count - 1;
        var value = _items[last];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items[last] = default!;
        }

        _count = last;
        _version++;
        return Option.Some(value);
    }

    /// <summary>Removes the elements and keeps the memory.</summary>
    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(_items, 0, _count);
        }

        _count = 0;
        _version++;
    }

    /// <summary>Returns a list of its own with the same elements.</summary>
    public readonly VelaVector<T> Copy() => new(_items.AsSpan(0, _count).ToArray(), _count);

    /// <summary>Returns the elements for a loop, which fails when somebody changes the list.</summary>
    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VelaListRowElements<T> Each() => new(ref this);
}

/// <summary>Goes over the elements of a list that is inside a table.</summary>
/// <typeparam name="T">The type of the elements.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct VelaListRowElements<T>
{
    private readonly ref VelaListRow<T> _row;
    private readonly int _version;
    private int _index;
    private T? _current;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal VelaListRowElements(ref VelaListRow<T> row)
    {
        _row = ref row;
        _version = row.Version;
    }

    /// <summary>Gets the current element.</summary>
    public readonly T Current => _current!;

    /// <summary>Returns the same value, which a loop uses directly.</summary>
    public readonly VelaListRowElements<T> GetEnumerator() => this;

    /// <summary>Advances to the next element.</summary>
    /// <returns><see langword="true"/> while elements remain.</returns>
    /// <exception cref="VelaConcurrencyException">The list changed during the loop.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MoveNext()
    {
        var items = _row.Storage;
        var index = _index;
        if (_version != _row.Version)
        {
            VelaVector<T>.ThrowChanged();
        }

        if ((uint)index >= (uint)_row.Count)
        {
            return false;
        }

        _current = items[index];
        _index = index + 1;
        return true;
    }
}
