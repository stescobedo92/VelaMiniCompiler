using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class VelaRangeTests
{
    private const string Location = "test:5:5";

    [Theory]
    [InlineData(0L, 10L, 1L, false, 10UL)]
    [InlineData(0L, 10L, 1L, true, 11UL)]
    [InlineData(0L, 10L, 3L, false, 4UL)]
    [InlineData(0L, 9L, 3L, true, 4UL)]
    [InlineData(0L, 9L, 3L, false, 3UL)]
    [InlineData(10L, 0L, -2L, true, 6UL)]
    [InlineData(10L, 0L, -2L, false, 5UL)]
    [InlineData(5L, 5L, 1L, false, 0UL)]
    [InlineData(5L, 5L, 1L, true, 1UL)]
    [InlineData(5L, 0L, 1L, true, 0UL)]
    [InlineData(0L, 5L, -1L, true, 0UL)]
    [InlineData(int.MaxValue - 2L, int.MaxValue, 1L, true, 3UL)]
    [InlineData(long.MinValue, long.MinValue + 2, 1L, true, 3UL)]
    [InlineData(long.MaxValue, long.MaxValue - 4, long.MinValue, true, 1UL)]
    [InlineData(long.MinValue, long.MaxValue, long.MaxValue, false, 3UL)]
    public void CountMatchesTheNumberOfProducedValues(long start, long end, long step, bool inclusive, ulong expected)
    {
        Assert.Equal(expected, VelaRange.Count(start, end, step, inclusive, Location));
    }

    [Fact]
    public void ZeroStepRaisesArithmeticException()
    {
        var failure = Assert.Throws<VelaArithmeticException>(() => VelaRange.Count(0, 10, 0, false, Location));
        Assert.Contains(Location, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 16, 1, true, 16)]
    [InlineData(0, 17, 1, false, 16)]
    [InlineData(-5, 100, 6, true, 97)]
    [InlineData(-5, 97, 6, true, 97)]
    [InlineData(-5, 97, 6, false, 91)]
    [InlineData(16, 0, -1, true, 0)]
    [InlineData(17, 0, -1, false, 1)]
    [InlineData(100, -5, -6, true, -2)]
    [InlineData(0, int.MaxValue, 1, true, int.MaxValue)]
    [InlineData(int.MaxValue, int.MinValue, -1, true, int.MinValue)]
    [InlineData(int.MinValue, int.MaxValue, 1, false, int.MaxValue - 1)]
    [InlineData(int.MinValue, int.MaxValue, 1 << 27, false, int.MaxValue - (1 << 27) + 1)]
    public void BoundsAreTheSecondAndTheLastValues(int start, int end, int step, bool inclusive, int expected)
    {
        Assert.True(VelaRange.TryBounds(start, end, step, inclusive, out var second, out var last));
        Assert.Equal((start + step, expected), (second, last));
    }

    [Theory]
    [InlineData(0, 15, 1, true)]
    [InlineData(0, 16, 1, false)]
    [InlineData(5, 4, 1, true)]
    [InlineData(4, 5, -1, true)]
    [InlineData(15, 0, -1, true)]
    [InlineData(16, 0, -1, false)]
    [InlineData(100, 0, 1, true)]
    [InlineData(0, 100, -1, true)]
    [InlineData(0, 100, 0, true)]
    [InlineData(0, 100, int.MaxValue, true)]
    [InlineData(0, 100, int.MinValue, true)]
    [InlineData(int.MinValue, int.MaxValue, int.MaxValue, true)]
    [InlineData(int.MaxValue, int.MinValue, int.MinValue, true)]
    [InlineData(0, int.MinValue, 1, false)]
    [InlineData(int.MaxValue, int.MinValue, 1, false)]
    public void ShortRangesHaveNoBounds(int start, int end, int step, bool inclusive) =>
        Assert.False(VelaRange.TryBounds(start, end, step, inclusive, out _, out _));
}
