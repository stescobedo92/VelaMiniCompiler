using System.Globalization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The sorts of <see cref="VelaSorting"/> on lists of all shapes, compared with the stable sort of LINQ.</summary>
public sealed class SortingTests
{
    // Around the few elements of an insertion sort and the lengths where a sort by digits starts.
    private static readonly int[] Sizes = [0, 1, 2, 19, 20, 21, 40, 41, 127, 128, 255, 256, 257, 511, 512, 513, 1000, 5000];

    private readonly Random _random = new(20261223);

    private static readonly string[] ShapeNames = ["random", "few", "same", "sorted", "reversed", "nearly", "saw", "organ", "sorted then random"];

    public static TheoryData<string> Shapes => new(ShapeNames);

    [Theory]
    [MemberData(nameof(Shapes))]
    public void EveryShapeGivesTheOrderOfLinq(string shape)
    {
        foreach (var size in Sizes)
        {
            var rows = Numbers(shape, size).Select((key, index) => new Row(key, index)).ToArray();
            var expected = rows.OrderBy(static row => row.Key).ToArray();

            CheckRows(expected, rows, static list => list.SortWith(static (left, right) => left.Key.CompareTo(right.Key), "test"));
            CheckRows(expected, rows, static list => list.SortWith(default(ByKey), "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => row.Key, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => (uint)(row.Key + 100_000), "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => row.Key * 1_000_000_000_000L, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => row.Key / 1024f, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => row.Key * 1.0e-300, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => (decimal)row.Key, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => new DateOnly(2026, 1, 1).AddDays(row.Key), "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => VelaInstant.FromMicroseconds(row.Key * 1_000_000_007L).Value, "test"));
            CheckRows(expected, rows, static list => list.SortBy(static row => (row.Key + 100_000).ToString("D6", CultureInfo.InvariantCulture), "test"));
        }
    }

    [Fact]
    public void NumbersAtTheLimitsOfTheirTypeKeepTheirOrder()
    {
        CheckValues([int.MinValue, -1, 0, 1, int.MaxValue]);
        CheckValues([uint.MinValue, 1u, 255u, 256u, 0x7FFF_FFFFu, 0x8000_0000u, uint.MaxValue]);
        CheckValues([long.MinValue, int.MinValue, -1L, 0L, 1L, uint.MaxValue, long.MaxValue]);
        CheckValues([float.MinValue, -1f, -float.Epsilon, 0f, float.Epsilon, 1f, float.MaxValue]);
        CheckValues([double.MinValue, -1d, -double.Epsilon, 0d, double.Epsilon, 1d, double.MaxValue]);
        CheckValues([DateOnly.MinValue, new DateOnly(1970, 1, 1), new DateOnly(2026, 12, 23), DateOnly.MaxValue]);
        CheckValues([VelaInstant.FromUtc(DateTime.MinValue), VelaInstant.FromUtc(DateTime.UnixEpoch), VelaInstant.FromUtc(DateTime.MaxValue)]);
    }

    [Fact]
    public void ZeroAndMinusZeroAreTheSameKey()
    {
        var rows = Enumerable.Range(0, 2000).Select(static index => new Row(index % 3, index)).ToArray();
        var list = new VelaVector<Row>(rows);

        list.SortBy(static row => row.Key == 0 ? 0d : row.Key == 1 ? -0d : -1d, "test");

        Assert.Equal(rows.OrderBy(static row => row.Key == 2 ? 0 : 1), list);
    }

    [Fact]
    public void AFunctionWithContradictoryAnswersKeepsEveryElement()
    {
        Func<int, int, int>[] functions =
        [
            static (_, _) => -1,
            static (_, _) => 1,
            static (_, _) => 0,
            static (left, right) => left % 3 == right % 3 ? 0 : (left % 3) + 1 == right % 3 || (left % 3) - 2 == right % 3 ? -1 : 1,
            (_, _) => _random.Next(-1, 2),
            static (left, right) => left < right ? -1 : -(left & 1)
        ];
        foreach (var size in Sizes)
        {
            foreach (var function in functions)
            {
                var list = new VelaVector<int>(Enumerable.Range(0, size).Select(_ => _random.Next(1000)));
                var expected = list.Order().ToArray();
                list.SortWith(function, "test");
                Assert.Equal(expected, list.Order());

                // The positions of references are sorted, and not the references.
                var rows = new VelaVector<Reference>(expected.Select(static key => new Reference(key)));
                var every = rows.ToHashSet(ReferenceEqualityComparer.Instance);
                rows.SortWith((left, right) => function(left.Key, right.Key), "test");
                Assert.Equal(size, rows.Count);
                Assert.True(every.SetEquals(rows));
            }
        }
    }

    [Fact]
    public void AFailureAtAnyComparisonLeavesTheListAsItWas()
    {
        var original = Enumerable.Range(0, 600).Select(_ => _random.Next(100)).ToArray();
        for (var last = 0; last < 4500; last += 211)
        {
            var list = new VelaVector<int>(original);
            var left = last;
            Assert.Throws<VelaAssertionException>(() => list.SortWith((a, b) => left-- == 0 ? throw new VelaAssertionException("stop") : a - b, "test"));
            Assert.Equal(original, list);

            var references = original.Select(static key => new Reference(key)).ToArray();
            var rows = new VelaVector<Reference>(references);
            left = last;
            Assert.Throws<VelaAssertionException>(() => rows.SortWith((a, b) => left-- == 0 ? throw new VelaAssertionException("stop") : a.Key - b.Key, "test"));
            Assert.Equal(references, rows);
        }
    }

    [Fact]
    public void NoShapeNeedsTooManyComparisons()
    {
        const int Size = 1 << 15;
        foreach (var shape in ShapeNames)
        {
            long comparisons = 0;
            var numbers = Numbers(shape, Size).ToArray();
            var list = new VelaVector<int>(numbers);
            list.SortWith(
                (left, right) =>
                {
                    comparisons++;
                    return left.CompareTo(right);
                },
                "test");

            // 1.5 times the least that a list in any order needs.
            Assert.InRange(comparisons, Size - 1, Size * 15 * 3 / 2);

            var expected = comparisons;
            comparisons = 0;
            new VelaVector<Reference>(numbers.Select(static key => new Reference(key))).SortWith(
                (left, right) =>
                {
                    comparisons++;
                    return left.Key.CompareTo(right.Key);
                },
                "test");
            Assert.Equal(expected, comparisons);
        }
    }

    /// <summary>An element without the equality of a record, so a test sees whether it is the same object.</summary>
    private sealed class Reference(int key)
    {
        public int Key => key;
    }

    private static void CheckRows(Row[] expected, Row[] rows, Action<VelaVector<Row>> sort)
    {
        // The room after the last element does not take part.
        var list = new VelaVector<Row>(rows.Length + 3);
        list.AppendAll(new VelaVector<Row>(rows));
        sort(list);
        Assert.Equal(expected, list);
    }

    private void CheckValues<T>(T[] sorted)
    {
        var many = Enumerable.Range(0, 700).SelectMany(_ => sorted).ToArray();
        var expected = many.Order().ToArray();
        _random.Shuffle(many);

        var list = new VelaVector<T>(many);
        list.Sort();
        Assert.Equal(expected, list);

        _random.Shuffle(many);
        list = new VelaVector<T>(many);
        list.SortBy(static value => value, "test");
        Assert.Equal(expected, list);

        var array = new VelaArray<T>(many);
        array.Sort("test");
        Assert.Equal(expected, array);
    }

    private int[] Numbers(string shape, int size)
    {
        var numbers = Enumerable.Range(0, size);
        switch (shape)
        {
            case "random":
                return [.. numbers.Select(_ => _random.Next(-30_000, 30_000))];
            case "few":
                return [.. numbers.Select(_ => _random.Next(4))];
            case "same":
                return [.. numbers.Select(static _ => 7)];
            case "sorted":
                return [.. numbers];
            case "reversed":
                return [.. numbers.Reverse()];
            case "saw":
                return [.. numbers.Select(static number => number % 50)];
            case "organ":
                return [.. numbers.Select(number => Math.Min(number, size - number))];
            case "sorted then random":
                return [.. numbers.Select(number => number < size / 2 ? number : _random.Next(size))];
            default:
                var nearly = numbers.ToArray();
                for (var change = 0; change < size / 100; change++)
                {
                    nearly[_random.Next(size)] = _random.Next(size);
                }

                return nearly;
        }
    }

    private sealed record Row(int Key, int Index);

    private readonly struct ByKey : IVelaFunction<Row, Row, int>
    {
        public int Invoke(Row left, Row right) => left.Key - right.Key;
    }
}
