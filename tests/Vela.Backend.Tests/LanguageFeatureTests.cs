using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class LanguageFeatureTests
{
    [Fact]
    public async Task LogicalOperatorsShortCircuitAndFollowCPrecedence()
    {
        var lines = await RunAsync("""
            fn touch(result: Bool) -> Bool {
                print("evaluated");
                return result;
            }

            fn main() -> Void {
                let age: Int = 20;
                let blocked: Bool = false;
                print(age >= 18 && !blocked);
                print(false && touch(true));
                print(true || touch(false));
                print(false || touch(true));
                print(true || false && false);
                print(!(age == 20) || age < 30 && !blocked);
                if age > 65 || age < 18 {
                    print("discount");
                } else if !blocked && age != 0 {
                    print("regular");
                }
            }
            """);

        // touch runs only for `false || touch(true)`: the other two calls are short-circuited.
        Assert.Equal(["True", "False", "True", "evaluated", "True", "True", "True", "regular"], lines);
    }

    [Fact]
    public async Task RemainderAndCompoundAssignmentEvaluateTargetsOnce()
    {
        var lines = await RunAsync("""
            class Counter(start: Int) {
                var value: Int = start;

                fn bump() -> Int {
                    self.value += 1;
                    return self.value;
                }
            }

            fn pick(label: Text, index: Int) -> Int {
                print(label);
                return index;
            }

            fn main() -> Void {
                var total: Int = 10;
                total += 5;
                total -= 3;
                total *= 4;
                total /= 6;
                total %= 5;
                print(total);

                var values = List<Int>();
                values.append(1);
                values.append(2);
                values[pick("index-evaluated", 1)] += 40;
                print(values[1]);

                var name: Text = "Ve";
                name += "la";
                print(name);

                var ages = HashMap<Text, Int>();
                ages["ada"] = 35;
                ages["ada"] += 1;
                print(ages["ada"]);

                let counter = Counter(41);
                print(counter.bump());
                print(17 % 5);
                print(-17 % 5);
                let divisor: Int = 4;
                print(10 % divisor);
                print(7.5 % 2.0);
            }
            """);

        Assert.Equal(["3", "index-evaluated", "42", "Vela", "36", "42", "2", "-2", "2", "1.5"], lines);
    }

    [Fact]
    public async Task NumericLiteralsCarryTheirTypes()
    {
        var lines = await RunAsync("""
            fn main() -> Void {
                let mask: Int = 0xFF;
                let flags: Int = 0b1010;
                let population: Long = 8_100_000_000L;
                let limit: UInt = 4_000_000_000u;
                let tiny: Double = 2.5e-3;
                let ratio: Float = 0.5f;
                let price: Decimal = 19.99m;
                let offset: Long = -40L;
                print(mask + flags);
                print(population + offset);
                print(limit);
                print(tiny * 1_000.0);
                print(ratio * 4.0f);
                print(price * 3);
            }
            """);

        Assert.Equal(["265", "8099999960", "4000000000", "2.5", "2", "59.97"], lines);
    }

    [Theory]
    [InlineData("let big: Int = 3000000000;", "Add an 'L' suffix for a Long literal, for example 3000000000L.")]
    [InlineData("let big: UInt = 5_000_000_000u;", "Use an 'L' suffix for a Long literal.")]
    public void OutOfRangeIntegerLiteralsSuggestASuffix(string statement, string help)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "literal.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3008" && diagnostic.Help == help);
    }

    [Theory]
    [InlineData("let fixed: Int = 1; fixed += 1;", "VEL3004")]
    [InlineData("var total: Int = 1; let copy: Int = (total += 1);", "VEL3031")]
    [InlineData("var label: Text = \"a\"; label -= \"b\";", "VEL3002")]
    public void CompoundAssignmentReportsInvalidUses(string statements, string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statements} }}", "compound.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == code);
    }

    [Fact]
    public void RemainderConstantsFoldAndCompoundOperatorsReportTheirLocation()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn main() -> Void {
                var total: Int = 17 % 5;
                total %= 2;
                print(total);
            }
            """, "remainder.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("int total = 2;", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("total = VelaNumeric.Remainder(total, 2, \"remainder.vela:3:11\");", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("print(1 && true);", "Operator '&&' requires Bool operands, but found Int.")]
    [InlineData("print(!5);", "Operator '!' requires Bool operands, but found Int.")]
    public void LogicalOperatorsRequireBoolOperands(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "logical.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3002" && diagnostic.Message == message);
    }

    [Fact]
    public void SingleAmpersandSuggestsTheLogicalOperator()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { print(true & false); }", "bitwise.vela"));

        var diagnostic = Assert.Single(compilation.Diagnostics, static item => item.Code == "L001");
        Assert.Contains("'&&'", diagnostic.Help, StringComparison.Ordinal);
    }

    internal static async Task<string[]> RunAsync(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "feature.vela"));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));

        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new VelaBuildService(RuntimeProjectPath()).WriteSourceProject(
                compilation,
                new BuildOptions("FeatureProgram", directory, Mode: ExecutableMode.FrameworkDependent));
            var result = await VelaBuildService.RunGeneratedProjectAsync(project);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            return result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static string RuntimeProjectPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Vela.Runtime", "Vela.Runtime.csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Unable to locate the Vela runtime project.");
    }
}
