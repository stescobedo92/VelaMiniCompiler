using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Conditions on several elements, which have one jump when all of them exist.</summary>
public sealed class FlatConditionTests
{
    // Only the version of a loop without these jumps remembers how the condition ends.
    private const string FlatCondition = ".Ends(";

    [Fact]
    public void RandomConditionsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomScans.Create(seed, hasConditions: true);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.Contains(FlatCondition, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("!p[k] && !q[row + k] && !r[k + 1]", true)]
    [InlineData("p[k] || q[k] || r[k]", true)]
    [InlineData("a[k] > 3 && b[k] < x && a[k + 1] != 0", true)]
    [InlineData("a[k] > 3 && (b[k] < x || p[k]) && k > 1", true)]
    [InlineData("a[row] > 3 && b[k] < x && p[k] && q[k]", true)]
    [InlineData("p[k] && q[k] && r[total]", true)]

    // The sum can overflow although the index is in the array.
    [InlineData("p[k] && q[k] && r[row + k - row]", true)]

    // The first operands have one jump, and the others keep theirs.
    [InlineData("p[k] && q[k] && r[k] && a[k] > 1 && b[k] > 1", true)]
    [InlineData("p[k] && q[k] && r[k] && a[k] / x > 1", true)]
    [InlineData("p[k] && q[k] && r[k] && a[k] < check(k)", true)]

    // Too few elements to pay for reading all of them.
    [InlineData("p[k] && q[k]", false)]
    [InlineData("p[k] && q[k] && x > 1", false)]

    // The elements can be far away, their indexes have too many operations, or something else can fail.
    [InlineData("p[k] && q[k] && a[a[k]] > 1", false)]
    [InlineData("p[k] && q[k] && r[k * 2]", false)]
    [InlineData("p[k + row - 1] && q[k + row - 1] && r[k]", false)]
    [InlineData("a[k] < 3 && b[k] < 3 && list[k] < 3", false)]
    [InlineData("p[k] && a[k] / x > 1 && q[k] && r[k]", false)]
    public void OnlyConditionsOnElementsHaveOneJump(string condition, bool isFlat)
    {
        var source = $$"""
            fn check(value: Int) -> Int {
                print(value);
                return value;
            }

            fn run(p: Array<Bool>, q: Array<Bool>, r: Array<Bool>, a: Array<Int>, b: Array<Int>, list: List<Int>, row: Int, x: Int) -> Text {
                var total = 0;
                for k in 0..p.length {
                    if {{condition}} { total += 1; print(k); }
                }
                return $"{total}";
            }

            fn flags(size: Int, step: Int) -> Array<Bool> {
                let result = Array<Bool>(size);
                for k in 0..size { result[k] = k * step % 5 < 2; }
                return result;
            }

            fn numbers(size: Int, step: Int) -> Array<Int> {
                let result = Array<Int>(size);
                for k in 0..size { result[k] = k * step % 7; }
                return result;
            }

            fn main() -> Void {
                let list = List<Int>();
                for size in 0..20 {
                    for more in 0..3 {
                        for row in [0, 1, -1, 2147483647, -2147483647 - 1] {
                            try {
                                print(run(flags(size, 2), flags(size + more, 3), flags(size + more, 4), numbers(size + 1, 3), numbers(size, 5), list, row, size / 2));
                            } catch VelaRuntimeException error {
                                print(error.message);
                            }
                        }
                    }
                    list.append(size % 4);
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isFlat, GeneratedProgram.Generate(source, optimize: true).Contains(FlatCondition, StringComparison.Ordinal));
    }

    [Fact]
    public void AConditionOutsideALoopKeepsItsJumps()
    {
        const string source = """
            fn run(a: Array<Int>, k: Int) -> Bool {
                return a[k] > 0 && a[k + 1] > 1 && a[k + 2] > 2;
            }

            fn main() -> Void {
                let a = Array<Int>(9);
                for k in 0..9 { a[k] = k; }
                for k in 0..7 { print(run(a, k)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.DoesNotContain(FlatCondition, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("r[NONE]")]
    [InlineData("r[k + (BIG + BIG)]")]
    [InlineData("r[k + BIG]")]
    [InlineData("r[k - NONE]")]
    public void AnIndexWithAConstantFailsWhereItDid(string element)
    {
        var source = $$"""
            const NONE = -1;
            const BIG = 2000000000;

            fn run(p: Array<Bool>, q: Array<Bool>, r: Array<Bool>) -> Int {
                var total = 0;
                for k in 0..p.length {
                    if p[k] && q[k] && {{element}} { total += 1; }
                    print(k);
                }
                return total;
            }

            fn main() -> Void {
                for start in 0..4 {
                    let p = Array<Bool>(6);
                    let q = Array<Bool>(6);
                    let r = Array<Bool>(8);
                    for k in start * 2..6 { p[k] = true; q[k] = k > 1; r[k] = k % 2 == 0; }
                    try {
                        print(run(p, q, r));
                    } catch VelaRuntimeException error {
                        print(error.message);
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AnOperandWithoutElementsKeepsItsJump()
    {
        const string source = """
            fn run(me: Int, p: Array<Bool>, q: Array<Bool>, r: Array<Bool>) -> Int {
                var total = 0;
                for k in 0..p.length {
                    if k != me && p[k] && q[k] && r[k] { total += 1; }
                }
                return total;
            }

            fn main() -> Void {
                let p = Array<Bool>(300);
                let q = Array<Bool>(300);
                let r = Array<Bool>(300);
                for k in 0..300 { p[k] = k * k % 5 < 3; q[k] = k * k % 7 < 4; r[k] = k * k % 11 < 7; }
                for me in 0..300 { print(run(me, p, q, r)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Contains("((k != me) && ((__velaForecast0.IsSettled || __velaForecast0.Ends(0, !__velaItems0[k],", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void AVeryLongConditionIsNotLookedAtOncePerOperator()
    {
        var tests = string.Join(" && ", Enumerable.Range(0, 400).Select(static index => $"a[k] != {index.ToString(CultureInfo.InvariantCulture)}"));
        var source = $$"""
            fn main() -> Void {
                let a = Array<Int>(3);
                var total = 0;
                for k in 0..3 { if {{tests}} { total += 1; } }
                print(total);
            }
            """;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotContain(FlatCondition, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
    }
}
