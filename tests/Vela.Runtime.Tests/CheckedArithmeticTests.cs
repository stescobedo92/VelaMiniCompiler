using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>
/// Differential tests: every VelaNumeric operator must agree with C# <c>checked</c> arithmetic on
/// boundary values, raising VelaOverflowException exactly where the BCL raises OverflowException.
/// </summary>
public sealed class CheckedArithmeticTests
{
    private const string Location = "test:9:9";

    private static readonly int[] IntEdges = [int.MinValue, int.MinValue + 1, -65536, -46341, -2, -1, 0, 1, 2, 46341, 65536, int.MaxValue - 1, int.MaxValue];
    private static readonly long[] LongEdges = [long.MinValue, long.MinValue + 1, -4294967296L, -3037000500L, -2, -1, 0, 1, 2, 3037000500L, 4294967296L, long.MaxValue - 1, long.MaxValue];
    private static readonly uint[] UIntEdges = [0U, 1U, 2U, 65535U, 65536U, uint.MaxValue - 1U, uint.MaxValue];

    [Fact]
    public void IntOperators_MatchCheckedSemantics()
    {
        foreach (var left in IntEdges)
        {
            foreach (var right in IntEdges)
            {
                AssertSame(() => checked(left + right), () => VelaNumeric.Add(left, right, Location));
                AssertSame(() => checked(left - right), () => VelaNumeric.Subtract(left, right, Location));
                AssertSame(() => checked(left * right), () => VelaNumeric.Multiply(left, right, Location));
                if (right != 0)
                {
                    AssertSame(() => checked(left / right), () => VelaNumeric.Divide(left, right, Location));
                }
            }

            AssertSame(() => checked(-left), () => VelaNumeric.Negate(left, Location));
        }
    }

    [Fact]
    public void LongOperators_MatchCheckedSemantics()
    {
        foreach (var left in LongEdges)
        {
            foreach (var right in LongEdges)
            {
                AssertSame(() => checked(left + right), () => VelaNumeric.Add(left, right, Location));
                AssertSame(() => checked(left - right), () => VelaNumeric.Subtract(left, right, Location));
                AssertSame(() => checked(left * right), () => VelaNumeric.Multiply(left, right, Location));
                if (right != 0)
                {
                    AssertSame(() => checked(left / right), () => VelaNumeric.Divide(left, right, Location));
                }
            }

            AssertSame(() => checked(-left), () => VelaNumeric.Negate(left, Location));
        }
    }

    [Fact]
    public void UIntOperators_MatchCheckedSemantics()
    {
        foreach (var left in UIntEdges)
        {
            foreach (var right in UIntEdges)
            {
                AssertSame(() => checked(left + right), () => VelaNumeric.Add(left, right, Location));
                AssertSame(() => checked(left - right), () => VelaNumeric.Subtract(left, right, Location));
                AssertSame(() => checked(left * right), () => VelaNumeric.Multiply(left, right, Location));
                if (right != 0)
                {
                    AssertSame(() => left / right, () => VelaNumeric.Divide(left, right, Location));
                }
            }
        }
    }

    [Fact]
    public void RemainderOperators_MatchTruncatedRemainderAndNeverOverflow()
    {
        foreach (var left in IntEdges)
        {
            foreach (var right in IntEdges)
            {
                if (right != 0)
                {
                    Assert.Equal(right == -1 ? 0 : left % right, VelaNumeric.Remainder(left, right, Location));
                }
            }
        }

        foreach (var left in LongEdges)
        {
            foreach (var right in LongEdges)
            {
                if (right != 0)
                {
                    Assert.Equal(right == -1 ? 0 : left % right, VelaNumeric.Remainder(left, right, Location));
                }
            }
        }

        foreach (var left in UIntEdges)
        {
            foreach (var right in UIntEdges)
            {
                if (right != 0)
                {
                    Assert.Equal(left % right, VelaNumeric.Remainder(left, right, Location));
                }
            }
        }

        Assert.Equal(0, VelaNumeric.Remainder(int.MinValue, -1, Location));
        Assert.Equal(1.5d, VelaNumeric.Remainder(7.5d, 2d, Location));
        Assert.Equal(-1.5f, VelaNumeric.Remainder(-7.5f, 2f, Location));
        Assert.Equal(0.5m, VelaNumeric.Remainder(decimal.MaxValue, 1m, Location) + 0.5m);
        AssertDivideByZero(() => VelaNumeric.Remainder(1, 0, Location), "Int remainder by zero");
        AssertDivideByZero(() => VelaNumeric.Remainder(1U, 0U, Location), "UInt remainder by zero");
        AssertDivideByZero(() => VelaNumeric.Remainder(1L, 0L, Location), "Long remainder by zero");
        AssertDivideByZero(() => VelaNumeric.Remainder(1m, 0m, Location), "Decimal remainder by zero");
        AssertDivideByZero(() => VelaNumeric.Remainder(1f, 0f, Location), "Float remainder by zero");
        AssertDivideByZero(() => VelaNumeric.Remainder(1d, 0d, Location), "Double remainder by zero");
    }

