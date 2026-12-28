using System.Numerics;
using Xunit;

namespace Vela.Runtime.Tests;

/// <summary>The support of the loops that choose what several elements keep at the same time.</summary>
public sealed class VelaChoicesTests
{
    [Theory]
    [InlineData(8, true, false, long.MaxValue)]
    [InlineData(8, true, true, long.MaxValue)]
    [InlineData(-8, true, false, 8L)]
    [InlineData(-8, true, true, 8L)]
    [InlineData(8, false, false, 8L)]
    [InlineData(-8, false, true, long.MaxValue)]
    [InlineData(0, true, false, long.MaxValue)]
    [InlineData(0, false, true, 0L)]
    [InlineData(40, true, true, long.MaxValue)]
    [InlineData(-40, true, true, long.MaxValue)]
    public void ABlockIsNotLongerThanTheDistanceToWhatItReads(int moved, bool isForward, bool isAfter, long expected)
    {
        var items = new int[120];
        Assert.Equal(expected, VelaChoices.Distance(items.AsSpan(40, 40), items.AsSpan(40 + moved, 40), isForward, isAfter));
    }

    [Fact]
    public void ABlockDoesNotWaitForTheOneBefore()
    {
        // A vector takes what the block before wrote only when one of its vectors holds all of it.
        var items = new int[120];
        for (var distance = 1; distance < 40; distance++)
        {
            var isFar = distance > 16 || (distance >= 8 && distance % Vector<int>.Count == 0);
            Assert.Equal(isFar ? distance : 0, VelaChoices.Distance(items.AsSpan(40, 40), items.AsSpan(40 - distance, 40), true, true));
            Assert.Equal(isFar ? distance : 0, VelaChoices.Distance(items.AsSpan(40 - distance, 40), items.AsSpan(40, 40), false, false));
            Assert.Equal(isFar, VelaChoices.AreFar<int>(-distance));
            Assert.True(VelaChoices.AreFar<int>(distance));
        }

        Assert.True(VelaChoices.AreFar<int>(0));
        Assert.True(VelaChoices.AreFar<int>(long.MinValue));
    }

    [Fact]
    public void AShortLoopHasNoBlocks()
    {
        Assert.False(VelaChoices.HasBlocks<int>(8, 9));
        Assert.Equal(Vector.IsHardwareAccelerated, VelaChoices.HasBlocks<int>(9, 9));
        Assert.Equal(Vector.IsHardwareAccelerated, VelaChoices.HasBlocks<double>(long.MaxValue, 9));
        Assert.False(VelaChoices.HasBlocks<double>(-1, 9));
        Assert.False(VelaChoices.HasBlocks<int>(Vector<int>.Count - 1, 1));
        Assert.Equal(Vector.IsHardwareAccelerated, VelaChoices.HasBlocks<int>(Vector<int>.Count, 1));
    }

    [Fact]
    public void TwoPlacesThatAreWrittenCannotOverlap()
    {
        var items = new long[100];
        Assert.Equal(0, VelaChoices.Distance(items.AsSpan(0, 50), items.AsSpan(49, 50)));
        Assert.Equal(long.MaxValue, VelaChoices.Distance(items.AsSpan(0, 50), items.AsSpan(50, 50)));
        Assert.Equal(long.MaxValue, VelaChoices.Distance(items.AsSpan(0, 50), new long[50]));
    }

    [Fact]
    public void ABlockStartsOnlyWhereItFits()
    {
        var size = 2 * Vector<int>.Count;
        Assert.Equal(-1, VelaChoices.LastBlock<int>(size - 1, long.MaxValue, 2));
        Assert.Equal(-1, VelaChoices.LastBlock<int>(1000, size - 1, 2));
        Assert.Equal(0, VelaChoices.LastBlock<int>(size, size, 2));
        Assert.Equal(1000 - size, VelaChoices.LastBlock<int>(1000, long.MaxValue, 2));
    }

