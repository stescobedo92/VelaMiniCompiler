using System.Collections;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Provides a contiguous, resizable sequence for generated Vela programs.
/// Indexing is O(1); appending and removing the last element are O(1) amortized.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710", Justification = "VelaVector is part of the generated program ABI.")]
public sealed partial class VelaVector<T> : ICollection<T>
{
    // The vector holds its array itself, without a List, so an empty one is a single small object.
    private T[] _array = [];
    private int _count;

    // Changes with the content, so that a loop over the vector notices that somebody modified it.
    private int _version;

    // ICollection lets the source-generated JSON reader populate Vela lists without reflection.
    bool ICollection<T>.IsReadOnly => false;
    void ICollection<T>.Add(T item) => Append(item);
    bool ICollection<T>.Contains(T item) => Array.IndexOf(_array, item, 0, _count) >= 0;
    void ICollection<T>.CopyTo(T[] array, int arrayIndex) => Array.Copy(_array, 0, array, arrayIndex, _count);

    bool ICollection<T>.Remove(T item)
    {
        var index = Array.IndexOf(_array, item, 0, _count);
        if (index < 0)
        {
            return false;
        }

        _ = Take(index);
        return true;
    }

    /// <summary>Initializes an empty vector with the runtime default capacity.</summary>
    public VelaVector()
    {
    }

