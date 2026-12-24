using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The operations that search, order and transform collections, compared with LINQ on many sizes.</summary>
public sealed class SequenceTests
{
    // Around the length of a run, where the merge starts and where the number of passes changes.
    private static readonly int[] Sizes = [0, 1, 2, 3, 15, 16, 17, 31, 32, 33, 48, 63, 64, 65, 200, 1000];

    private static readonly string[] Words = ["Zoe", "ana", "Ana", "ábaco", "", "a", "zoe"];

    private readonly Random _random = new(20261223);

    [Fact]
    public void SortOrdersEveryTypeThatHasAnOrder()
    {
        foreach (var size in Sizes)
        {
            CheckSort(size, () => _random.Next(-50, 50), Comparer<int>.Default);
            CheckSort(size, () => _random.NextInt64(), Comparer<long>.Default);
            CheckSort(size, () => _random.NextDouble() - 0.5, Comparer<double>.Default);
            CheckSort(size, () => (decimal)_random.Next(-900, 900) / 100, Comparer<decimal>.Default);
            CheckSort(size, () => _random.Next(2) == 0, Comparer<bool>.Default);
            CheckSort(size, () => new DateOnly(2026, 1, 1).AddDays(_random.Next(400)), Comparer<DateOnly>.Default);
            CheckSort(size, () => (DayOfWeek)_random.Next(7), Comparer<DayOfWeek>.Default);
            CheckSort(size, () => Words[_random.Next(Words.Length)], StringComparer.Ordinal);
        }
    }

    [Fact]
    public void SortByAndSortWithKeepTheOrderOfEqualElements()
    {
        foreach (var size in Sizes)
        {
            var rows = Enumerable.Range(0, size).Select(index => (Key: _random.Next(8), Name: "k" + _random.Next(5), Index: index)).ToArray();

            var byNumber = new VelaVector<(int Key, string Name, int Index)>(rows);
            var calls = 0;
            byNumber.SortBy(row =>
            {
                calls++;
                return row.Key;
            }, "test");
            Assert.Equal(rows.OrderBy(static row => row.Key), byNumber);
            Assert.Equal(size, calls);

            var byText = new VelaVector<(int Key, string Name, int Index)>(rows);
            byText.SortBy(static row => row.Name, "test");
            Assert.Equal(rows.OrderBy(static row => row.Name, StringComparer.Ordinal), byText);

            var compared = new VelaVector<(int Key, string Name, int Index)>(rows);
            compared.SortWith(static (left, right) => right.Key - left.Key, "test");
            Assert.Equal(rows.OrderByDescending(static row => row.Key), compared);
        }
    }

    [Fact]
    public void AFunctionThatComparesWithoutSenseStillEndsWithTheSameElements()
    {
        var values = new VelaVector<int>(Enumerable.Range(0, 500));
        values.SortWith((_, _) => _random.Next(-1, 2), "test");
        Assert.Equal(Enumerable.Range(0, 500), values.Order());
    }

    [Fact]
    public void AFailureOfTheFunctionLeavesTheListAsItWas()
    {
        var original = Enumerable.Range(0, 100).Reverse().ToArray();
        var values = new VelaVector<int>(original);

        Assert.Throws<VelaAssertionException>(() => values.SortWith((left, right) => left == 3 ? throw new VelaAssertionException("stop") : left - right, "test"));
        Assert.Throws<VelaAssertionException>(() => values.SortBy(value => value == 3 ? throw new VelaAssertionException("stop") : value, "test"));

        Assert.Equal(original, values);
    }

    [Fact]
    public void AFunctionCannotChangeTheListThatTheMethodReads()
    {
        foreach (var change in new Action<VelaVector<string>>[] { static list => list.Clear(), static list => list.Append("x"), static list => list.Sort(), static list => list[0] = "x" })
        {
            CheckChange("map", change, static (list, act) => list.Map(value => act(value).Length, "test"));
            CheckChange("filter", change, static (list, act) => list.Filter(value => act(value).Length > 9, "test"));
            CheckChange("any", change, static (list, act) => list.Any(value => act(value).Length > 9, "test"));
            CheckChange("all", change, static (list, act) => list.All(value => act(value).Length == 1, "test"));
            CheckChange("sort_by", change, static (list, act) => list.SortBy(value => act(value).Length, "test"));
            CheckChange("sort_with", change, static (list, act) => list.SortWith((left, right) => act(left).Length - right.Length, "test"));
        }
    }