    [Fact]
    public void DivisionByZero_RaisesArithmeticExceptionWithLocation()
    {
        AssertDivideByZero(() => VelaNumeric.Divide(1, 0, Location), "Int division by zero");
        AssertDivideByZero(() => VelaNumeric.Divide(1U, 0U, Location), "UInt division by zero");
        AssertDivideByZero(() => VelaNumeric.Divide(1L, 0L, Location), "Long division by zero");
        AssertDivideByZero(() => VelaNumeric.Divide(1m, 0m, Location), "Decimal division by zero");
        AssertDivideByZero(() => VelaNumeric.Divide(1f, 0f, Location), "Float division by zero");
        AssertDivideByZero(() => VelaNumeric.Divide(1d, 0d, Location), "Double division by zero");
    }

    [Fact]
    public void DecimalAndFloatingOperators_ReportOverflowAndNonFiniteResults()
    {
        Assert.Equal(-2.5m, VelaNumeric.Negate(2.5m, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Add(decimal.MaxValue, 1m, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Subtract(decimal.MinValue, 1m, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Multiply(decimal.MaxValue, 2m, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Divide(decimal.MaxValue, 0.5m, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Add(double.MaxValue, double.MaxValue, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Subtract(float.MinValue, float.MaxValue, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.Negate(double.NaN, Location));
        Assert.Equal(-1.5f, VelaNumeric.Negate(1.5f, Location));
    }

    [Fact]
    public void Conversions_ReportOverflowWithOriginalCause()
    {
        Assert.Equal(-7, VelaNumeric.ToInt(-7L, Location));
        Assert.Equal(7U, VelaNumeric.ToUInt(7, Location));
        Assert.Equal(3L, VelaNumeric.ToLong(3.9d, Location));

        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToInt(long.MinValue, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToInt(double.NaN, Location));
        Assert.Equal(int.MinValue, VelaNumeric.ToInt(-2147483648.9d, Location));
        Assert.Equal(int.MaxValue, VelaNumeric.ToInt(2147483647.9d, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToInt(2147483648d, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToLong(9223372036854775808d, Location));
        Assert.Equal(long.MinValue, VelaNumeric.ToLong(-9223372036854775808d, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToUInt(-1, Location));
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToLong(double.MaxValue, Location));
        var toDecimal = Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToDecimal(double.MaxValue, Location));
        Assert.IsType<OverflowException>(toDecimal.InnerException);
        Assert.Throws<VelaOverflowException>(() => VelaNumeric.ToFloat(double.MaxValue, Location));
    }

    private static void AssertSame<T>(Func<T> expected, Func<T> actual)
    {
        T expectedValue;
        try
        {
            expectedValue = expected();
        }
        catch (OverflowException)
        {
            var failure = Assert.Throws<VelaOverflowException>(() => actual());
            Assert.Contains(Location, failure.Message, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(expectedValue, actual());
    }

    private static void AssertDivideByZero<T>(Func<T> operation, string expectedOperation)
    {
        var failure = Assert.Throws<VelaArithmeticException>(() => operation());
        Assert.Contains(expectedOperation, failure.Message, StringComparison.Ordinal);
        Assert.Contains(Location, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AChoiceWithoutAJumpIsExactForAllNumbers()
    {
        foreach (var left in IntEdges)
        {
            foreach (var right in IntEdges)
            {
                Assert.Equal(Math.Min(left, right), VelaNumeric.Smaller(left, right));
                Assert.Equal(Math.Max(left, right), VelaNumeric.Larger(left, right));
            }
        }
    }
}
