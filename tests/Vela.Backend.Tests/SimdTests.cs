using System.Globalization;
using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Checks the types and the functions of <c>vela.core.simd</c> in programs.</summary>
public sealed class SimdTests
{
    private const string Declarations = """
        include vela.core.simd;

        record Body { place: Double4; speed: Double4; }
        struct Box { var low: Double4; var high: Double4; }
        enum Move { Stay, By(change: Double4) }
        fn move<T>(value: T) -> T { return value; }

        """;

    // What each program declares before its line.
    private const string Values = """
        let a = simd.of(1.0, 2.0, 3.0, 4.0);
        let b = simd.repeat(2.0);
        let values = Array<Double>(6);
        for i in 0..6 { values[i] = Double(i); }
        let list = [5.0, -1.0, 7.5, 2.0, 9.0];
        let mask = simd.less(a, b);

        """;

    [Theory]
    [InlineData("a + b * a", "Double4(3, 6, 9, 12)")]
    [InlineData("(a - 1) / 2.0", "Double4(0, 0.5, 1, 1.5)")]
    [InlineData("12 / a - -a", "Double4(13, 8, 7, 7)")]
    [InlineData("- -a", "Double4(1, 2, 3, 4)")]
    [InlineData("a == simd.of(1.0, 2.0, 3.0, 4.0)", "True")]
    [InlineData("a != b", "True")]
    [InlineData("simd.sum(a)", "10")]
    [InlineData("simd.sum(values) + simd.sum(list)", "37.5")]
    [InlineData("simd.dot(a, b) + simd.dot(a, 1)", "30")]
    [InlineData("simd.dot(values, values) + simd.dot(list, list)", "222.25")]
    [InlineData("simd.get(a, 2)", "3")]
    [InlineData("simd.read(values, 2)", "Double4(2, 3, 4, 5)")]
    [InlineData("simd.read(list, 1)", "Double4(-1, 7.5, 2, 9)")]
    [InlineData("simd.min(a, 2.5)", "Double4(1, 2, 2.5, 2.5)")]
    [InlineData("simd.max(b, a)", "Double4(2, 2, 3, 4)")]
    [InlineData("simd.sqrt(simd.abs(-a * a))", "Double4(1, 2, 3, 4)")]
    [InlineData("simd.floor(a / 2.0)", "Double4(0, 1, 1, 2)")]
    [InlineData("mask", "Mask4(True, False, False, False)")]
    [InlineData("!mask & simd.less_or_equal(a, 3.0) | simd.equal(a, 1)", "Mask4(True, True, True, False)")]
    [InlineData("simd.select(mask, a, 0)", "Double4(1, 0, 0, 0)")]
    [InlineData("simd.select(mask, a / 0.0, b)", "Double4(Infinity, 2, 2, 2)")]
    [InlineData("$\"{simd.any(mask)} {simd.all(mask)} {simd.count(mask)}\"", "True False 1")]
    [InlineData("$\"{simd.smallest(list).value} {simd.largest(values).value} {simd.largest(List<Double>()).has_value}\"", "-1 5 False")]
    [InlineData("Body(a, b).place + move(b)", "Double4(3, 4, 5, 6)")]
    [InlineData("Body(a, b) == Body(a, b)", "True")]
    [InlineData("[a, b].map(fn(item: Double4) -> Double { return simd.sum(item); })[1]", "8")]
    [InlineData("(if simd.any(mask) { a } else { b })", "Double4(1, 2, 3, 4)")]
    public void AnExpressionGivesTheSameResultBothWays(string expression, string expected) =>
        Assert.Equal(expected, RunBothWays($"print({expression});"));

