using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class FailureFunctionTests
{
    /// <summary>
    /// .NET discovers that a function never returns when it considers expanding it. NoInlining prevents that, so the call
    /// would stay in the middle of the loops that check their operations, which made some programs 40% slower.
    /// </summary>
    [Fact]
    public void FunctionsThatOnlyThrowDoNotForbidTheirExpansion()
    {
        var functions = typeof(VelaNumeric).Assembly.GetTypes()
            .SelectMany(static type => type.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(static method => method.IsDefined(typeof(DoesNotReturnAttribute))
                || (method.Name.StartsWith("Throw", StringComparison.Ordinal) && !method.Name.StartsWith("ThrowIf", StringComparison.Ordinal)))
            .ToArray();

        Assert.NotEmpty(functions);
        Assert.DoesNotContain(functions, static method => method.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining));
    }

    [Fact]
    public void ALoopOverAListThatChangesFailsWithAnExceptionOfVela()
    {
        var list = new VelaVector<int>([1, 2, 3]);
        _ = Assert.Throws<VelaConcurrencyException>(() =>
        {
            foreach (var item in list)
            {
                list.Append(item);
            }
        });
    }

    [Theory]
    [InlineData(double.MaxValue, 0.5, "Double division")]
    [InlineData(1d, 0d, "by zero")]
    [InlineData(0d, 0d, "by zero")]
    [InlineData(-1d, -0d, "by zero")]
    public void ADivisionTellsWhyItFails(double left, double right, string expected)
    {
        var failure = Assert.ThrowsAny<VelaRuntimeException>(() => VelaNumeric.Divide(left, right, "a.vela:1:1"));
        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
        Assert.Equal(right == 0d, failure is VelaArithmeticException);
    }

    [Theory]
    [InlineData(int.MaxValue, 0)]
    [InlineData(int.MaxValue, 1)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(int.MinValue, 1)]
    [InlineData(-1, int.MaxValue)]
    [InlineData(1, int.MaxValue)]
    public void TheShorterTestsAgreeWithTheFullOnes(int left, int right)
    {
        Assert.Equal(Result(() => VelaNumeric.Add(left, right, "a")), Result(() => VelaNumeric.Increase(left, right, "a")));
        Assert.Equal(Result(() => VelaNumeric.Subtract(left, right, "a")), Result(() => VelaNumeric.Decrease(left, right, "a")));
        long wideLeft = left == int.MaxValue ? long.MaxValue : left == int.MinValue ? long.MinValue : left;
        long wideRight = right == int.MaxValue ? long.MaxValue : right;
        Assert.Equal(Result(() => VelaNumeric.Add(wideLeft, wideRight, "a")), Result(() => VelaNumeric.Increase(wideLeft, wideRight, "a")));
        Assert.Equal(Result(() => VelaNumeric.Subtract(wideLeft, wideRight, "a")), Result(() => VelaNumeric.Decrease(wideLeft, wideRight, "a")));
    }

    private static string Result<T>(Func<T> operation)
    {
        try
        {
            return $"{operation()}";
        }
        catch (VelaRuntimeException failure)
        {
            return failure.Message;
        }
    }
}
