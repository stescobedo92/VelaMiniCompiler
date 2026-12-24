using System.Collections;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Provides fixed-size contiguous storage for generated Vela programs.</summary>
/// <typeparam name="T">The element type.</typeparam>
public sealed class VelaArray<T> : IEnumerable<T>
{
    private readonly T[] _items;
    // A Bool for each element and not a bit, because two threads can write elements that are next to each other.
    private readonly bool[]? _initialized;

    /// <summary>Creates an array with exactly <paramref name="length"/> elements.</summary>
    public VelaArray(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        _items = new T[length];
        // References can be checked directly. A struct can hide null fields in its default value, and a record of numbers
        // looks like one that the program created.
        if (typeof(T).IsValueType && !typeof(T).IsPrimitive && VelaElementValues<T>.AreNeeded)
        {
            _initialized = new bool[length];
        }
    }

    /// <summary>Creates an array by copying the supplied items.</summary>
    public VelaArray(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items.ToArray();
    }

    private VelaArray(T[] items, bool[]? initialized)
    {
        _items = items;
        _initialized = initialized;
    }

    /// <summary>Creates an array that keeps the elements, which nobody else may use afterwards and which all have a value.</summary>
    internal static VelaArray<T> Keep(T[] items) => new(items, null);

    // The compiler of .NET knows the answer for numbers and references, and otherwise it is the read of one field.
    private bool ChecksValues
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => RuntimeHelpers.IsReferenceOrContainsReferences<T>() || (!typeof(T).IsPrimitive && _initialized is not null);
    }

    /// <summary>Gets the fixed array length.</summary>
    public int Length => _items.Length;

    /// <summary>Gets or sets an element, rejecting uninitialized reference-bearing values.</summary>
    public T this[int index]
    {
        get => ReadItem(index, null);
        set => WriteItem(index, value);
    }

    /// <summary>Gets an element and attaches the originating Vela source location on failure.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Get(int index, string sourceLocation)
    {
        var items = _items;
        if ((uint)index >= (uint)items.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, items.Length, sourceLocation);
        }

        return ChecksValues ? ReadItem(index, sourceLocation) : items[index];
    }

    /// <summary>Gets the place of an element, where a struct can change.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T At(int index, string sourceLocation)
    {
        var items = _items;
        if ((uint)index >= (uint)items.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, items.Length, sourceLocation);
        }

        if (ChecksValues)
        {
            _ = ReadItem(index, sourceLocation);
        }

        return ref items[index];
    }

    /// <summary>Sets an element and attaches the originating Vela source location on failure.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, T value, string sourceLocation)
    {
        var items = _items;
        if ((uint)index >= (uint)items.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, items.Length, sourceLocation);
        }

        items[index] = value;
        if (ChecksValues)
        {
            MarkInitialized(index);
        }
    }

    /// <summary>
    /// Gets the storage for a loop that the compiler generated. The loop checks every index before it starts, and it is
    /// only generated for numbers, which need no initialization.
    /// </summary>
    public Span<T> Items
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _items;
    }

    /// <summary>
    /// Gets the elements for the generated code, which keeps them in a variable and checks every index. It only does so for
    /// numbers and Bool, which need no initialization.
    /// </summary>
    public T[] Storage
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _items;
    }

    /// <summary>Returns a defensive copy of the stored values.</summary>
    public T[] ToArray()
    {
        for (var index = 0; index < _items.Length; index++)
        {
            _ = ReadItem(index, null);
        }

        return (T[])_items.Clone();
    }

    /// <summary>Sorts the elements, which must all have a value.</summary>
    public void Sort(string sourceLocation)
    {
        RequireValues(sourceLocation);
        VelaSorting.Sort(_items.AsSpan());
    }

    /// <summary>Gives every element the same value.</summary>
    public void Fill(T value)
    {
        Array.Fill(_items, value);
        if (_initialized is not null)
        {
            Array.Fill(_initialized, true);
        }
    }

    /// <summary>Returns another array with the same elements.</summary>
    public VelaArray<T> Copy() => new((T[])_items.Clone(), (bool[]?)_initialized?.Clone());

    /// <summary>Reverses the order of the elements.</summary>
    public void Reverse()
    {
        Array.Reverse(_items);
        if (_initialized is not null)
        {
            Array.Reverse(_initialized);
        }
    }

    /// <summary>Returns whether an element is equal to the value. An element without a value is never equal.</summary>
    public bool Contains(T value) => Find(value) >= 0;

    /// <summary>Returns the position of the first element that is equal to the value.</summary>
    public Option<int> IndexOf(T value) => Find(value) is >= 0 and var index ? Option.Some(index) : Option.None<int>();

    /// <summary>Fails at the first element without a value.</summary>
    internal void RequireValues(string sourceLocation)
    {
        for (var index = 0; ChecksValues && index < _items.Length; index++)
        {
            _ = ReadItem(index, sourceLocation);
        }
    }

    /// <summary>Returns an allocation-free enumerator; generated <c>for</c> loops bind to it directly.</summary>
    /// <returns>A value-type enumerator over the elements in index order.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private T ReadItem(int index, string? sourceLocation)
    {
        var value = _items[index];
        // Any is represented by object and may intentionally contain nil; its
        // typed unboxing operation performs the required runtime validation.
        if ((value is null && typeof(T) != typeof(object)) || (_initialized is not null && !_initialized[index]))
        {
            throw new VelaNullReferenceException(sourceLocation);
        }

        return value;
    }

    private int Find(T value)
    {
        var index = Array.IndexOf(_items, value);
        while (index >= 0 && _initialized is not null && !_initialized[index])
        {
            index = Array.IndexOf(_items, value, index + 1);
        }

        return index;
    }

    private void WriteItem(int index, T value)
    {
        _items[index] = value;
        MarkInitialized(index);
    }

    private void MarkInitialized(int index)
    {
        if (_initialized is not null)
        {
            _initialized[index] = true;
        }
    }

    /// <summary>Enumerates the elements in index order without allocating an enumerator object.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly VelaArray<T> _array;
        private int _index;

        internal Enumerator(VelaArray<T> array)
        {
            _array = array;
            _index = -1;
        }

        /// <summary>Gets the current element.</summary>
        public readonly T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _array.ChecksValues ? _array.ReadItem(_index, null) : _array._items[_index];
        }

        readonly object? IEnumerator.Current => Current;

        /// <summary>Advances to the next element.</summary>
        /// <returns><see langword="true"/> while elements remain.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            var next = _index + 1;
            if ((uint)next >= (uint)_array._items.Length)
            {
                return false;
            }

            _index = next;
            return true;
        }

        void IEnumerator.Reset() => _index = -1;

        /// <summary>Releases the enumerator.</summary>
        public readonly void Dispose()
        {
        }
    }
}

