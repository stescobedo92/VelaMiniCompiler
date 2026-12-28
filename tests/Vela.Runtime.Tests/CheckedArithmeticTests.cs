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

    /// <summary>The operator, which chooses a method for the processor, and both methods.</summary>
    private static readonly Func<long, long, string, long>[] LongProducts = [VelaNumeric.Multiply, VelaNumeric.MultiplyWithHighHalf, VelaNumeric.MultiplyWithDouble];

    /// <summary>Products where the result starts to be wrong, or to have the right sign again.</summary>
    private static readonly Int128[] ProductLimits =
    [
        .. new[] { 1, 2, 3, 4 }.SelectMany(static times => new[] { times * ((Int128)1 << 63), -times * ((Int128)1 << 63) })
    ];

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
    public void LongMultiplication_IsExactAroundTheLimits()
    {
        // For each divisor, the products on both sides of the largest and of the smallest Long, and the first ones that are
        // wrong by 2^64 or more, where the lost bits can leave a result with the right sign.
        var random = new Random(20261228);
        for (var round = 0; round < 2_000; round++)
        {
            var right = Wide(random);
            foreach (var limit in ProductLimits)
            {
                var nearest = limit / right;
                for (var distance = -2; distance <= 2; distance++)
                {
                    if (nearest + distance is var left && left >= long.MinValue && left <= long.MaxValue)
                    {
                        AssertProduct((long)left, right);
                        AssertProduct(right, (long)left);
                    }
                }
            }
        }

        foreach (var left in LongEdges)
        {
            foreach (var right in LongEdges)
            {
                AssertProduct(left, right);
            }
        }

        // The divisors of the largest Long, whose products are the limit itself.
        foreach (var divisor in (long[])[1, 7, 49, 73, 127, 337, 92737, 649657, long.MaxValue])
        {
            AssertProduct(divisor, long.MaxValue / divisor);
            AssertProduct(-divisor, long.MaxValue / divisor);
        }

        // The powers of two, whose negative product is the smallest Long.
        for (var bit = 0; bit < 63; bit++)
        {
            AssertProduct(1L << bit, long.MinValue >> bit);
            AssertProduct(1L << bit, 1L << (63 - bit));
        }
    }

    [Fact]
    public void LongMultiplication_MatchesTheExactProductOfNumbersOfAnySize()
    {
        var random = new Random(63);
        for (var round = 0; round < 100_000; round++)
        {
            AssertProduct(Wide(random), Wide(random));
        }
    }

    [Fact]
    public void LongMultiplication_ReportsTheOperationAndItsPlace()
    {
        foreach (var multiply in LongProducts)
        {
            foreach (var (left, right) in new[] { (3037000500L, 3037000500L), (long.MinValue, -1L), (1L << 32, 1L << 32), (long.MaxValue, long.MinValue) })
            {
                var exception = Assert.Throws<VelaOverflowException>(() => multiply(left, right, Location));
                Assert.Equal($"Arithmetic overflow during 'Long multiplication'. ({Location})", exception.Message);
            }
        }
    }

    [Fact]
    public void ProductsByAConstant_MatchCheckedSemantics()
    {
        foreach (var constant in new[] { long.MinValue, -4294967296L, -10, -3, -2, 2, 3, 7, 31, 1000003, 3037000500L, long.MaxValue })
        {
            var limits = LongEdges.Concat(new[] { long.MinValue, long.MaxValue }.SelectMany(limit => new[] { -2L, -1L, 0L, 1L, 2L }.Select(step => limit / constant + step)));
            foreach (var value in limits)
            {
                AssertSame(() => checked(value * constant), () => VelaNumeric.MultiplyBy(value, constant, Location));
            }
        }

        foreach (var constant in new[] { int.MinValue, -65536, -10, -3, -2, 2, 3, 7, 31, 1000003, int.MaxValue })
        {
            var limits = IntEdges.Concat(new[] { int.MinValue, int.MaxValue }.SelectMany(limit => new[] { -2, -1, 0, 1, 2 }.Select(step => limit / constant + step)));
            foreach (var value in limits)
            {
                AssertSame(() => checked(value * constant), () => VelaNumeric.MultiplyBy(value, constant, Location));
            }
        }

        Assert.Equal(
            $"Arithmetic overflow during 'Long multiplication'. ({Location})",
            Assert.Throws<VelaOverflowException>(() => VelaNumeric.MultiplyBy(long.MaxValue, 2, Location)).Message);
        Assert.Equal(
            $"Arithmetic overflow during 'Int multiplication'. ({Location})",
            Assert.Throws<VelaOverflowException>(() => VelaNumeric.MultiplyBy(int.MaxValue, 2, Location)).Message);
    }

    [Fact]
    public void OperationsOfALoop_KeepTheirNumberOnlyWhenTheyFail()
    {
        foreach (var left in IntEdges)
        {
            foreach (var right in IntEdges)
            {
                AssertNumbered(() => checked(left + right), (ref int operation) => VelaChecked.Add(left, right, ref operation, 5), () => VelaChecked.Add(left, right, 5));
                AssertNumbered(() => checked(left - right), (ref int operation) => VelaChecked.Subtract(left, right, ref operation, 5), () => VelaChecked.Subtract(left, right, 5));
                AssertNumbered(() => checked(left * right), (ref int operation) => VelaChecked.Multiply(left, right, ref operation, 5), () => VelaChecked.Multiply(left, right, 5));
            }
        }

        foreach (var left in LongEdges)
        {
            foreach (var right in LongEdges)
            {
                AssertNumbered(() => checked(left + right), (ref int operation) => VelaChecked.Add(left, right, ref operation, 5), () => VelaChecked.Add(left, right, 5));
                AssertNumbered(() => checked(left - right), (ref int operation) => VelaChecked.Subtract(left, right, ref operation, 5), () => VelaChecked.Subtract(left, right, 5));
                AssertNumbered(() => checked(left * right), (ref int operation) => VelaChecked.Multiply(left, right, ref operation, 5), () => VelaChecked.Multiply(left, right, 5));
            }
        }
    }

    private delegate T NumberedOperation<T>(ref int operation);

    private static void AssertNumbered<T>(Func<T> expected, NumberedOperation<T> numbered, Func<T> plain)
    {
        var operation = 0;
        T value;
        try
        {
            value = expected();
        }
        catch (OverflowException)
        {
            Assert.Throws<OverflowException>(() => numbered(ref operation));
            Assert.Equal(5, operation);
            Assert.Throws<OverflowException>(() => plain());
            return;
        }

        Assert.Equal(value, numbered(ref operation));
        Assert.Equal(0, operation);
        Assert.Equal(value, plain());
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

    /// <summary>Returns a number, not zero, that has any number of bits with the same probability.</summary>
    private static long Wide(Random random)
    {
        var value = random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64);
        return value == 0 ? 1 : value;
    }

    private static void AssertProduct(long left, long right)
    {
        var exact = (Int128)left * right;
        var fits = exact >= long.MinValue && exact <= long.MaxValue;
        foreach (var multiply in LongProducts)
        {
            try
            {
                var result = multiply(left, right, Location);
                Assert.True(fits && result == (long)exact, $"{left} * {right} gave {result}");
            }
            catch (VelaOverflowException)
            {
                Assert.False(fits, $"{left} * {right} did not fit");
            }
        }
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
