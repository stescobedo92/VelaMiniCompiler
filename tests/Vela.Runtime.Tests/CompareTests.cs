using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class CompareTests
{
    [Fact]
    public void EachComparisonHasTheOrderOfTheThreeWayOne()
    {
        Check([int.MinValue, -1, 0, 1, int.MaxValue]);
        Check([long.MinValue, -1L, 0L, 1L, long.MaxValue]);
        Check([0u, 1u, 2147483648u, uint.MaxValue]);
        Check([double.NaN, double.NegativeInfinity, -1.5, -0.0, 0.0, 1.5, double.PositiveInfinity, -double.NaN]);
        Check([float.NaN, float.NegativeInfinity, -0f, 0f, 2f]);
        Check(["", "A", "a", "ab", "b", "ñ"]);
        Check([1.0m, 1.00m, -2m]);
    }

    private static void Check<T>(T[] values)
    {
        foreach (var left in values)
        {
            foreach (var right in values)
            {
                var order = VelaCompare.Compare(left, right);
                Assert.Equal((order < 0, order <= 0, order > 0, order >= 0),
                    (VelaCompare.Less(left, right), VelaCompare.LessOrEqual(left, right), VelaCompare.Greater(left, right), VelaCompare.GreaterOrEqual(left, right)));
            }
        }
    }
}
