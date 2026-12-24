using System.Globalization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The checks of the objects that a parallel loop shares, and the places where a struct changes.</summary>
public sealed class ParallelCheckTests
{
    private const string Line = "test:1";

    [Theory]
    [InlineData(2, 0, 1)]
    [InlineData(3, 0, 2)]
    [InlineData(100, 7, 93)]
    [InlineData(1024, 0, 1023)]
    [InlineData(50_000, 49_998, 49_999)]
    public void ARepeatedObjectIsFound(int count, int first, int second)
    {
        var items = Objects(count);
        Assert.Equal(Line, VelaParallel.Distinct(VelaParallel.All<object>(items), "rows", Line));

        items[second] = items[first];
        var error = Assert.Throws<VelaConcurrencyException>(() => VelaParallel.Distinct(VelaParallel.All<object>(items), "rows", Line));
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"The elements {first} and {second} of 'rows' are the same object."), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ElementsWithoutAnObjectAreNotTheSameOne() =>
        Assert.Equal(Line, VelaParallel.Distinct(VelaParallel.All<object>(new object[5]), "rows", Line));

    [Fact]
    public void OnlyTheObjectsOfTheRangeCount()
    {
        var items = Objects(10);
        items[7] = items[2];
        Assert.Equal(Line, VelaParallel.Distinct(Range(3, 10, 1).Within<object>(items), "rows", Line));
        Assert.Equal(Line, VelaParallel.Distinct(Range(9, 2, -1).Within<object>(items), "rows", Line));
        Assert.Equal(Line, VelaParallel.Distinct(Range(4, 4, 1).Within<object>(items), "rows", Line));

        // The loop fails later at the wrong index, and not in the check.
        Assert.Equal(Line, VelaParallel.Distinct(Range(-5, 3, 1).Within<object>(items), "rows", Line));
        Assert.Equal(Line, VelaParallel.Distinct(Range(20, 30, 1).Within<object>(items), "rows", Line));

        var error = Assert.Throws<VelaConcurrencyException>(() => VelaParallel.Distinct(Range(7, 1, -1).Within<object>(items), "rows", Line));
        Assert.Contains("The elements 2 and 7 of 'rows'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnObjectWithTwoNamesIsFound()
    {
        var items = Objects(3000);
        Assert.Equal(Line, VelaParallel.Outside(VelaParallel.All<object>(items), new object(), "rows", "row", Line));
        Assert.Equal(Line, VelaParallel.Outside(VelaParallel.One<object>(items, 4), items[5], "rows", "row", Line));
        Assert.Equal(Line, VelaParallel.Outside(VelaParallel.One<object>(items, -1), items[0], "rows", "row", Line));
        Assert.Equal(Line, VelaParallel.Outside(VelaParallel.One<object>(items, 3000), items[2999], "rows", "row", Line));

        var error = Assert.Throws<VelaConcurrencyException>(() => VelaParallel.Outside(Range(100, 3000, 1).Within<object>(items), items[2500], "rows", "row", Line));
        Assert.Contains("'row' and the element 2500 of 'rows' are the same object.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(20, 3, 17)]
    [InlineData(1024, 1023, 0)]
    [InlineData(50_000, 40_000, 40_000)]
    public void AnObjectOfTwoCollectionsIsFound(int count, int first, int second)
    {
        var (items, others) = (Objects(count), Objects(count));
        Assert.Equal(Line, VelaParallel.Apart(VelaParallel.All<object>(items), VelaParallel.All<object>(others), "rows", "more", Line));

        others[second] = items[first];
        var error = Assert.Throws<VelaConcurrencyException>(
            () => VelaParallel.Apart(VelaParallel.All<object>(items), VelaParallel.All<object>(others), "rows", "more", Line));
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"The element {first} of 'rows' and the element {second} of 'more' are the same object."), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoNamesOfOneObjectAreFound()
    {
        var item = new object();
        Assert.Equal(Line, VelaParallel.Different(item, new object(), "a", "b", Line));
        _ = Assert.Throws<VelaConcurrencyException>(() => VelaParallel.Different(item, item, "a", "b", Line));
    }

    [Fact]
    public void TheChecksOfASmallCollectionAllocateNothing()
    {
        var (items, others) = (Objects(1000), Objects(1000));
        Check();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Check();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Check()
        {
            _ = VelaParallel.Distinct(VelaParallel.All<object>(items), "rows", Line);
            _ = VelaParallel.Outside(VelaParallel.All<object>(items), others[0], "rows", "row", Line);
            _ = VelaParallel.Apart(VelaParallel.All<object>(items), VelaParallel.All<object>(others), "rows", "more", Line);
        }
    }

    [Fact]
    public void ASumOfDecimalsIsExact()
    {
        foreach (var count in new[] { 0, 1, 1023, 50_000 })
        {
            var expected = 0m;
            for (var index = 0; index < count; index++)
            {
                expected += index * 0.01m;
            }

            Assert.Equal(expected, VelaParallel.Sum<int, VelaIndexes, decimal, VelaFunction<int, decimal>>(Range(0, count, 1), new(static index => index * 0.01m), null, Line));
        }
    }

    [Fact]
    public void AStructChangesInItsPlace()
    {
        var list = new VelaVector<Pair>();
        list.Append(new Pair { Id = 1 });
        list.Append(new Pair { Id = 2 });
        list.At(1, Line).Id = 9;
        Assert.Equal(9, list.At(1, Line).Id);
        Assert.Equal(7, VelaElements.Put(7, ref list.At(0, Line).Id));
        Assert.Equal(7, list.At(0, Line).Id);

        var array = new VelaArray<Pair>(2);
        array.At(1, Line).Id = 4;
        Assert.Equal(4, array.At(1, Line).Id);

        foreach (var index in new[] { -1, 2, int.MaxValue, int.MinValue })
        {
            _ = Assert.ThrowsAny<VelaRuntimeException>(() => list.At(index, Line).Id = 1);
            _ = Assert.ThrowsAny<VelaRuntimeException>(() => array.At(index, Line).Id = 1);
        }
    }

    private static object[] Objects(int count) => [.. Enumerable.Range(0, count).Select(static _ => new object())];

    private static VelaIndexes Range(int start, int end, long step) => new(start, end, step, false, Line);

    private struct Pair
    {
        public int Id;
    }
}