    [Theory]
    [InlineData("print(simd.read(values, 3));", "Index 6 is outside the valid range [0, 5] for length 6.")]
    [InlineData("print(simd.read(list, -1));", "Index -1 is outside the valid range [0, 4] for length 5.")]
    [InlineData("simd.write(values, 9, a);", "Index 9 is outside the valid range [0, 5] for length 6.")]
    [InlineData("print(simd.get(a, 4));", "Index 4 is outside the valid range [0, 3] for length 4.")]
    [InlineData("print(simd.sum(a / 0));", "Invalid arithmetic operation 'sum of a number that is infinite or undefined'.")]
    [InlineData("simd.write(values, 0, simd.sqrt(-a));", "Invalid arithmetic operation 'write of a number that is infinite or undefined'.")]
    [InlineData("print(simd.sum(a / (a / 0)));", "Invalid arithmetic operation 'sum of a number that is infinite or undefined'.")]
    [InlineData("print(simd.dot(list, [1.0]));", "dot requires two collections of equal length.")]
    [InlineData("let x = values[1] * 1e308 * 10.0; simd.write(values, 0, a * x);", "Arithmetic overflow during 'Double multiplication'.")]
    public void AFailureNamesItsReasonAndChangesNothing(string statement, string expected)
    {
        var output = RunBothWays($"try {{ {statement} }} catch VelaRuntimeException error {{ print($\"{{error.message}} {{simd.read(values, 0)}}\"); }}");
        Assert.StartsWith(expected + " (", output, StringComparison.Ordinal);
        Assert.EndsWith(") Double4(0, 1, 2, 3)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueCanBeInEveryPlace() => Assert.Equal(
        "Double4(2, 3, 4, 5) Double4(0, 0, 0, 0) Double4(3, 4, 5, 6) Double4(3, 4, 5, 6) Double4(1, 2, 3, 4) 12 Double4(4, 8, 12, 16) 14",
        RunBothWays("""
            var box = Box(a, b);
            box.low += 1.0;
            let cells = Array<Double4>(2);
            cells[1] = a;
            cells[1] += b;
            let items = List<Double4>();
            items.append(box.low);
            items[0] = items[0] + 1;
            let step = Move.By(a);
            var moved = b;
            match step { case By(change) { moved = change; } case Stay { } }
            var kept = a;
            let grow = fn() -> Double { kept = kept * 2; return simd.get(kept, 2); };
            let grown = grow() + 0.0;
            let maybe = some<Double4>(kept * 2.0);
            let (first, _) = (simd.sum(b) + simd.sum(values) - 9.0, a);
            print($"{box.low} {cells[0]} {cells[1]} {items[0]} {moved} {grown * 2.0} {maybe.value} {first}");
            """));

    [Fact]
    public void AWriteChangesWhatTheNextLineReads() => Assert.Equal("1 5 13 7 8 8", RunBothWays("""
            for i in 0..3 {
                let before = values[i];
                simd.write(values, i, simd.read(values, i) + before);
                values[i] += values[i + 1];
            }
            print($"{values[0]} {values[1]} {values[2]} {values[3]} {values[4]} {values[5]}");
            """));

    [Theory]
    [InlineData("print(a < b);", "VEL3002", "simd.less")]
    [InlineData("print(a % b);", "VEL3002", "Operator '%' cannot be applied to Double4 and Double4.")]
    [InlineData("print(a + \"x\");", "VEL3002", "Operator '+' cannot be applied to Double4 and Text.")]
    [InlineData("print(a + 1.5m);", "VEL3002", "Decimal")]
    [InlineData("print(mask ^ mask);", "VEL3002", "Mask4")]
    [InlineData("print(!a);", "VEL3002", "Double4")]
    [InlineData("print(-mask);", "VEL3002", "Mask4")]
    [InlineData("if mask { print(1); }", "VEL3002", "Mask4")]
    [InlineData("print(simd.sum([1, 2]));", "VEL3002", "List<Int>")]
    [InlineData("print(simd.sum(values, 1));", "VEL3006", "expects 1 argument")]
    [InlineData("print(simd.dot(values, list));", "VEL3002", "List<Double>")]
    [InlineData("print(simd.read(a, 0));", "VEL3002", "Double4")]
    [InlineData("print(simd.cube(a));", "VEL3005", "cube")]
    [InlineData("let map = HashMap<Double4, Int>(); map[a] = 1;", null, "Double4")]
    [InlineData("print(json.serialize(Body(a, b)));", "VEL3045", "Double4")]
    [InlineData("parallel.for_each(0..2, fn(i: Int) -> Void { simd.write(values, i, a); });", "VEL3054", "values")]
    public void AMistakeIsAnError(string statement, string? code, string text)
    {
        var program = "include vela.core.json;\ninclude vela.core.parallel;\n" + Program(statement);
        var errors = Errors(program);
        Assert.NotEmpty(errors);
        Assert.Contains(errors, error => (code is null || error.Code == code) && $"{error.Message} {error.Help}".Contains(text, StringComparison.Ordinal));
    }

    [Fact]
    public void AParallelLoopCanWriteTheRowOfItsIteration()
    {
        var output = GeneratedProgram.RunBothWays("include vela.core.parallel;\n" + Program("""
            let rows = parallel.map(0..9, fn(i: Int) -> Array<Double> { return Array<Double>(8); });
            parallel.for_each(0..9, fn(i: Int) -> Void {
                for x in 0..8 step 4 { simd.write(rows[i], x, a * Double(i) + Double(x)); }
            });
            print(parallel.sum(rows, fn(row: Array<Double>) -> Double { return simd.sum(row) + simd.dot(simd.read(row, 4), b) + simd.sum(simd.repeat(simd.get(a, 0))); }));
            """));
        Assert.Equal(720 + 144 + 720 + 288 + 36, double.Parse(output, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ATypeOfTheProgramKeepsItsName() => Assert.Equal("Double4 { a = 1 }", GeneratedProgram.RunBothWays("""
            record Double4 { a: Int; }
            fn main() -> Void { print(Double4(1)); }
            """).TrimEnd());

    private static string Program(string statement) => $"{Declarations}fn main() -> Void {{\n{Values}{statement}\n}}\n";

    private static string RunBothWays(string statement) => GeneratedProgram.RunBothWays(Program(statement)).TrimEnd();

    private static Diagnostic[] Errors(string program) =>
        [.. VelaCompiler.Compile(new SourceText(program, "simd.vela")).Diagnostics.Where(static item => item.Severity == DiagnosticSeverity.Error)];
}