    /// <summary>Initializes an empty vector with at least <paramref name="capacity"/> slots.</summary>
    /// <param name="capacity">The initial element capacity.</param>
    public VelaVector(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > 0)
        {
            _array = new T[capacity];
        }
    }

    /// <summary>Initializes a vector by copying <paramref name="items"/>.</summary>
    /// <param name="items">The source elements to copy.</param>
    public VelaVector(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _array = [.. items];
        _count = _array.Length;
    }

    /// <summary>Initializes a vector that keeps an array, which nobody else may use afterwards.</summary>
    internal VelaVector(T[] items, int count)
    {
        _array = items;
        _count = count;
    }

    /// <summary>Gets the number of elements currently stored in the vector.</summary>
    public int Count => _count;

    /// <summary>Gets the number of elements that fit before the next capacity expansion.</summary>
    public int Capacity => _array.Length;

    /// <summary>Gets or sets an element by its zero-based index.</summary>
    /// <param name="index">The zero-based element index.</param>
    /// <returns>The element at <paramref name="index"/>.</returns>
    public T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
            return _array[index];
        }

        set
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
            _array[index] = value;
            _version++;
        }
    }

    /// <summary>Gets an element and preserves the originating Vela source location on a bounds failure.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Get(int index, string sourceLocation)
    {
        if ((uint)index >= (uint)_count)
        {
            VelaGuards.ThrowIndexOutOfRange(index, _count, sourceLocation);
        }

        return _array[index];
    }

    /// <summary>Gets the place of an element, where a struct can change. It is only right until the vector grows.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T At(int index, string sourceLocation)
    {
        if ((uint)index >= (uint)_count)
        {
            VelaGuards.ThrowIndexOutOfRange(index, _count, sourceLocation);
        }

        return ref _array[index];
    }

    /// <summary>Sets an element and preserves the originating Vela source location on a bounds failure.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, T value, string sourceLocation)
    {
        if ((uint)index >= (uint)_count)
        {
            VelaGuards.ThrowIndexOutOfRange(index, _count, sourceLocation);
        }

        _array[index] = value;
        _version++;
    }

    // A field read costs less in a loop than creating a span. The elements after Count are not part of the list.
    internal T[] Storage
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _array;
    }

    /// <summary>Gets the elements for arithmetic that the compiler generated, which checks its indexes itself.</summary>
    public Span<T> Items
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(_array, 0, _count);
    }

    /// <summary>Appends <paramref name="value"/> to the end of the vector.</summary>
    /// <param name="value">The value to append.</param>
    public void Append(T value)
    {
        var items = _array;
        var count = _count;
        _version++;
        if ((uint)count < (uint)items.Length)
        {
            _count = count + 1;
            items[count] = value;
        }
        else
        {
            Grow();
            _array[_count++] = value;
        }
    }

    /// <summary>Does the same as <see cref="Append"/> without a call, also in a method with many variables.</summary>
    /// <remarks>If one of them called the other, .NET would also expand it in the functions that call themselves, whose frame would be larger.</remarks>
    /// <param name="value">The value to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendExpanded(T value)
    {
        var items = _array;
        var count = _count;
        _version++;
        if ((uint)count < (uint)items.Length)
        {
            _count = count + 1;
            items[count] = value;
        }
        else
        {
            Grow();
            _array[_count++] = value;
        }
    }

    /// <summary>Returns another vector with the same elements.</summary>
    public VelaVector<T> Copy()
    {
        var copy = new VelaVector<T>(_count);
        Array.Copy(_array, copy._array, _count);
        copy._count = _count;
        return copy;
    }

    /// <summary>Inserts <paramref name="value"/> before the element at <paramref name="index"/>, or at the end.</summary>
    public void Insert(int index, T value, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _count + 1, sourceLocation);
        if (_count == _array.Length)
        {
            Grow();
        }

        Array.Copy(_array, index, _array, index + 1, _count - index);
        _array[index] = value;
        _count++;
        _version++;
    }

    /// <summary>
    /// Removes and returns the element at <paramref name="index"/>. The elements after it move up. A program that uses a list as
    /// a stack removes the last one, which moves nothing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T RemoveAt(int index, string sourceLocation) =>
        index == _count - 1 && index >= 0 ? TakeLast() : TakeChecked(index, sourceLocation);

    /// <summary>Removes and returns the last element when the vector is not empty.</summary>
    /// <returns>An option containing the removed value, or an empty option.</returns>
    public Option<T> Pop() => _count == 0 ? Option.None<T>() : Option.Some(TakeLast());

    /// <summary>Does the same as <see cref="Pop"/> without a call, also in a method with many variables.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Option<T> PopExpanded() => _count == 0 ? Option.None<T>() : Option.Some(TakeLast());

    /// <summary>Ensures that the vector can store at least <paramref name="capacity"/> elements without growing.</summary>
    /// <param name="capacity">The requested minimum capacity.</param>
    public void Reserve(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        if (capacity > _array.Length)
        {
            Array.Resize(ref _array, capacity);
        }
    }

    /// <summary>Removes every element while retaining the allocated capacity.</summary>
    public void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(_array, 0, _count);
        }

        _count = 0;
        _version++;
    }

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the vector elements in index order.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Removes the last element of a vector that has one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private T TakeLast()
    {
        var items = _array;
        var last = _count - 1;
        var value = items[last];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            items[last] = default!;
        }

        _count = last;
        _version++;
        return value;
    }

    // Out of line, so that RemoveAt adds only the path of the last element to the loops that call it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private T TakeChecked(int index, string sourceLocation)
    {
        VelaGuards.RequireIndex(index, _count, sourceLocation);
        return Take(index);
    }

    /// <summary>Removes the element at a valid index and closes the gap.</summary>
    private T Take(int index)
    {
        var value = _array[index];
        Array.Copy(_array, index + 1, _array, index, --_count - index);
        _array[_count] = default!;
        _version++;
        return value;
    }

    // Out of line, so that Append stays small enough for the compiler to put it in the loops that call it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow()
    {
        _array = Larger(_array, _count);
    }

    /// <summary>Returns an array with the same elements and room for more than <paramref name="count"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static T[] Larger(T[] items, int count)
    {
        if (items.Length == 0)
        {
            // Four references and eight Ints take the same memory. Most small lists then never leave an array behind.
            return new T[Unsafe.SizeOf<T>() <= sizeof(int) ? 8 : 4];
        }

        Array.Resize(ref items, Math.Max((int)Math.Min(items.Length * 2L, Array.MaxLength), checked(count + 1)));
        return items;
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    internal static void ThrowChanged() => throw new VelaConcurrencyException("The list changed while a loop was reading it.");

    /// <summary>Enumerates the elements in index order without allocating an enumerator object.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly VelaVector<T> _vector;
        private readonly int _version;

        // The next element when they are small, and the current one when they are large.
        private int _index;

        // .NET keeps a small element in registers, so it is read once, here. It would copy a large one in memory, and the
        // loop copies it again. That one stays in the array.
        private T? _current;
        private T[] _items;

        internal Enumerator(VelaVector<T> vector)
        {
            _vector = vector;
            _version = vector._version;
            _index = IsSmall ? 0 : -1;
            _items = IsSmall ? null! : vector._array;
        }

        /// <summary>
        /// Gets the current element. Read it before the vector changes: a large element is read from the vector each time.
        /// </summary>
        public readonly T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => IsSmall ? _current! : _items[_index];
        }

        readonly object? IEnumerator.Current => Current;

        // .NET knows the answer when it compiles the loop, so only one of the two forms is left.
        private static bool IsSmall
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Unsafe.SizeOf<T>() <= 2 * sizeof(long);
        }

        /// <summary>Advances to the next element.</summary>
        /// <returns><see langword="true"/> while elements remain.</returns>
        /// <exception cref="VelaConcurrencyException">The vector changed during the enumeration.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            // Every step reads the array again. Reserving room replaces it, and is not a change of the vector.
            var vector = _vector;
            var items = vector._array;
            var index = IsSmall ? _index : _index + 1;
            if (_version != vector._version)
            {
                ThrowChanged();
            }

            if ((uint)index >= (uint)vector._count)
            {
                return false;
            }

            if (IsSmall)
            {
                _current = items[index];
                _index = index + 1;
            }
            else
            {
                _items = items;
                _index = index;
            }

            return true;
        }

        void IEnumerator.Reset() => throw new NotSupportedException();

        /// <summary>Releases the enumerator.</summary>
        public readonly void Dispose()
        {
        }
    }
}
