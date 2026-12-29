using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

public sealed partial class ShortLoopTests
{
    [Theory]
    [InlineData("for d in -1..=1 { if d == n { total += 5; } else { total = total * 10 + d; } }", true)]
    [InlineData("for d in 0..4 { if d == n { continue; } if d == 3 { break; } total += d; }", true)]
    [InlineData("for d in 1..=2 { for e in 0..3 { if d + e > n { total += d * e; } } }", true)]
    [InlineData("for d in 2147483645..2147483647 { total += d / 2147483640; }", true)]
    [InlineData("for d in 2147483645..=2147483647 { total += d / 2147483640; }", false)]
    [InlineData("for d in 0..5 { total += d; }", false)]
    [InlineData("for d in 3..3 { total += d; }", false)]
    [InlineData("for d in 3..-3 { total += d; }", false)]
    [InlineData("for d in 0..n { total += d; }", false)]
    [InlineData("for d in 0..4 step 2 { total += d; }", false)]
    [InlineData("for d in 0..4 { total = 2147483000 + d; }", true)]

    // The first jump of the body.
    [InlineData("for d in 0..4 { total = total ^ ((at + 3) >> d); }", true)]
    [InlineData("for d in 0..3 { let k = at + d; if k >= 0 && k < cells.length { total = total * 10 + cells[k]; } }", true)]
    [InlineData("for d in 0..3 { if at + d < 0 || cells[at + d] == 2 { continue; } total = total * 10 + d; }", true)]
    [InlineData("for d in 0..3 { real = real + reals[at + d]; }", true)]
    [InlineData("for d in 0..3 { total = total * 10 + d; }", false)]
    [InlineData("for d in 0..3 { total += 2147483000; }", false)]
    [InlineData("for d in 0..3 { total += cells[at + d]; }", false)]
    [InlineData("for d in 0..3 { let k = cells[at + d]; if k > 2 { total += k; } }", false)]
    [InlineData("for d in 0..3 { if cells[at + d] > 2 && d > 0 { total += d; } }", false)]
    public void AShortLoopHasItsLimitsInItsHeaderUnlessItStartsWithACheck(string loop, bool isShort)
    {
        var source = $$"""
            fn run(n: Int, cells: Array<Int>, reals: Array<Double>) -> Text {
                var total = 0;
                var real = 0.0;
                let at = n & 7;
                try {
                    {{loop}}
                } catch VelaRuntimeException error {
                    return $"{total} {real} {error.message}";
                }
                return $"{total} {real}";
            }

            fn main() -> Void {
                let cells = Array<Int>(6);
                let reals = Array<Double>(6);
                for i in 0..6 { cells[i] = i; reals[i] = Double(i) * 0.5; }
                for n in -1..6 { print(run(n, cells, reals)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isShort, ShortHeader().IsMatch(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void ALoopThatStartsWithACheckKnowsNothingFromTheShortOne()
    {
        // The sum has a check in the second loop, because the first one has already used all the numbers that fit.
        const string source = """
            fn run(start: Int, a: Array<Int>) -> Text {
                var total = start;
                try {
                    for d in 0..2 { let k = a[d]; if k > 0 { total += 1; } }
                    for d in 0..2 { let k = a[d + 1]; if k > 0 { total += 1; } }
                } catch VelaRuntimeException error {
                    return $"{total} {error.message}";
                }
                return $"{total}";
            }

            fn main() -> Void {
                let a = Array<Int>(3);
                for i in 0..3 { a[i] = i + 1; }
                for start in 2147483641..2147483647 { print(run(start, a)); }
            }
            """;
        Assert.Contains("overflow", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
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
