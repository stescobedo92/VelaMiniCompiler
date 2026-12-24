using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>What a loop on several cores goes through, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaItems<T>
{
    /// <summary>Gets the number of values.</summary>
    long Count { get; }

    /// <summary>Returns one of the values.</summary>
    T ValueAt(long index);
}

/// <summary>The numbers of a range, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaIndexes : IVelaItems<int>
{
    private readonly long _start;
    private readonly long _step;

    /// <summary>Creates a range with the meaning that it has in a loop.</summary>
    public VelaIndexes(int start, int end, long step, bool isInclusive, string sourceLocation)
    {
        _start = start;
        _step = step;
        Count = (long)VelaRange.Count(start, end, step, isInclusive, sourceLocation);
    }

    /// <inheritdoc/>
    public long Count { get; }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ValueAt(long index) => (int)(_start + (index * _step));
}

/// <summary>The elements of a list or of an array, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaElementsOf<T> : IVelaItems<T>
{
    private readonly T[] _items;

    /// <summary>Goes through the elements that the list has now.</summary>
    public VelaElementsOf(VelaVector<T> list)
    {
        _items = list.Storage;
        Count = list.Count;
    }

    /// <summary>Goes through the elements of an array, which must all have a value.</summary>
    public VelaElementsOf(VelaArray<T> array, string sourceLocation)
    {
        array.RequireValues(sourceLocation);
        _items = array.Storage;
        Count = array.Length;
    }

    /// <inheritdoc/>
    public long Count { get; }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T ValueAt(long index) => _items[index];
}

