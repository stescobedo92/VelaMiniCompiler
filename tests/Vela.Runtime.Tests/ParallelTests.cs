using System.Collections.Concurrent;
using System.Globalization;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The loops and the sorts on several cores, compared with the ones on one core.</summary>
public sealed class ParallelTests
{
    private const string Line = "test:1";

    // Around one iteration for each part, and around the lengths where a sort asks for other threads.
    private static readonly int[] Sizes = [0, 1, 2, 3, 100, 1023, 1024, 1025, 2049, 8191, 8192, 8193, 50_000, 300_001];

    private readonly Random _random = new(20261224);

    [Fact]
    public void EveryIterationRunsOnce()
    {
        foreach (var size in Sizes)
        {
            var calls = new int[size];
            VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(Range(0, size), new(index => Interlocked.Increment(ref calls[index])), null, Line);
            Assert.All(calls, static count => Assert.Equal(1, count));
        }
    }

    [Theory]
    [InlineData(5, -5, -1, false)]
    [InlineData(-7, 20, 3, true)]
    [InlineData(int.MaxValue - 3, int.MaxValue, 1, true)]
    [InlineData(int.MinValue, int.MaxValue, 1_000_003, true)]
    [InlineData(4, 4, 1, false)]
    public void ARangeHasTheValuesOfALoop(int start, int end, int step, bool isInclusive)
    {
        var expected = new List<int>();
        for (long value = start; step > 0 ? (isInclusive ? value <= end : value < end) : (isInclusive ? value >= end : value > end); value += step)
        {
            expected.Add((int)value);
        }

        var values = VelaParallel.Map<int, VelaIndexes, int, VelaFunction<int, int>>(new(start, end, step, isInclusive, Line), new(static value => value), null, Line);
        Assert.Equal(expected, values);
    }

    [Fact]
    public void AStepOfZeroFails() => Assert.Throws<VelaArithmeticException>(static () => new VelaIndexes(0, 5, 0, false, Line));

    [Fact]
    public void SumsAreExact()
    {
        foreach (var size in Sizes)
        {
            Assert.Equal(size, Sum(size, static _ => 1));
            Assert.Equal((long)size * (size - 1) / 2 * 1_000_003, Sum(size, static index => index * 1_000_003L));
        }

        // The total fits although a sum in order passes the limit before the end.
        Assert.Equal(0, Sum(20_000, static index => index < 10_000 ? int.MaxValue : -int.MaxValue));
        Assert.Equal(0L, Sum(20_000, static index => index < 10_000 ? long.MaxValue : -long.MaxValue));
    }

    [Fact]
    public void ATotalThatDoesNotFitFails()
    {
        Assert.Contains(Line, Assert.Throws<VelaOverflowException>(static () => Sum(3, static _ => int.MaxValue)).Message, StringComparison.Ordinal);
        Assert.Throws<VelaOverflowException>(static () => Sum(3000, static _ => long.MaxValue));
        Assert.Throws<VelaOverflowException>(static () => Sum(3000, static _ => double.MaxValue));
    }

    [Fact]
    public void ASumOfRealNumbersHasTheSameBitsEveryTime()
    {
        var numbers = Enumerable.Range(0, 200_000).Select(_ => (_random.NextDouble() - 0.5) * Math.Pow(10, _random.Next(-12, 12))).ToArray();
        var first = BitConverter.DoubleToInt64Bits(Sum(numbers.Length, index => numbers[index]));
        for (var round = 0; round < 50; round++)
        {
            Assert.Equal(first, BitConverter.DoubleToInt64Bits(Sum(numbers.Length, index => numbers[index])));
        }
    }

    [Fact]
    public void ResultsAreJoinedInOrder()
    {
        foreach (var size in Sizes.Where(static size => size <= 8193))
        {
            var text = VelaParallel.Reduce<int, VelaIndexes, string, VelaFunction<int, string>, VelaFunction<string, string, string>>(
                Range(0, size), ">", new(static index => index.ToString(CultureInfo.InvariantCulture) + ","), new(static (left, right) => left + right), null, Line);
            Assert.Equal(">" + string.Concat(Enumerable.Range(0, size).Select(static index => index.ToString(CultureInfo.InvariantCulture) + ",")), text);
        }
    }