    [Fact]
    public void AFunctionCanReserveRoomInTheListThatTheMethodSorts()
    {
        var values = new VelaVector<int>(Enumerable.Range(0, 100).Reverse());
        values.SortBy(value =>
        {
            values.Reserve(values.Capacity + 1);
            return value;
        }, "test");

        Assert.Equal(Enumerable.Range(0, 100), values);
    }

    [Fact]
    public void ALoopNoticesEveryOperationThatChangesTheList()
    {
        foreach (var change in new Action<VelaVector<int>>[]
        {
            static list => list.Sort(),
            static list => list.Reverse(),
            static list => list.SortBy(static value => value, "test"),
            static list => list.SortWith(static (left, right) => left - right, "test"),
            static list => list.AppendAll(new VelaVector<int>([4])),
            static list => list.AppendAll(new VelaArray<int>([4]), "test")
        })
        {
            Assert.Throws<VelaConcurrencyException>(() =>
            {
                var list = new VelaVector<int>([3, 1, 2]);
                foreach (var _ in list)
                {
                    change(list);
                }
            });
        }
    }

    [Fact]
    public void SearchesFindTheFirstEqualElement()
    {
        var values = new VelaVector<int>([1, 3, 3, 3, 7, 9]);

        Assert.Equal(1, values.BinarySearch(3).Value);
        Assert.Equal(1, values.IndexOf(3).Value);
        Assert.Equal((0, 5), (values.BinarySearch(1).Value, values.BinarySearch(9).Value));
        Assert.All([0, 2, 8, 10], value => Assert.False(values.BinarySearch(value).HasValue || values.Contains(value) || values.IndexOf(value).HasValue));
        Assert.False(new VelaVector<int>().BinarySearch(1).HasValue);

        // The room after the last element is not part of the list.
        Assert.False(new VelaVector<int>(8).Contains(0));
        Assert.Equal(1, new VelaVector<string>(["Zoe", "ana"]).BinarySearch("ana").Value);
    }

    [Fact]
    public void SliceCopiesAndFailsOutsideTheList()
    {
        var values = new VelaVector<int>([1, 2, 3]);

        var slice = values.Slice(1, 2, "test");
        slice[0] = 9;
        Assert.Equal([9, 3], slice);
        Assert.Equal([1, 2, 3], values);
        Assert.Empty(values.Slice(3, 0, "test"));

        foreach (var (start, count, wrong) in new[] { (-1, 1, -1), (4, 0, 4), (0, 4, 3), (2, 2, 3), (0, -1, -1), (1, int.MaxValue, int.MaxValue), (int.MaxValue, int.MaxValue, int.MaxValue) })
        {
            var failure = Assert.Throws<VelaIndexOutOfRangeException>(() => values.Slice(start, count, "test:1:1"));
            Assert.Equal((wrong, 3, "test:1:1"), (failure.Index, failure.Length, failure.SourceLocation));
        }
    }

    [Fact]
    public void AppendAllAcceptsTheSameListAndArrays()
    {
        var values = new VelaVector<int>([1, 2, 3]);
        values.AppendAll(values);
        values.AppendAll(values);
        values.AppendAll(new VelaArray<int>([7, 8]), "test");
        values.AppendAll(new VelaVector<int>());

        Assert.Equal([1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 7, 8], values);
        Assert.Throws<VelaNullReferenceException>(() => new VelaVector<string>().AppendAll(new VelaArray<string>(2), "test"));
    }

