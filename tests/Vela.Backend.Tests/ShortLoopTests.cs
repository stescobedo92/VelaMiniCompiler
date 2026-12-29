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

    // .NET does not repeat a long body.
    [InlineData("for d in 0..4 { var x = at; var y = n; if d == 0 { x += 1; } else if d == 1 { x -= 1; } else if d == 2 { y += 1; } else { y -= 1; } if x >= 0 && x < 9 && y >= 0 && y < 9 { total = total ^ (x + y); } }", false)]

    // The first jump of the body.
    [InlineData("for d in 0..4 { total = total ^ ((at + 3) >> d); }", true)]
    [InlineData("for d in 0..3 { let k = at + d; if k >= 0 && k < cells.length { total = total * 10 + cells[k]; } }", true)]
    [InlineData("for d in 0..3 { if at + d < 0 || cells[at + d] == 2 { continue; } total = total * 10 + d; }", true)]
    [InlineData("for d in 0..3 { real = real * 0.5 + 0.25; }", true)]
    [InlineData("for d in 0..3 { total = total * 10 + d; }", false)]
    [InlineData("for d in 0..3 { total += 2147483000; }", false)]
    [InlineData("for d in 0..3 { total += cells[at + d]; }", false)]
    [InlineData("for d in 0..3 { real = real + reals[at + d]; }", false)]
    [InlineData("for d in 0..3 { let k = cells[at + d]; if k > 2 { total += k; } }", false)]
    [InlineData("for d in 0..2 { total = total ^ cells[(at + d) * width + d]; }", false)]
    [InlineData("for d in 0..3 { real = real + reals[n >> d]; }", false)]
    [InlineData("for d in 0..3 { let k = if d == n { 1 } else { 2 }; total = total * 10 + k; }", true)]
    [InlineData("for d in 0..3 { let k = match d { case 1 => n, default => 2 }; total = total * 10 + k; }", true)]
    [InlineData("for d in 0..3 { match d { case 1 { total = total * 10 + d; } default { total = total * 10; } } }", true)]
    [InlineData("for d in 0..3 { if cells[at + d] > 2 && d > 0 { total += d; } }", false)]
    public void AShortLoopHasItsLimitsInItsHeaderUnlessItStartsWithACheck(string loop, bool isShort)
    {
        var source = $$"""
            fn run(n: Int, cells: Array<Int>, reals: Array<Double>) -> Text {
                var total = 0;
                var real = 0.0;
                let at = n & 7;
                let width = cells.length / 2;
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

    [Theory]
    [InlineData(3, 27, true)]
    [InlineData(3, 28, false)]
    [InlineData(4, 19, true)]
    [InlineData(4, 20, false)]
    public void AShortLoopIsNotLongerThanWhatDotNetRepeats(int iterations, int terms, bool isShort)
    {
        var sum = string.Concat(Enumerable.Repeat(" ^ x", terms));
        var source = $$"""
            fn run(x: Int, n: Int) -> Int { var total = 0; for d in 0..{{iterations}} { if d != n { total = total ^ d{{sum}}; } } return total; }

            fn main() -> Void { print(run(3, 1)); }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isShort, ShortHeader().IsMatch(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void OnlyTheLoopInsideHasItsLimitsInItsHeader()
    {
        const string source = """
            fn run(n: Int) -> Int {
                var total = 0;
                for d in 0..2 { if d != n { for e in 0..3 { if e != n { total += d * 3 + e; } } } }
                return total;
            }

            fn main() -> Void { print(run(0)); print(run(1)); print(run(2)); }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Single(ShortHeader().Matches(GeneratedProgram.Generate(source, optimize: true)));
    }

    [Fact]
    public void ALoopThatStartsWithACheckKnowsWhatWasTrueBeforeIt()
    {
        // The three sums fit from the first value of the total, but not from the last one.
        const string source = """
            fn run(a: Array<Int>) -> Int {
                var total = 2147483644;
                for d in 0..3 { let k = a[d]; if k > 0 { total = total + 1; print(k); } }
                return total;
            }

            fn main() -> Void {
                let a = Array<Int>(3);
                for i in 0..3 { a[i] = i + 1; }
                print(run(a));
            }
            """;
        Assert.EndsWith("2147483647", GeneratedProgram.RunBothWays(source).Trim(), StringComparison.Ordinal);
        Assert.DoesNotContain("(total, 1, ", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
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