    [Fact]
    public void TheFirstIterationThatFailsGivesTheFailure()
    {
        for (var round = 0; round < 300; round++)
        {
            var failing = Enumerable.Range(0, 5).Select(_ => _random.Next(50_000)).ToHashSet();
            var ran = new ConcurrentDictionary<int, bool>();
            var error = Assert.Throws<VelaFormatException>(() => VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(
                Range(0, 50_000),
                new(index =>
                {
                    ran[index] = true;
                    if (failing.Contains(index))
                    {
                        throw new VelaFormatException(index.ToString(CultureInfo.InvariantCulture));
                    }
                }),
                null,
                Line));
            Assert.Equal(failing.Min().ToString(CultureInfo.InvariantCulture), error.Message);
            Assert.All(Enumerable.Range(0, failing.Min()), index => Assert.True(ran.ContainsKey(index)));
        }
    }

    [Fact]
    public void CancellationStopsTheLoop()
    {
        using var cancellation = VelaCancellation.Create();
        var calls = 0;
        Assert.Throws<VelaCancellationException>(() => VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(
            Range(0, 1_000_000),
            new(_ =>
            {
                if (Interlocked.Increment(ref calls) == 5000)
                {
                    cancellation.Cancel();
                }
            }),
            cancellation,
            Line));
        Assert.InRange(calls, 5000, 999_999);
        Assert.Throws<VelaCancellationException>(() => VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(Range(0, 0), new(static _ => { }), cancellation, Line));
    }

    [Fact]
    public async Task LoopsInsideLoopsEndWhenEveryThreadIsBusy()
    {
        // More loops at once than threads, and each one has others inside.
        var tasks = Enumerable.Range(0, 4 * Environment.ProcessorCount).Select(static _ => Task.Run(static () =>
            Sum(200, static outer => Sum(300, inner => (long)outer * inner)))).ToArray();
        var totals = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.All(totals, static total => Assert.Equal(199L * 200 / 2 * (299L * 300 / 2), total));
    }

    [Fact]
    public void ALongFirstIterationDoesNotStopTheOtherOnes()
    {
        if (Environment.ProcessorCount < 2)
        {
            return;
        }

        using var last = new ManualResetEventSlim();
        VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(
            Range(0, 2),
            new(index =>
            {
                if (index == 1)
                {
                    last.Set();
                }
                else
                {
                    Assert.True(last.Wait(TimeSpan.FromSeconds(30)));
                }
            }),
            null,
            Line);
    }

    [Fact]
    public void ElementsNextToEachOtherKeepTheirValue()
    {
        for (var round = 0; round < 50; round++)
        {
            var array = new VelaArray<(string, int)>(5000);
            VelaParallel.ForEach<int, VelaIndexes, VelaAction<int>>(Range(0, 5000), new(index => array.Set(index, ("x", index), Line)), null, Line);
            Assert.All(Enumerable.Range(0, 5000), index => Assert.Equal(("x", index), array.Get(index, Line)));
        }
    }

    [Fact]
    public void AnArrayWithoutAValueFails() => Assert.ThrowsAny<VelaRuntimeException>(static () => new VelaElementsOf<string>(new VelaArray<string>(3), Line));

    [Fact]
    public void SortsGiveTheResultOfOneCore()
    {
        foreach (var size in Sizes)
        {
            foreach (var different in new[] { 1, 7, 1000, int.MaxValue })
            {
                var rows = Enumerable.Range(0, size).Select(index => new Row(_random.Next(different) - (different / 2), index)).ToArray();
                var expected = rows.OrderBy(static row => row.Key).ToArray();
                CheckRows(expected, rows, static list => VelaParallel.SortWith<Row, VelaFunction<Row, Row, int>>(list, new(static (left, right) => left.Key.CompareTo(right.Key)), Line));
                CheckRows(expected, rows, static list => VelaParallel.SortWith<Row, VelaFunction<Row, Row, int>, Keys>(list, new(static (left, right) => left.Key.CompareTo(right.Key)), Line));
                CheckRows(expected, rows, static list => VelaParallel.SortBy<Row, int, VelaFunction<Row, int>>(list, new(static row => row.Key), Line));
                CheckRows(expected, rows, static list => VelaParallel.SortBy<Row, double, VelaFunction<Row, double>>(list, new(static row => row.Key / 3d), Line));
                CheckRows(
                    [.. rows.OrderBy(static row => row.Key.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal)],
                    rows,
                    static list => VelaParallel.SortBy<Row, string, VelaFunction<Row, string>>(list, new(static row => row.Key.ToString(CultureInfo.InvariantCulture)), Line));

                CheckValues(rows.Select(static row => row.Key));
                CheckValues(rows.Select(static row => (long)row.Key * row.Key * (row.Key < 0 ? -1 : 1)));
                CheckValues(rows.Select(static row => row.Key / 7d));
                CheckValues(rows.Select(static row => (byte)row.Key));
                var texts = rows.Select(static row => row.Key.ToString(CultureInfo.InvariantCulture)).ToArray();
                var list = new VelaVector<string>(texts);
                VelaParallel.Sort(list, Line);
                Assert.Equal(texts.Order(StringComparer.Ordinal), list);
            }
        }
    }