    [Fact]
    public void SumFailsOnlyWhenTheResultDoesNotFit()
    {
        foreach (var size in Sizes)
        {
            var numbers = Enumerable.Range(0, size).Select(_ => _random.Next(-1000, 1000)).ToArray();
            Assert.Equal(numbers.Sum(), new VelaVector<int>(numbers).Sum("test"));
            Assert.Equal(numbers.Sum(), new VelaVector<long>(numbers.Select(static value => (long)value)).Sum("test"));
            Assert.Equal(numbers.Sum(), new VelaVector<double>(numbers.Select(static value => (double)value)).Sum("test"));
            Assert.Equal(numbers.Sum(), new VelaVector<float>(numbers.Select(static value => (float)value)).Sum("test"));
            Assert.Equal(numbers.Sum(), new VelaVector<decimal>(numbers.Select(static value => (decimal)value)).Sum("test"));
        }

        // The partial sums pass the limit of the type, but the result does not.
        Assert.Equal(int.MaxValue, new VelaVector<int>([int.MaxValue, 1, 1, -2]).Sum("test"));
        Assert.Equal(long.MaxValue, new VelaVector<long>([long.MaxValue, 1, 1, 1, long.MaxValue, -1, -1, -1, -long.MaxValue]).Sum("test"));
        Assert.Equal(uint.MaxValue, new VelaVector<uint>([uint.MaxValue - 5, 5]).Sum("test"));

        CheckOverflow<int>([int.MaxValue, 1]);
        CheckOverflow<int>([int.MinValue, -1]);
        CheckOverflow<uint>([uint.MaxValue, 1]);
        CheckOverflow<long>([long.MaxValue, 1]);
        CheckOverflow<float>([float.MaxValue, float.MaxValue]);
        CheckOverflow<double>([double.MaxValue, double.MaxValue]);
        CheckOverflow<decimal>([decimal.MaxValue, 1]);
    }

    [Fact]
    public void ArraysKeepWhichElementsHaveAValue()
    {
        var slots = new VelaArray<(string Name, int Age)>(3);
        slots.Set(0, ("ana", 30), "test");
        slots.Reverse();
        Assert.Throws<VelaNullReferenceException>(() => slots.Get(0, "test"));
        Assert.Equal("ana", slots.Get(2, "test").Name);

        var copy = slots.Copy();
        copy.Fill(("eva", 20));
        Assert.Equal("eva", copy.Get(0, "test").Name);
        Assert.Throws<VelaNullReferenceException>(() => slots.Get(0, "test"));
        Assert.Throws<VelaNullReferenceException>(() => slots.Copy().Get(1, "test"));

        var names = new VelaArray<string>(2);
        names.Set(0, "b", "test");
        Assert.False(names.Contains("a"));
        Assert.Equal("test:1:1", Assert.Throws<VelaNullReferenceException>(() => names.Sort("test:1:1")).SourceLocation);
        names.Set(1, "a", "test");
        names.Sort("test");
        Assert.Equal(["a", "b"], names);
        Assert.Equal(1, names.IndexOf("b").Value);
        Assert.False(names.IndexOf("c").HasValue);
    }

    [Fact]
    public void MapsGiveTheirKeysAndValuesInTheOrderOfTheMap()
    {
        var hash = new VelaHashMap<string, int>();
        var sorted = new VelaSortedMap<string, int>();
        var ordered = new VelaOrderedMap<string, int>();
        foreach (var (key, value) in new[] { ("b", 2), ("a", 1), ("C", 3) })
        {
            hash.Set(key, value);
            sorted.Set(key, value);
            ordered.Set(key, value);
        }

        Assert.Equal(["C", "a", "b"], sorted.Keys());
        Assert.Equal([3, 1, 2], sorted.Values());
        Assert.Equal(["b", "a", "C"], ordered.Keys());
        Assert.Equal([2, 1, 3], ordered.Values());
        Assert.Equal(["C", "a", "b"], hash.Keys().Order(StringComparer.Ordinal));
        Assert.Equal(hash.Keys().Select(key => hash[key]), hash.Values());
        Assert.Equal((1, 9), (hash.GetOr("a", 9), hash.GetOr("z", 9)));
        Assert.Equal((1, 9), (sorted.GetOr("a", 9), sorted.GetOr("z", 9)));
        Assert.Equal((1, 9), (ordered.GetOr("a", 9), ordered.GetOr("z", 9)));

        // A map without entries that shares its storage does not write to it.
        Assert.Empty(VelaHashMap.ForInput<string, int>().Keys());
    }

    [Fact]
    public void SetsCombineWithoutChanging()
    {
        foreach (var (first, second) in new[] { (new[] { 1, 2, 3 }, new[] { 2, 3, 4, 5 }), ([1, 2, 3, 4], [4]), ([], [1]), ([1], []) })
        {
            var (left, right) = (SetOf(first), SetOf(second));
            Assert.Equal(first.Union(second).Order(), left.Union(right).Order());
            Assert.Equal(first.Intersect(second).Order(), left.Intersect(right).Order());
            Assert.Equal(first.Except(second).Order(), left.Except(right).Order());
            _ = left.Union(right).Add(99);
            Assert.Equal(first, left.Order());
            Assert.Equal(second, right.Order());
        }

        var same = SetOf([1, 2]);
        Assert.Equal((2, 2, 0), (same.Union(same).Count, same.Intersect(same).Count, same.Except(same).Count));
    }