/// <summary>Provides source-aware guards emitted by the Vela compiler.</summary>
public static class VelaGuards
{
    /// <summary>Returns a non-null reference or raises a Vela null-reference failure.</summary>
    public static T NotNull<T>(T? value, string sourceLocation)
        where T : class => value ?? throw new VelaNullReferenceException(sourceLocation);

    /// <summary>Verifies that an index identifies an element in a collection of the supplied length.</summary>
    public static void RequireIndex(int index, int length, string sourceLocation)
    {
        if ((uint)index >= (uint)length)
        {
            ThrowIndexOutOfRange(index, length, sourceLocation);
        }
    }

    // None of the functions that only throw forbids inlining. .NET never inlines them, but it has to look at them to learn
    // that they do not return. Otherwise each check keeps its failure, and what the failure uses, inside the loop.
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    internal static void ThrowIndexOutOfRange(int index, int length, string sourceLocation) =>
        throw new VelaIndexOutOfRangeException(index, length, sourceLocation);

    /// <summary>Raises a source-aware missing-key failure; formatting happens only on this cold path.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    internal static void ThrowKeyNotFound<TKey>(TKey key, string sourceLocation)
    {
        const int MaximumKeyLength = 64;
        var text = Convert.ToString(key, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        if (text.Length > MaximumKeyLength)
        {
            text = string.Concat(text.AsSpan(0, MaximumKeyLength), "...");
        }

        throw new VelaKeyNotFoundException(text, sourceLocation);
    }

    /// <summary>Returns an optional value or raises a Vela null-reference failure when it is empty.</summary>
    public static T RequireValue<T>(Option<T> value, string sourceLocation) => value.HasValue
        ? value.Value
        : throw new VelaNullReferenceException(sourceLocation);
}