    [Fact]
    public void NumbersFarFromTheOtherOnesDoNotChangeTheOrder()
    {
        // Almost all the numbers go to one group, once or several times.
        foreach (var size in new[] { 32_767, 32_768, 200_000, 900_001 })
        {
            foreach (var spread in new Func<int, long>[]
            {
                index => index % 1000 == 0 ? long.MaxValue - index : _random.Next(5000),
                index => 1L << _random.Next(63),
                index => (index % 3 == 0 ? -1 : 1) * (_random.NextInt64(1L << 40) >> _random.Next(40)),
                index => size - index,
                index => index == size / 2 ? long.MinValue + 1 : index,
                index => _random.Next(2) * (long.MaxValue / 2)
            })
            {
                var numbers = Enumerable.Range(0, size).Select(spread).ToArray();
                CheckValues(numbers);
                CheckValues(numbers.Select(static number => (int)number));
                CheckValues(numbers.Select(static number => number / 3d));
                var rows = numbers.Select(static (number, index) => new Row((int)(number >> 20), index)).ToArray();
                var expected = rows.OrderBy(static row => row.Key).ToArray();
                CheckRows(expected, rows, static list => VelaParallel.SortBy<Row, int, VelaFunction<Row, int>>(list, new(static row => row.Key), Line));
                CheckRows(expected, rows, static list => VelaParallel.SortBy<Row, long, VelaFunction<Row, long>>(list, new(static row => row.Key * 3L), Line));
                CheckRows(expected, rows, static list => VelaParallel.SortWith<Row, VelaFunction<Row, Row, int>, Keys>(list, new(static (left, right) => left.Key.CompareTo(right.Key)), Line));
            }
        }
    }

    [Fact]
    public void ASortWithAFunctionThatFailsChangesNothing()
    {
        var rows = Enumerable.Range(0, 40_000).Select(index => new Row(_random.Next(), index)).ToArray();
        var list = new VelaVector<Row>(rows);
        Assert.Throws<VelaFormatException>(() => VelaParallel.SortWith<Row, VelaFunction<Row, Row, int>>(
            list, new(static (left, right) => left.Id == 20_000 ? throw new VelaFormatException("no") : left.Key.CompareTo(right.Key)), Line));
        Assert.Equal(rows, list);
    }

    [Fact]
    public void AFunctionThatContradictsItselfLosesNoElement()
    {
        foreach (var size in new[] { 9000, 50_000, 140_000 })
        {
            var rows = Enumerable.Range(0, size).Select(index => new Row(_random.Next(100), index)).ToArray();
            foreach (var compare in new Func<Row, Row, int>[] { static (_, _) => -1, static (_, _) => 1, static (left, right) => ((left.Id * 31) ^ (right.Id * 17)) % 3 - 1 })
            {
                var list = new VelaVector<Row>(rows);
                VelaParallel.SortWith<Row, VelaFunction<Row, Row, int>>(list, new(compare), Line);
                Assert.Equal(rows, list.OrderBy(static row => row.Id));
            }
        }
    }

    private static VelaIndexes Range(int start, int end) => new(start, end, 1, false, Line);

    private static TNumber Sum<TNumber>(int count, Func<int, TNumber> function)
        where TNumber : struct, System.Numerics.INumber<TNumber> =>
        VelaParallel.Sum<int, VelaIndexes, TNumber, VelaFunction<int, TNumber>>(Range(0, count), new(function), null, Line);

    private static void CheckRows(Row[] expected, Row[] rows, Action<VelaVector<Row>> sort)
    {
        var list = new VelaVector<Row>(rows);
        sort(list);
        Assert.Equal(expected, list);
    }

    private static void CheckValues<T>(IEnumerable<T> values)
    {
        var items = values.ToArray();
        var list = new VelaVector<T>(items);
        VelaParallel.Sort(list, Line);
        Assert.Equal(items.Order(), list);
        var array = new VelaArray<T>(items);
        VelaParallel.Sort(array, Line);
        Assert.Equal(items.Order(), array);
    }

    private sealed record Row(int Key, int Id);

    private readonly struct Keys : IVelaKeys<Row>
    {
        public static int Count => 1;

        public static int Subtracted => 0;

        public long ReadKey(Row item, int key) => VelaKeys.Of(item.Key);
    }
}
