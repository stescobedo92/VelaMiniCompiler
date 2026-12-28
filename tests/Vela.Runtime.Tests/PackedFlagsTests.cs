namespace Vela.Runtime.Tests;

public sealed class PackedFlagsTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void AFillWritesTheSamePositionsAsALoop(bool value, bool isRising)
    {
        var random = new Random(21);
        int[] steps = [.. Enumerable.Range(1, 66), 100, 127, 128, 129, 1000];
        foreach (var length in new[] { 16, 63, 64, 65, 128, 129, 1000, 4096, 20011 })
        {
            foreach (var step in steps)
            {
                foreach (var start in new[] { 0, 1, 62, 63, 64, 65, random.Next(length) })
                {
                    foreach (var end in new[] { length - 1, length - 2, length - random.Next(1, length) })
                    {
                        var expected = new bool[length];
                        var flags = new VelaPackedFlags(length);
                        var bytes = new VelaArray<bool>(length);
                        for (var index = 0; index < length; index++)
                        {
                            expected[index] = random.Next(2) == 0;
                            flags.Set(index, expected[index], "test");
                            bytes.Set(index, expected[index], "test");
                        }

                        // With only one position there is no distance, so nothing changes.
                        var last = start + ((Math.Max(end, start) - start) / step * step);
                        var hasTwo = last > start;
                        Assert.Equal(hasTwo, isRising ? flags.TryFill(start, start + step, last, value) : flags.TryFill(last, last - step, start, value));
                        var before = expected.ToArray();
                        for (var index = start; hasTwo && index <= last; index += step)
                        {
                            expected[index] = value;
                        }

                        AssertSame(expected, flags);

                        // With a byte for each flag, only positions that follow each other are written.
                        var isTogether = hasTwo && step == 1;
                        Assert.Equal(isTogether, isRising ? bytes.TryFill(start, start + step, last, value) : bytes.TryFill(last, last - step, start, value));
                        Assert.True((isTogether ? expected : before).AsSpan().SequenceEqual(bytes.Items));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1000, 0, 1, 1000)]
    [InlineData(1000, -1, 0, 999)]
    [InlineData(1000, 0, 0, 999)]
    [InlineData(1000, 5, 4, 999)]
    [InlineData(1000, 5, 8, 7)]
    [InlineData(1000, 1000, 999, 0)]
    [InlineData(1000, 999, 998, -1)]
    [InlineData(1000, 999, 1000, 0)]
    [InlineData(1000, 7, 4, 5)]
    [InlineData(1000, 7, 7, 7)]
    [InlineData(1000, 5, long.MinValue, 900)]
    [InlineData(1000, 900, long.MaxValue, 5)]
    [InlineData(1000, 999, 1000, 1001)]
    [InlineData(1000, 1L << 40, (1L << 40) + 1, 999)]
    [InlineData(1000, 0, 1L << 40, 999)]
    [InlineData(1000, 0, 1, 1L << 40)]
    [InlineData(1000, 0, 1, (1L << 32) + 5)]
    [InlineData(1000, long.MinValue, 0, long.MaxValue)]
    [InlineData(1000, long.MaxValue, long.MinValue, 5)]
    [InlineData(0, 0, 1, 1)]
    [InlineData(0, 0, 0, 0)]
    public void PositionsThatCanFailAreLeftToTheLoop(int length, long first, long second, long last)
    {
        var flags = new VelaPackedFlags(length);
        Assert.False(flags.TryFill(first, second, last, value: true));
        AssertSame(new bool[length], flags);
        var bytes = new VelaArray<bool>(length);
        Assert.False(bytes.TryFill(first, second, last, value: true));
        Assert.DoesNotContain(true, bytes);
    }

    [Fact]
    public void TheLastPositionsOfTheLongestArrayAreWritten()
    {
        // After the last write, the next position does not fit in an Int.
        const int Step = 100_000_000;
        var flags = new VelaPackedFlags(Array.MaxLength);
        var last = (Array.MaxLength - 1) / Step * Step;
        Assert.True(flags.TryFill(0, Step, last, value: true));
        Assert.True(flags.Get(0, "test") && flags.Get(last, "test"));
        Assert.False(flags.Get(1, "test") || flags.Get(last - 1, "test") || flags.Get(Array.MaxLength - 1, "test"));
    }

    [Fact]
    public void ALengthCannotBeNegative() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new VelaPackedFlags(-1));

    private static void AssertSame(bool[] expected, VelaPackedFlags flags)
    {
        var actual = new bool[flags.Length];
        for (var index = 0; index < actual.Length; index++)
        {
            actual[index] = flags.Get(index, "test");
        }

        Assert.True(expected.AsSpan().SequenceEqual(actual));
    }
}
