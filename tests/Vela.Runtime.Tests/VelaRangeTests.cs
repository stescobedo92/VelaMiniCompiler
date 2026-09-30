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
}