/// <summary>
/// Runs a function for many values on several cores, for generated code. The result and the failure do not depend on the
/// number of cores.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaParallel
{
    /// <summary>Returns the number of cores that the program can use.</summary>
    public static int Cores() => Environment.ProcessorCount;

    /// <summary>Returns the location of a loop that changes one array and uses another one, which must not be the same.</summary>
    public static string Different<T>(T changed, T used, string changedName, string usedName, string sourceLocation)
        where T : class => ReferenceEquals(changed, used)
            ? throw new VelaConcurrencyException($"'{changedName}' and '{usedName}' are the same collection. The loop changes its elements while other iterations read them.", sourceLocation)
            : sourceLocation;

    /// <summary>Calls the function with each value.</summary>
    public static void ForEach<T, TItems, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaAction<T> =>
        VelaParallelWork.Run(items.Count, new EachPart<T, TItems, TFunction>(items, function), cancellation, sourceLocation);

    /// <summary>Returns the results of the function, in the order of the values.</summary>
    public static TResult[] Map<T, TItems, TResult, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult>
    {
        if (items.Count > Array.MaxLength)
        {
            throw new VelaOverflowException("map", sourceLocation);
        }

        var results = new TResult[items.Count];
        VelaParallelWork.Run(items.Count, new MapPart<T, TItems, TResult, TFunction>(items, function, results), cancellation, sourceLocation);
        return results;
    }

    /// <summary>Returns the results of the function as an array.</summary>
    public static VelaArray<TResult> MapToArray<T, TItems, TResult, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult> =>
        VelaArray<TResult>.Keep(Map<T, TItems, TResult, TFunction>(items, function, cancellation, sourceLocation));

    /// <summary>Returns the results of the function as a list.</summary>
    public static VelaVector<TResult> MapToList<T, TItems, TResult, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult>
    {
        var results = Map<T, TItems, TResult, TFunction>(items, function, cancellation, sourceLocation);
        return new VelaVector<TResult>(results, results.Length);
    }

    /// <summary>Adds the results of the function. It fails only when the total does not fit in their type.</summary>
    public static TNumber Sum<T, TItems, TNumber, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TNumber : struct, INumber<TNumber>
        where TFunction : struct, IVelaFunction<T, TNumber>
    {
        if (typeof(TNumber) == typeof(int) || typeof(TNumber) == typeof(uint))
        {
            // No range is long enough to pass 64 bits.
            return Sum<T, TItems, TNumber, long, TFunction>(items, function, cancellation, sourceLocation);
        }

        if (typeof(TNumber) == typeof(decimal))
        {
            try
            {
                return Sum<T, TItems, TNumber, decimal, TFunction>(items, function, cancellation, sourceLocation);
            }
            catch (OverflowException error)
            {
                throw new VelaOverflowException("sum", sourceLocation, error);
            }
        }

        return typeof(TNumber) == typeof(long)
            ? Sum<T, TItems, TNumber, Int128, TFunction>(items, function, cancellation, sourceLocation)
            : Sum<T, TItems, TNumber, double, TFunction>(items, function, cancellation, sourceLocation);
    }

    /// <summary>Joins the results of the function with another one, for which the grouping must not matter.</summary>
    public static TResult Reduce<T, TItems, TResult, TFunction, TJoin>(
        TItems items, TResult seed, TFunction function, TJoin join, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult>
        where TJoin : struct, IVelaFunction<TResult, TResult, TResult>
    {
        var parts = new TResult[VelaParallelWork.PartsOf(items.Count)];
        VelaParallelWork.Run(items.Count, new ReducePart<T, TItems, TResult, TFunction, TJoin>(items, function, join, parts), cancellation, sourceLocation);
        var result = seed;
        foreach (var part in parts)
        {
            result = join.Invoke(result, part);
        }

        return result;
    }

    /// <summary>Sorts a list whose elements have an order.</summary>
    public static void Sort<T>(VelaVector<T> list, string sourceLocation)
    {
        VelaSorting.SortInParallel(list.Storage, list.Count, sourceLocation);
        list.NoteChange();
    }

    /// <summary>Sorts an array whose elements have an order.</summary>
    public static void Sort<T>(VelaArray<T> array, string sourceLocation)
    {
        array.RequireValues(sourceLocation);
        VelaSorting.SortInParallel(array.Storage, array.Length, sourceLocation);
    }

    /// <summary>Sorts by a key. Elements with equal keys keep their order.</summary>
    public static void SortBy<T, TKey, TFunction>(VelaVector<T> list, TFunction key, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, TKey>
    {
        VelaSorting.SortByInParallel<T, TKey, TFunction>(list.Storage, list.Count, key, sourceLocation);
        list.NoteChange();
    }

    /// <summary>Sorts with a function that compares. Equal elements keep their order, and a failure leaves the list as it was.</summary>
    public static void SortWith<T, TFunction>(VelaVector<T> list, TFunction compare, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, T, int>
    {
        VelaSorting.SortWithInParallel(list.Storage, list.Count, compare, sourceLocation);
        list.NoteChange();
    }

    /// <summary>Sorts with a function whose answers depend only on the numbers that <typeparamref name="TKeys"/> reads.</summary>
    public static void SortWith<T, TFunction, TKeys>(VelaVector<T> list, TFunction compare, string sourceLocation)
        where TFunction : struct, IVelaFunction<T, T, int>
        where TKeys : struct, IVelaKeys<T>
    {
        if (!VelaSorting.TrySortByKeysInParallel<T, TKeys>(list.Storage, list.Count, sourceLocation))
        {
            VelaSorting.SortWithInParallel(list.Storage, list.Count, compare, sourceLocation);
        }

        list.NoteChange();
    }

    private static TNumber Sum<T, TItems, TNumber, TSum, TFunction>(TItems items, TFunction function, VelaCancellation? cancellation, string sourceLocation)
        where TItems : struct, IVelaItems<T>
        where TNumber : struct, INumber<TNumber>
        where TSum : struct, INumber<TSum>
        where TFunction : struct, IVelaFunction<T, TNumber>
    {
        var parts = new TSum[VelaParallelWork.PartsOf(items.Count)];
        VelaParallelWork.Run(items.Count, new SumPart<T, TItems, TNumber, TSum, TFunction>(items, function, parts), cancellation, sourceLocation);
        var total = TSum.Zero;
        foreach (var part in parts)
        {
            total += part;
        }

        try
        {
            var result = typeof(TSum) == typeof(double) ? TNumber.CreateTruncating(total) : TNumber.CreateChecked(total);
            return TNumber.IsFinite(result) ? result : throw new VelaOverflowException("sum", sourceLocation);
        }
        catch (OverflowException error)
        {
            throw new VelaOverflowException("sum", sourceLocation, error);
        }
    }

    // Each loop uses a copy of the function in a local variable, which .NET keeps in registers.
    private readonly struct EachPart<T, TItems, TFunction>(TItems items, TFunction function) : IVelaPart
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaAction<T>
    {
        public void Run(int part, long start, long end)
        {
            var values = items;
            var called = function;
            for (var index = start; index < end; index++)
            {
                called.Invoke(values.ValueAt(index));
            }
        }
    }

    private readonly struct MapPart<T, TItems, TResult, TFunction>(TItems items, TFunction function, TResult[] results) : IVelaPart
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult>
    {
        public void Run(int part, long start, long end)
        {
            var values = items;
            var called = function;
            var target = results;
            for (var index = start; index < end; index++)
            {
                target[index] = called.Invoke(values.ValueAt(index));
            }
        }
    }

    private readonly struct SumPart<T, TItems, TNumber, TSum, TFunction>(TItems items, TFunction function, TSum[] parts) : IVelaPart
        where TItems : struct, IVelaItems<T>
        where TNumber : struct, INumberBase<TNumber>
        where TSum : struct, INumberBase<TSum>
        where TFunction : struct, IVelaFunction<T, TNumber>
    {
        public void Run(int part, long start, long end)
        {
            var values = items;
            var called = function;
            var total = TSum.Zero;
            for (var index = start; index < end; index++)
            {
                total += TSum.CreateTruncating(called.Invoke(values.ValueAt(index)));
            }

            parts[part] = total;
        }
    }

    private readonly struct ReducePart<T, TItems, TResult, TFunction, TJoin>(TItems items, TFunction function, TJoin join, TResult[] parts) : IVelaPart
        where TItems : struct, IVelaItems<T>
        where TFunction : struct, IVelaFunction<T, TResult>
        where TJoin : struct, IVelaFunction<TResult, TResult, TResult>
    {
        public void Run(int part, long start, long end)
        {
            var values = items;
            var called = function;
            var joined = join;
            var result = called.Invoke(values.ValueAt(start));
            for (var index = start + 1; index < end; index++)
            {
                result = joined.Invoke(result, called.Invoke(values.ValueAt(index)));
            }

            parts[part] = result;
        }
    }
}
