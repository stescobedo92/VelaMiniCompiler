using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class KeptElementsTests
{
    private const string Kept = "__velaKept";

    [Fact]
    public void RandomLoopsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomLoops.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.Contains(Kept, GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TheDistanceBetweenTwoListsKeepsTheElementsOfBothRows()
    {
        const string source = """
            fn distance(a: Array<Int>, b: Array<Int>, n: Int) -> Int {
                var previous = Array<Int>(n + 1);
                var current = Array<Int>(n + 1);
                for j in 0..=n { previous[j] = j; }
                for i in 1..=n {
                    current[0] = i;
                    for j in 1..=n {
                        var cost = previous[j - 1];
                        if a[i - 1] != b[j - 1] { cost += 1; }
                        if previous[j] + 1 < cost { cost = previous[j] + 1; }
                        if current[j - 1] + 1 < cost { cost = current[j - 1] + 1; }
                        current[j] = cost;
                    }
                    let next = previous;
                    previous = current;
                    current = next;
                }
                return previous[n];
            }

            fn main() -> Void {
                let a = Array<Int>(200);
                let b = Array<Int>(200);
                for i in 0..200 { a[i] = i * 7 % 11; b[i] = i * 5 % 13; }
                for n in 0..200 { print(distance(a, b, n)); }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);

        // Both rows, their new elements and the one of the first list. There is one loop that also checks the other indexes
        // before it starts, and another one that checks them in each iteration.
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(2 * 5, Count(generated, "int " + Kept));
        Assert.Equal(6, Count(generated, "VelaNumeric.Smaller("));
    }

    [Theory]
    [InlineData("a[i] += a[i - 1];", true)]
    [InlineData("a[i] = a[i - 1] + 1;", true)]
    [InlineData("let unused = 1; a[i] = a[i - 1] + 1;", true)]
    [InlineData("b[i] = a[i - 1] + a[i] + a[i + 1];", true)]
    [InlineData("let x = a[i]; if x > 3 { b[i] = a[i - 1]; } else { b[i] = 0 - a[i - 1]; }", true)]
    [InlineData("let x = a[i]; if x > 3 && a[i - 1] > 2 { total += 1; }", true)]
    [InlineData("a[i] = a[i - 1]; if a[i] > 5 { break; }", true)]
    [InlineData("a[1 + i] = a[i] + 1;", true)]
    [InlineData("let x = if a[i] > 2 { a[i - 1] } else { b[i] }; total += x;", true)]
    [InlineData("a[i + 1] = i; if i % 2 == 0 { a[i] = 100; } total += a[i];", true)]
    [InlineData("b[a[i] & 3] += a[i - 1];", true)]

    // The next iteration does not read what this one has, or nobody knows which element changes.
    [InlineData("b[i] = a[i];", false)]
    [InlineData("a[i] = a[i + 1];", false)]
    [InlineData("a[i] = a[i - 1] + 1; a[total & 3] = 7;", false)]
    [InlineData("if total > 3 { total += a[i]; } b[i] = a[i - 1];", false)]
    [InlineData("let x = if b[i] > 2 { a[i] } else { 1 }; b[i] = a[i - 1] + x;", false)]
    [InlineData("a[i] = a[i - 1] + 1; if i == 3 { continue; } total += 1;", false)]
    [InlineData("a[i] = a[i - 1] + 1; print(i);", false)]
    [InlineData("a[i] = a[i - 1] + 1; for k in 0..2 { total += k; }", false)]
    [InlineData("a[i] = a[i - 1] + 1; a = b;", false)]
    [InlineData("a[i] = a[i - 5] + 1;", false)]
    public void OnlyLoopsWhoseIterationsShareElementsKeepThem(string body, bool isKept)
    {
        var source = $$"""
            fn run(first: Array<Int>, second: Array<Int>, from: Int, to: Int) -> Void {
                var a = first;
                var b = second;
                var total = 1;
                try {
                    for i in from..to { {{body}} }
                } catch VelaRuntimeException error {
                    print(error.message);
                }
                print($"{total} {a[0]} {b[0]}");
                a = first;
                b = second;
                for x in first { print(x); }
                for x in second { print(x); }
            }

            fn numbers(count: Int, step: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = i * step % 7; }
                return result;
            }

            fn main() -> Void {
                for from in 0..4 {
                    for to in 5..10 {
                        run(numbers(9, 3), numbers(9, 5), from, to);
                        run(numbers(9, 3), numbers(6, 5), from, to);
                        let same = numbers(9, 4);
                        run(same, same, from, to);
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        Assert.Equal(isKept, GeneratedProgram.Generate(source, optimize: true).Contains(Kept, StringComparison.Ordinal));
    }

    [Fact]
    public void AChoiceHasNoJumpWhenEachIterationHasItsOwnValue()
    {
        const string source = """
            include vela.core.math as math;

            fn main() -> Void {
                let limits = [0, 1, -1, 7, 2147483647, -2147483647, -2147483647 - 1];
                var least = 5;
                for x in limits {
                    for y in limits {
                        var low = y;
                        if x < low { low = x; }
                        var high = y;
                        if high <= x { high = x; }
                        let both = math.min(x, y);
                        let most = math.max(x, y);
                        least = math.min(least, x);
                        if y < least { least = y; }
                        print($"{low} {high} {both} {most} {least}");
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Equal(2, Count(generated, "VelaNumeric.Smaller("));
        Assert.Equal(2, Count(generated, "VelaNumeric.Larger("));

        // The smallest number of the whole loop seldom changes, so the processor guesses its jump.
        Assert.Contains("VelaMath.Min(least", generated, StringComparison.Ordinal);
        Assert.Contains("least = y;", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AChoiceReportsItsFailureInTheCondition()
    {
        const string source = """
            fn main() -> Void {
                for x in [1, 2147483647] {
                    try {
                        var low = 10;
                        if x + 1 < low {
                            low = x + 1;
                        }
                        print(low);
                    } catch VelaRuntimeException error {
                        print(error.message);
                    }
                }
            }
            """;
        Assert.Contains("(program.vela:5:18)", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
        Assert.Contains("VelaNumeric.Smaller(", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