    [Fact]
    public void ResultsAndOptionsGiveAnotherValue()
    {
        Assert.Equal(3, Result.Ok<int, string>(3).GetValueOrDefault(9));
        Assert.Equal(9, Result.Fail<int, string>("no").GetValueOrDefault(9));
        Assert.Equal(9, Option.None<int>().GetValueOrDefault(9));
    }

    [Fact]
    public void OperationsAllocateOnlyTheirResult()
    {
        var numbers = new VelaVector<int>(Enumerable.Range(0, 1000).Reverse());
        var words = new VelaVector<string>(Enumerable.Range(0, 1000).Select(static value => "w" + value));
        var map = new VelaHashMap<int, int>();
        map.Set(1, 1);
        Func<int, int> itself = static value => value;
        Func<int, bool> small = static value => value < 100;
        Func<int, int, int> compare = static (left, right) => left.CompareTo(right);

        CheckAllocation(0, numbers.Sort);
        CheckAllocation(0, numbers.Reverse);
        CheckAllocation(0, () => numbers.SortBy(itself, "test"));
        CheckAllocation(0, () => numbers.SortWith(compare, "test"));
        CheckAllocation(0, () => words.SortWith(static (left, right) => left.Length - right.Length, "test"));
        CheckAllocation(0, () => words.SortBy(static word => word, "test"));
        CheckAllocation(0, () => numbers.Sum("test"));
        CheckAllocation(0, () => numbers.BinarySearch(5));
        CheckAllocation(0, () => numbers.Any(small, "test") && numbers.All(small, "test"));
        CheckAllocation(0, () => words.Contains("w999"));
        CheckAllocation(0, () => map.GetOr(2, 0));

        // The list of 32 bytes and its array: 24 bytes, the elements, and the padding.
        CheckAllocation(32 + 24 + 4000, () => numbers.Map(itself, "test"));
        CheckAllocation(32 + 24 + 400, () => numbers.Filter(small, "test"));
        CheckAllocation(32 + 24 + 8, () => map.Keys());
    }

    private static VelaHashSet<int> SetOf(int[] values)
    {
        var set = new VelaHashSet<int>();
        foreach (var value in values)
        {
            _ = set.Add(value);
        }

        return set;
    }

    private static void CheckSort<T>(int size, Func<T> next, IComparer<T> comparer)
    {
        var values = Enumerable.Range(0, size).Select(_ => next()).ToArray();
        var expected = values.Order(comparer).ToArray();

        // The room after the last element does not take part.
        var list = new VelaVector<T>(size + 3);
        list.AppendAll(new VelaVector<T>(values));
        list.Sort();
        Assert.Equal(expected, list);

        var array = new VelaArray<T>(values);
        array.Sort("test");
        Assert.Equal(expected, array);
    }

    private static void CheckChange(string operation, Action<VelaVector<string>> change, Action<VelaVector<string>, Func<string, string>> run)
    {
        var list = new VelaVector<string>(["c", "a", "b"]);
        var failure = Assert.Throws<VelaConcurrencyException>(() => run(list, value =>
        {
            change(list);
            return value;
        }));
        Assert.Equal($"The list changed while '{operation}' was reading it. (test)", failure.Message);
    }

    private static void CheckOverflow<T>(T[] values)
        where T : System.Numerics.INumber<T>
    {
        var failure = Assert.Throws<VelaOverflowException>(() => new VelaVector<T>(values).Sum("test:1:1"));
        Assert.Equal("Arithmetic overflow during 'sum'. (test:1:1)", failure.Message);
    }

    private static void CheckAllocation(long expected, Action action) => CheckAllocation(expected, () =>
    {
        action();
        return 0;
    });

    private static void CheckAllocation<T>(long expected, Func<T> function)
    {
        // The first calls fill the shared pool and prepare the code.
        _ = function();
        _ = function();

        // .NET empties the pool when the computer has little free memory, so one call can need a new array.
        var least = long.MaxValue;
        for (var attempt = 0; attempt < 5 && least > expected; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = function();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(expected, least);
    }
}