    [Fact]
    public void ATestFindsTheOperationsThatOverflow()
    {
        int[] numbers = [0, 1, -1, 5, int.MaxValue, int.MaxValue - 1, int.MinValue, int.MinValue + 1, 1 << 30, -(1 << 30)];
        Assert.All(numbers, left => Assert.All(numbers, right =>
        {
            var (a, b) = (new Vector<int>(left), new Vector<int>(right));
            Assert.Equal((long)left + right is < int.MinValue or > int.MaxValue, VelaChoices.HaveFailed(VelaChoices.SumFailures(a, b, a + b)));
            Assert.Equal((long)left - right is < int.MinValue or > int.MaxValue, VelaChoices.HaveFailed(VelaChoices.DifferenceFailures(a, b, a - b)));
        }));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ATestFindsARealNumberThatIsNotFinite(double value)
    {
        for (var place = 0; place < Vector<double>.Count; place++)
        {
            var numbers = new double[Vector<double>.Count];
            numbers[place] = value;
            Assert.True(VelaChoices.HaveFailed(VelaLoops.Test(new Vector<double>(numbers))));
        }

        Assert.False(VelaChoices.HaveFailed(VelaLoops.Test(new Vector<double>(double.MaxValue))));
        Assert.False(VelaChoices.HaveFailed(VelaLoops.Test(new Vector<double>(-0.0))));
    }

    [Fact]
    public void OnlyTheChosenElementsAreWritten()
    {
        CheckChosen(static number => number + 1);
        CheckChosen(static number => (long)number + 1);
        CheckChosen(static number => number + 1f);
        CheckChosen(static number => number + 1d);
    }

    private static unsafe void CheckChosen<T>(Func<int, T> number) where T : unmanaged, INumber<T>
    {
        var count = Vector<T>.Count;
        for (var chosen = 0; chosen < 1 << count; chosen++)
        {
            var masks = Enumerable.Range(0, count).Select(index => (chosen >> index & 1) != 0 ? T.One : T.Zero).ToArray();
            var values = Enumerable.Range(0, count).Select(number).ToArray();
            var items = new T[(3 * count) + 2];
            var bits = VelaChoices.Chosen(Vector.GreaterThan(new Vector<T>(masks), Vector<T>.Zero));
            Assert.Equal((uint)chosen, bits);
            if (VelaChoices.HasChosenStores)
            {
                var others = new T[items.Length];
                fixed (T* start = others)
                {
                    VelaChoices.StoreChosen(Vector.GreaterThan(new Vector<T>(masks), Vector<T>.Zero), new Vector<T>(values), start, 1, 1);
                }

                CheckItems(others, values);
            }

            Assert.Equal(chosen == (1 << count) - 1, VelaChoices.AreAll<T>(bits));
            var repeated = new T[items.Length];
            var vector = new Vector<T>(values);
            for (; bits != 0; bits &= bits - 1)
            {
                VelaChoices.StoreFirst(bits, ref vector, ref items[0], 1, 1);
                VelaChoices.StoreFirst(bits, values[^1], ref repeated[0], 1, 1);
            }

            CheckItems(items, values);
            CheckItems(repeated, Enumerable.Repeat(values[^1], count).ToArray());

            void CheckItems(T[] written, T[] expected) => Assert.Equal(
                Enumerable.Range(0, written.Length).Select(index => index - count - 1 is var place && place >= 0 && place < count && (chosen >> place & 1) != 0 ? expected[place] : T.Zero),
                written);
        }
    }

    [Fact]
    public void AnElementThatAllTheIterationsReadChangesOnlyInItsPlace()
    {
        CheckChanges(4, 5);
        CheckChanges(4L, 5L);
        CheckChanges(4f, 5f);
        CheckChanges(0.0, -0.0);
    }

    private static void CheckChanges<T>(T old, T other) where T : struct
    {
        var items = new T[100];
        var written = items.AsSpan(10, 60);
        Assert.Equal(7, VelaChoices.PlaceOf(written, items.AsSpan(17, 1)));
        Assert.True(VelaChoices.PlaceOf(written, items.AsSpan(9, 1)) < 0);
        Assert.True(VelaChoices.PlaceOf(written, items.AsSpan(70, 1)) < 0);
        var count = Vector<T>.Count;
        for (var changed = 0; changed < count; changed++)
        {
            var values = Enumerable.Repeat(old, count).ToArray();
            values[changed] = other;
            for (var place = -1; place <= 3 * count; place++)
            {
                Assert.Equal(place == count + changed, VelaChoices.Changes(new Vector<T>(values), new Vector<T>(old), place, 1));
            }
        }

        Assert.False(VelaChoices.Changes(new Vector<T>(other), new Vector<T>(old), VelaChoices.PlaceOf(written, items.AsSpan(9, 1)), 0));
    }
}
