using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class ConstantFoldingTests
{
    [Theory]
    [InlineData("let value: Int = 2 * 3 + -4;", "int value = 2;")]
    [InlineData("let value: Int = (10 - 4) / 3;", "int value = 2;")]
    [InlineData("let value: Int = -(7);", "int value = (-7);")]
    [InlineData("let value: Int = -2147483648;", "int value = (-2147483648);")]
    [InlineData("let value: Long = 60 * 60 * 24;", "long value = 86400L;")]
    [InlineData("let value: Double = -3;", "double value = (-3d);")]
    [InlineData("let value: Decimal = 5;", "decimal value = 5m;")]
    public void IntConstantExpressionsAreEvaluatedAtCompileTime(string statement, string expectedDeclaration)
    {
        var generated = CompileMain(statement);

        Assert.Contains(expectedDeclaration, generated, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaNumeric", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let value: Int = 2147483647 + 1;", "VelaNumeric.Increase(2147483647, 1,")]
    [InlineData("let value: Int = 1 / 0;", "VelaNumeric.Divide(1, 0,")]
    [InlineData("let value: Int = -2147483648 / -1;", "VelaNumeric.Divide((-2147483648), (-1),")]
    public void FailingOrInexactConstantsKeepTheirRuntimeCheck(string statement, string expectedCall)
    {
        var generated = CompileMain(statement);

        Assert.Contains(expectedCall, generated, StringComparison.Ordinal);
    }

    [Fact]
    public void ArithmeticFailuresReportTheOperatorLocation()
    {
        var generated = CompileMain("let a: Int = env.argument_count();\n    let value: Int = a * 60 * 24;", "include vela.core.env as env;\n");

        Assert.Contains("global::Vela.Generated.VelaProducts.IntBy24(global::Vela.Generated.VelaProducts.IntBy60(a, \"folding.vela:4:24\"), \"folding.vela:4:29\")", generated, StringComparison.Ordinal);
        Assert.Contains("int IntBy24(int value, string location) => VelaNumeric.MultiplyBy(value, 24, -89478485, 89478485, location);", generated, StringComparison.Ordinal);
        Assert.Contains("int IntBy60(int value, string location) => VelaNumeric.MultiplyBy(value, 60, -35791394, 35791394, location);", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeIntegerConstantsAreValidSwitchAndMatchCases()
    {
        var generated = CompileMain("""
            let code: Int = -1;
                switch code {
                    case -1 { print("switch"); }
                    default { print("other"); }
                }
                match code {
                    case -1 { print("match"); }
                    default { print("other"); }
                }
            """);

        Assert.Contains("== (-1)", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void ElseIfEmitsAFlatConditionalChainThatAlwaysReturns()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn grade(score: Int) -> Text {
                if score >= 90 {
                    return "A";
                } else if score >= 80 {
                    return "B";
                } else if score >= 70 {
                    return "C";
                } else {
                    return "F";
                }
            }
            """, "grades.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
        var lines = compilation.GeneratedSource!.Split(Environment.NewLine).Select(static line => line.Trim()).ToArray();
        var chained = Array.IndexOf(lines, "if (score >= 80)");
        Assert.True(chained > 1);
        Assert.Equal("#line 4", lines[chained - 1]);
        Assert.Contains("#line 1 \"grades.vela\"", lines);
        Assert.Equal("else", lines[chained - 2]);
        Assert.Equal(3, lines.Count(static line => line == "else"));
    }

    private static string CompileMain(string statements, string includes = "")
    {
        var compilation = VelaCompiler.Compile(new SourceText(
            $"{includes}fn main() -> Int {{\n    {statements}\n    return 0;\n}}",
            "folding.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
        return compilation.GeneratedSource!;
    }
}
