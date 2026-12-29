using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class BranchlessTests
{
    private static readonly int[] Ints = [int.MinValue, int.MinValue + 1, -2, -1, 0, 1, 2, int.MaxValue - 1, int.MaxValue];

    [Fact]
    public void TheSignOfADifferenceIsTheComparison()
    {
        foreach (var left in Ints)
        {
            foreach (var right in Ints)
            {
                Check(left < right, VelaBranchless.Less(left, right));
                Check(left <= right, VelaBranchless.LessOrEqual(left, right));
                Check(left > right, VelaBranchless.Greater(left, right));
                Check(left >= right, VelaBranchless.GreaterOrEqual(left, right));
                Check(left == right, VelaBranchless.Equal(left, right));
                Check(left != right, VelaBranchless.Different(left, right));
                Check(!(left < right), ~VelaBranchless.Less(left, right));
                Check(left < right && right < 1, VelaBranchless.Less(left, right) & VelaBranchless.Less(right, 1));
                Check(left < right || right < 1, VelaBranchless.Less(left, right) | VelaBranchless.Less(right, 1));
            }
        }
    }

    [Fact]
    public void TwoLongsCompareWhenTheirDifferenceOverflows()
    {
        long[] numbers = [long.MinValue, long.MinValue + 1, int.MinValue - 1L, -2, -1, 0, 1, 2, 1L << 32, long.MaxValue / 2 + 1, long.MaxValue - 1, long.MaxValue];
        foreach (var left in numbers)
        {
            foreach (var right in numbers)
            {
                Check(left < right, VelaBranchless.AnyLess(left, right));
                Check(left <= right, VelaBranchless.AnyLessOrEqual(left, right));
                Check(left > right, VelaBranchless.AnyGreater(left, right));
                Check(left >= right, VelaBranchless.AnyGreaterOrEqual(left, right));
                Check(left == right, VelaBranchless.Equal(left, right));
                Check(left != right, VelaBranchless.Different(left, right));
            }
        }

        Check(true, VelaBranchless.Equal(uint.MaxValue, uint.MaxValue));
        Check(true, VelaBranchless.Different(uint.MaxValue, 0u));
    }

    [Fact]
    public void TheMaskOfTwoRealNumbersIsTheirComparison()
    {
        double[] numbers = [double.NaN, double.NegativeInfinity, double.MinValue, -1.5, -double.Epsilon, -0.0, 0.0, double.Epsilon, 1.5, double.MaxValue, double.PositiveInfinity];
        foreach (var left in numbers)
        {
            foreach (var right in numbers)
            {
                Check(left < right, VelaBranchless.Less(left, right));
                Check(left <= right, VelaBranchless.LessOrEqual(left, right));
                Check(left > right, VelaBranchless.Greater(left, right));
                Check(left >= right, VelaBranchless.GreaterOrEqual(left, right));
                Check(!(left < right), ~VelaBranchless.Less(left, right));
                Check(left == right, VelaBranchless.Equal(left, right));
                Check(left != right, VelaBranchless.Different(left, right));
                Check(0.1f < left, VelaBranchless.Less(0.1f, left));
            }
        }
    }

    [Fact]
    public void TwoFloatsCompareWithoutAConversion()
    {
        float[] numbers = [float.NaN, float.NegativeInfinity, float.MinValue, -1.5f, -float.Epsilon, -0f, 0f, float.Epsilon, 1.5f, float.MaxValue, float.PositiveInfinity];
        foreach (var left in numbers)
        {
            foreach (var right in numbers)
            {
                Check(left < right, VelaBranchless.Less(left, right));
                Check(left <= right, VelaBranchless.LessOrEqual(left, right));
                Check(left > right, VelaBranchless.Greater(left, right));
                Check(left >= right, VelaBranchless.GreaterOrEqual(left, right));
                Check(left == right, VelaBranchless.Equal(left, right));
                Check(left != right, VelaBranchless.Different(left, right));
            }
        }

        // The conversion to Double of an element waits for the previous iteration.
        Assert.Equal(6, typeof(VelaBranchless).GetMethods().Count(static method => method.GetParameters() is [{ ParameterType: var type }, _] && type == typeof(float)));
    }

    [Fact]
    public void AConditionIsOneOrAllTheBits()
    {
        Assert.Equal((1, 0), (VelaBranchless.One(true), VelaBranchless.One(false)));
        Assert.Equal((-1L, 0L), (VelaBranchless.All(true), VelaBranchless.All(false)));
        Assert.Equal((1, 0, 0), (VelaBranchless.One(long.MinValue), VelaBranchless.One(0L), VelaBranchless.One(long.MaxValue)));
    }

    [Fact]
    public void GenericValuesKeepTheOrderOfTheirType()
    {
        CheckOrder(Ints);
        CheckOrder([long.MinValue, long.MinValue + 1, -1L, 0L, 1L, long.MaxValue]);
        CheckOrder([0u, 1u, 2147483648u, uint.MaxValue]);
        CheckOrder([double.NaN, double.NegativeInfinity, -1.5, -0.0, 0.0, 1.5, double.PositiveInfinity, -double.NaN]);
        CheckOrder([float.NaN, float.NegativeInfinity, -0f, 0f, 2f]);
        CheckOrder(["", "A", "a", "ab", "b", "ñ"]);
        CheckOrder([1.0m, 1.00m, -2m]);
    }

    private static void CheckOrder<T>(T[] values)
    {
        foreach (var left in values)
        {
            foreach (var right in values)
            {
                var order = VelaCompare.Compare(left, right);
                Check(order < 0, VelaBranchless.LessOf(left, right));
                Check(order <= 0, VelaBranchless.LessOrEqualOf(left, right));
                Check(order > 0, VelaBranchless.GreaterOf(left, right));
                Check(order >= 0, VelaBranchless.GreaterOrEqualOf(left, right));
            }
        }
    }

    private static void Check(bool expected, long sign) =>
        Assert.Equal((expected, expected ? 1 : 0, expected ? -1L : 0L), (sign < 0, VelaBranchless.One(sign), VelaBranchless.All(sign)));
}
