using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <content>The operations that search, order and transform a list.</content>
public sealed partial class VelaVector<T>
{
    /// <summary>Notes that somebody changed the elements, so that a loop over the list fails.</summary>
    internal void NoteChange() => _version++;

    /// <summary>Sorts the elements, whose type has an order.</summary>
    public void Sort()
    {
        _version++;
        VelaSorting.Sort(Items);
    }

    /// <summary>Sorts by a key, which it computes once for each element. Elements with equal keys keep their order.</summary>
    public void SortBy<TKey>(Func<T, TKey> key, string sourceLocation) => SortBy<TKey, VelaFunction<T, TKey>>(new(key), sourceLocation);

    /// <inheritdoc cref="SortBy{TKey}(Func{T, TKey}, string)"/>
    public void SortBy<TKey, TFunction>(TFunction key, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, TKey>
    {
        var count = _count;
        var version = _version;
        var items = Items;
        if (VelaSorting.IsNumber<TKey>() && VelaSorting.UsesNumbers(count))
        {
            SortByNumber<TKey, TFunction>(key, sourceLocation);
            return;
        }

        var entries = ArrayPool<VelaKeyedPosition<TKey>>.Shared.Rent(count);
        var scratch = VelaSorting.NeedsScratch(count) ? ArrayPool<VelaKeyedPosition<TKey>>.Shared.Rent(count) : [];
        try
        {
            for (var index = 0; index < items.Length; index++)
            {
                entries[index] = new VelaKeyedPosition<TKey>(key.Invoke(items[index]), index);
                RequireUnchanged(version, "sort_by", sourceLocation);
            }

            var sorted = entries.AsSpan(0, count);
            VelaSorting.SortByKey(sorted, scratch.AsSpan(0, Math.Min(scratch.Length, count)));
            _version++;

            // The function can have moved the elements to a larger array, which does not count as a change.
            Arrange(Items, sorted);
        }
        finally
        {
            VelaSorting.Return(entries, count);
            if (scratch.Length > 0)
            {
                VelaSorting.Return(scratch, count);
            }
        }
    }

    private void SortByNumber<TKey, TFunction>(TFunction key, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, TKey>
    {
        var count = _count;
        var version = _version;
        var items = Items;
        var numbers = ArrayPool<ulong>.Shared.Rent(count);
        var scratch = ArrayPool<ulong>.Shared.Rent(count);
        try
        {
            for (var index = 0; index < items.Length; index++)
            {
                numbers[index] = VelaSorting.ToDigits(key.Invoke(items[index]));
                RequireUnchanged(version, "sort_by", sourceLocation);
            }

            _version++;
            VelaSorting.SortByNumbers(Items, numbers.AsSpan(0, count), scratch.AsSpan(0, count));
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(numbers);
            ArrayPool<ulong>.Shared.Return(scratch);
        }
    }

    /// <summary>
    /// Sorts with a function that returns a negative number, zero or a positive number. Equal elements keep their order,
    /// and the list does not change when the function fails.
    /// </summary>
    public void SortWith(Func<T, T, int> compare, string sourceLocation) => SortWith<VelaFunction<T, T, int>>(new(compare), sourceLocation);

    /// <inheritdoc cref="SortWith(Func{T, T, int}, string)"/>
    public void SortWith<TFunction>(TFunction compare, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, T, int>
    {
        var count = _count;
        var version = _version;
        if (VelaSorting.MovesPositions<T>(count))
        {
            SortPositions(compare, sourceLocation);
            return;
        }

        var sorted = ArrayPool<T>.Shared.Rent(count);
        var scratch = VelaSorting.NeedsScratch(count) ? ArrayPool<T>.Shared.Rent(count) : [];
        try
        {
            Items.CopyTo(sorted);
            VelaSorting.StableSort(sorted.AsSpan(0, count), scratch.AsSpan(0, Math.Min(scratch.Length, count)), compare);
            RequireUnchanged(version, "sort_with", sourceLocation);
            _version++;
            sorted.AsSpan(0, count).CopyTo(_array);
        }
        finally
        {
            VelaSorting.Return(sorted, count);
            if (scratch.Length > 0)
            {
                VelaSorting.Return(scratch, count);
            }
        }
    }

    /// <summary>
    /// Sorts with a function whose answers depend only on some numbers of the elements, which <typeparamref name="TKeys"/>
    /// reads. The result is the one of the function.
    /// </summary>
    public void SortWith<TFunction, TKeys>(TFunction compare, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, T, int>
        where TKeys : struct, IVelaKeys<T>
    {
        if (VelaSorting.UsesNumbers(_count) && VelaSorting.TrySortByKeys<T, TKeys>(Items))
        {
            _version++;
            return;
        }

        SortWith(compare, sourceLocation);
    }

    private void SortPositions<TFunction>(TFunction compare, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, T, int>
    {
        // The function can change the list, so the sort reads a copy.
        var count = _count;
        var version = _version;
        var items = ArrayPool<T>.Shared.Rent(count);
        var positions = ArrayPool<int>.Shared.Rent(count);
        try
        {
            Items.CopyTo(items);
            VelaSorting.StableSort<T, TFunction>(items.AsSpan(0, count), positions.AsSpan(0, count), compare);
            RequireUnchanged(version, "sort_with", sourceLocation);
            _version++;
            var target = Items;
            for (var index = 0; index < target.Length; index++)
            {
                target[index] = items[positions[index]];
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(positions);
            VelaSorting.Return(items, count);
        }
    }

    /// <summary>Reverses the order of the elements.</summary>
    public void Reverse()
    {
        _version++;
        Items.Reverse();
    }

    /// <summary>Returns whether an element is equal to the value.</summary>
    public bool Contains(T value) => Array.IndexOf(_array, value, 0, _count) >= 0;

    /// <summary>Returns the position of the first element that is equal to the value.</summary>
    public Option<int> IndexOf(T value) => Array.IndexOf(_array, value, 0, _count) is >= 0 and var index ? Option.Some(index) : Option.None<int>();

    /// <summary>Returns the position of the first element that is equal to the value, in a sorted list.</summary>
    public Option<int> BinarySearch(T value) => VelaSequences.BinarySearch(Items, value);

    /// <summary>Returns the first element when the list is not empty.</summary>
    public Option<T> First() => _count == 0 ? Option.None<T>() : Option.Some(_array[0]);

    /// <summary>Returns the last element when the list is not empty.</summary>
    public Option<T> Last() => _count == 0 ? Option.None<T>() : Option.Some(_array[_count - 1]);

    /// <summary>Returns a new list with <paramref name="count"/> elements from a position.</summary>
    public VelaVector<T> Slice(int start, int count, string sourceLocation)
    {
        if (start < 0 || count < 0 || start > _count - count)
        {
            // The first position that does not exist, or the count when it is negative.
            var wrong = start < 0 || start > _count ? start : count < 0 ? count : (int)Math.Min((long)start + count - 1, int.MaxValue);
            VelaGuards.ThrowIndexOutOfRange(wrong, _count, sourceLocation);
        }

        var slice = new VelaVector<T>(count) { _count = count };
        Array.Copy(_array, start, slice._array, 0, count);
        return slice;
    }

    /// <summary>Appends the elements of another list, which can be this one.</summary>
    public void AppendAll(VelaVector<T> values)
    {
        var count = values._count;
        MakeRoom(count);
        AppendAll(values._array, count);
    }

    /// <summary>Appends the elements of an array, which must all have a value.</summary>
    public void AppendAll(VelaArray<T> values, string sourceLocation)
    {
        values.RequireValues(sourceLocation);
        MakeRoom(values.Length);
        AppendAll(values.Storage, values.Length);
    }

    /// <summary>Returns a new list with the result of a function for each element.</summary>
    public VelaVector<TResult> Map<TResult>(Func<T, TResult> convert, string sourceLocation) =>
        Map<TResult, VelaFunction<T, TResult>>(new(convert), sourceLocation);

    /// <inheritdoc cref="Map{TResult}(Func{T, TResult}, string)"/>
    public VelaVector<TResult> Map<TResult, TFunction>(TFunction convert, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, TResult>
    {
        var version = _version;
        var items = Items;
        var results = items.Length == 0 ? [] : new TResult[items.Length];
        for (var index = 0; index < items.Length; index++)
        {
            results[index] = convert.Invoke(items[index]);
            RequireUnchanged(version, "map", sourceLocation);
        }

        return new VelaVector<TResult>(results, results.Length);
    }

    /// <summary>Returns a new list with the elements that a function accepts.</summary>
    public VelaVector<T> Filter(Func<T, bool> accept, string sourceLocation) => Filter<VelaFunction<T, bool>>(new(accept), sourceLocation);

    /// <inheritdoc cref="Filter(Func{T, bool}, string)"/>
    public VelaVector<T> Filter<TFunction>(TFunction accept, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, bool>
    {
        var version = _version;
        var items = Items;
        var accepted = ArrayPool<T>.Shared.Rent(items.Length);
        var count = 0;
        try
        {
            foreach (var item in items)
            {
                var isAccepted = accept.Invoke(item);
                RequireUnchanged(version, "filter", sourceLocation);
                if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                {
                    if (isAccepted)
                    {
                        accepted[count++] = item;
                    }
                }
                else
                {
                    // Always writing a plain value costs less than a branch that the processor cannot predict.
                    accepted[count] = item;
                    count += isAccepted ? 1 : 0;
                }
            }

            return new VelaVector<T>(accepted.AsSpan(0, count).ToArray(), count);
        }
        finally
        {
            VelaSorting.Return(accepted, count);
        }
    }

    /// <summary>Returns whether a function accepts an element. It stops at the first one.</summary>
    public bool Any(Func<T, bool> accept, string sourceLocation) => Any<VelaFunction<T, bool>>(new(accept), sourceLocation);

    /// <inheritdoc cref="Any(Func{T, bool}, string)"/>
    public bool Any<TFunction>(TFunction accept, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, bool> => Find(accept, true, "any", sourceLocation);

    /// <summary>Returns whether a function accepts every element. It stops at the first one that it rejects.</summary>
    public bool All(Func<T, bool> accept, string sourceLocation) => All<VelaFunction<T, bool>>(new(accept), sourceLocation);

    /// <inheritdoc cref="All(Func{T, bool}, string)"/>
    public bool All<TFunction>(TFunction accept, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, bool> => !Find(accept, false, "all", sourceLocation);

    private bool Find<TFunction>(TFunction accept, bool answer, string operation, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, bool>
    {
        var version = _version;
        foreach (var item in Items)
        {
            var isAccepted = accept.Invoke(item);
            RequireUnchanged(version, operation, sourceLocation);
            if (isAccepted == answer)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Moves each element to its place. Every cycle of positions needs room for only one element.</summary>
    private static void Arrange<TKey>(Span<T> items, Span<VelaKeyedPosition<TKey>> sorted)
    {
        for (var start = 0; start < sorted.Length; start++)
        {
            if (sorted[start].Position == start)
            {
                continue;
            }

            var first = items[start];
            var place = start;
            while (sorted[place].Position is var next && next != start)
            {
                items[place] = items[next];
                sorted[place].Position = place;
                place = next;
            }

            items[place] = first;
            sorted[place].Position = place;
        }
    }

    private void MakeRoom(int count)
    {
        if (count > _array.Length - _count)
        {
            var needed = (int)Math.Min((long)_count + count, int.MaxValue);
            Array.Resize(ref _array, Math.Max(needed, (int)Math.Min(_array.Length * 2L, Array.MaxLength)));
        }
    }

    private void AppendAll(T[] values, int count)
    {
        Array.Copy(values, 0, _array, _count, count);
        _count += count;
        _version++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RequireUnchanged(int version, string operation, string sourceLocation)
    {
        if (version != _version)
        {
            ThrowChanged(operation, sourceLocation);
        }
    }

    [DoesNotReturn]
    private static void ThrowChanged(string operation, string sourceLocation) =>
        throw new VelaConcurrencyException($"The list changed while '{operation}' was reading it.", sourceLocation);
}
