using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

public sealed partial class ShortLoopTests
{
    [Theory]
    [InlineData("for d in -1..=1 { total = total * 10 + d; }", true)]
    [InlineData("for d in 0..4 { if d == n { continue; } if d == 3 { break; } total += d; }", true)]
    [InlineData("for d in 1..=2 { for e in 0..3 { total += d * e; } }", true)]
    [InlineData("for d in 2147483645..2147483647 { total += d - 2147483640; }", true)]
    [InlineData("for d in 2147483645..=2147483647 { total += d - 2147483640; }", false)]
    [InlineData("for d in 0..5 { total += d; }", false)]
    [InlineData("for d in 3..3 { total += d; }", false)]
    [InlineData("for d in 3..-3 { total += d; }", false)]
    [InlineData("for d in 0..n { total += d; }", false)]
    [InlineData("for d in 0..4 step 2 { total += d; }", false)]
    [InlineData("for d in 0..3 { total += 2147483000; }", true)]
    [InlineData("for d in 0..4 { total = 2147483645 + d; }", true)]
    public void AShortLoopHasItsLimitsInItsHeader(string loop, bool isShort)
    {
        var source = $$"""
            fn run(n: Int) -> Text {
                var total = 0;
                try {
                    {{loop}}
                } catch VelaRuntimeException error {
                    return $"{total} {error.message}";
                }
                return $"{total}";
            }

            fn main() -> Void { for n in -1..6 { print(run(n)); } }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isShort, ShortHeader().IsMatch(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void AFunctionKeepsTheNumberOfItsIterationInAShortLoop()
    {
        const string source = """
            fn main() -> Void {
                let works = List<Fn<(), Int>>();
                for d in 0..3 { works.append(fn() -> Int { return d * 10; }); }
                for work in works { print(work()); }
            }
            """;
        Assert.Equal(["0", "10", "20"], GeneratedProgram.RunBothWays(source).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex(@"for \(int __velaRangeValue\d+ = -?\d")]
    private static partial Regex ShortHeader();
}
