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

    // .NET does not do these conversions when it compiles, so a division by one of them would be a slow one.
    [Theory]
    [InlineData("let value: Int = Int(1000.0);", "int value = 1000;")]
    [InlineData("let value: Int = Int(-7.9);", "int value = (-7);")]
    [InlineData("let value: Int = Int(-(2.5 + 0.5));", "int value = (-3);")]
    [InlineData("let value: Int = Int(60.0 * 60.0);", "int value = 3600;")]
    [InlineData("let value: Int = Int(0.7f * 10.0f);", "int value = 7;")]
    [InlineData("let value: Int = Int(math.pi() * 100.0);", "int value = 314;")]
    [InlineData("let value: Int = Int(math.ceil(1.0 / 0.3));", "int value = 4;")]
    [InlineData("let value: Int = Int(math.round(2.5));", "int value = 3;")]
    [InlineData("let value: Int = Int(math.round_even(2.5));", "int value = 2;")]
    [InlineData("let value: Int = Int(math.floor(-2.5));", "int value = (-3);")]
    [InlineData("let value: Int = Int(math.truncate(-2.5f));", "int value = (-2);")]
    [InlineData("let limit = 10000; let value: Int = Int(math.sqrt(Double(limit)));", "int value = 100;")]
    [InlineData("let value: Int = Int(Double(7) * 1.5);", "int value = 10;")]
    [InlineData("let value: Int = Int(Float(16777216.0) + 1.0f);", "int value = 16777216;")]
    [InlineData("let value: UInt = UInt(4294967295.5);", "uint value = 4294967295U;")]
    [InlineData("let value: Long = Long(1e9) + 7L;", "long value = (1000000000L + 7L);")]
    [InlineData("let value: Long = Long(-9223372036854775808.0);", "long value = (-9223372036854775808L);")]
    [InlineData("const STEP: Double = 0.02; let value: Int = Int(1.0 / STEP);", "int value = 50;")]
    [InlineData("const STEP: Double = 2; let value: Int = Int(5.0 - STEP);", "int value = 3;")]
    [InlineData("let step = 0.02; let count = 1.0 / step; let value: Int = Int(count);", "int value = 50;")]
    [InlineData("let size = 100; let value: Int = Int(Double(size) * 0.25);", "int value = 25;")]
    [InlineData("let value: Int = Int(math.abs(-2.5));", "int value = 2;")]
    [InlineData("let value: Int = Int(math.min(2.5, 1.5) + math.max(4.0, 8.0));", "int value = 9;")]
    [InlineData("let value: Int = Int(-7.5 % 2.0);", "int value = (-1);")]
    public void KnownRealNumbersAreConvertedAtCompileTime(string statements, string expectedDeclaration)
    {
        const string Includes = "include vela.core.math as math;\n";
        Assert.Contains(expectedDeclaration, CompileMain(statements, Includes), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays($"{Includes}fn main() -> Void {{ {statements} print($\"{{value}}\"); }}");
    }

    [Theory]
    [InlineData("Int", "2147483648.0")]
    [InlineData("Int", "-2147483649.0")]
    [InlineData("Int", "1.0 / 0.0")]
    [InlineData("Int", "1e308 * 10.0 / 1e308")]
    [InlineData("Int", "1.0 / (1e308 * 10.0)")]
    [InlineData("Int", "3e38f * 10.0f")]
    [InlineData("Int", "math.sqrt(-1.0)")]
    [InlineData("UInt", "4294967296.0")]
    [InlineData("UInt", "-1.0")]
    [InlineData("Long", "9223372036854775808.0")]
    [InlineData("Long", "-9223372036854777856.0")]
    [InlineData("Int", "changing")]
    [InlineData("Int", "math.min(1.0 / 0.0, 2.0)")]
    [InlineData("Int", "math.max(changing, 2.0)")]
    [InlineData("Int", "math.min(2.0, 1.0 / 0.0)")]
    [InlineData("Int", "math.max(2.0, changing)")]
    public void OtherRealNumbersAreConvertedWhenTheProgramRuns(string type, string number)
    {
        var source = $$"""
            include vela.core.math as math; fn main() -> Void {
                var changing = 1.0;
                changing = changing * 3e9;
                try { print($"{{{type}}({{number}})}"); } catch VelaRuntimeException error { print(error.message); }
            }
            """;
        Assert.Contains($"VelaNumeric.To{type}(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Contains("(program.vela:4:", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Fact]
    public void ADefaultValueConvertsTheNumberOfAnArgument()
    {
        const string Source = """
            fn steps(size: Double, count: Int = Int(1.0 / size)) -> Int { return count * 3; }
            fn main() -> Void { print($"{steps(0.02)}"); }
            """;
        Assert.DoesNotContain("VelaNumeric.ToInt(", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("150", GeneratedProgram.RunBothWays(Source).Trim());
    }

    // The compiler can know the only result of an expression that still has to run, because it changes something or fails.
    [Theory]
    [InlineData("Int(Double(next() * 0))", "called;0")]
    [InlineData("Int(Double(next() & 0))", "called;0")]
    [InlineData("UInt(Float(next() % 1))", "called;0")]
    [InlineData("Int(Double(next() * 0) + 2.5)", "called;2")]
    [InlineData("Int(math.sqrt(Double(next() * 0)))", "called;0")]
    [InlineData("Int(Double(if next() > 0 { 3 } else { 3 }))", "called;3")]
    [InlineData("Int(Double(items.remove_at(0) * 0)) + items.count", "0")]
    [InlineData("Int(Double(items[one] * 0))", "Index")]
    [InlineData("Int(Double((7 / (one - 1)) * 0))", "Int division by zero")]
    [InlineData("Long(Double(LAST + one))", "Int addition")]
    [InlineData("Long(Double(Int(5000000000L * Long(one))))", "conversion to Int")]
    [InlineData("Long(Double(Int(BIG)))", "conversion to Int")]
    public void AnExpressionWithOnlyOneResultStillRuns(string expression, string expected)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            include vela.core.math as math;
            const LAST: Int = 2147483647;
            const BIG: Long = 5000000000L;
            fn next() -> Int { print("called"); return 5; }
            fn main() -> Void {
                let one = 1;
                let items = List<Int>(); items.append(4);
                try { print($"{{{expression}}}"); } catch VelaRuntimeException error { print(error.message); }
            }
            """);
        Assert.Contains(expected, output.ReplaceLineEndings(";"), StringComparison.Ordinal);
    }

    // Half of the distance between two numbers of type Float: a Double in the middle would round them twice.
    [Theory]
    [InlineData("9007199791611905L", "Long(Float(number))", "9007200328482816")]
    [InlineData("1152921573326323713L", "Long(Float(number))", "1152921642045800448")]
    [InlineData("1152921573326323713L", "Long(-Float(number) * 2.0f)", "-2305843284091600896")]
    [InlineData("1152921573326323713L", "Long(Double(number))", "1152921573326323712")]
    [InlineData("16777217L", "Long(Float(number))", "16777216")]
    public void ALongThatTheCompilerKnowsIsRoundedOnce(string number, string expression, string expected)
    {
        var source = $$"""fn main() -> Void { let number: Long = {{number}}; print($"{{{expression}}}"); }""";
        Assert.DoesNotContain("VelaNumeric.ToLong(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.Equal(expected, GeneratedProgram.RunBothWays(source).Trim());
    }

    [Theory]
    [InlineData("count")]
    [InlineData("count & 3")]
    [InlineData("changing")]
    public void AWholeNumberWithSeveralValuesIsConvertedWhenTheProgramRuns(string number)
    {
        var source = $$"""
            include vela.core.env as env; fn main() -> Void {
                let count = env.argument_count() + 6;
                var changing = 1;
                for step in 0..count { changing = step; }
                print($"{Int(Double({{number}}) * 1.5)}");
            }
            """;
        Assert.Contains("VelaNumeric.ToInt(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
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
