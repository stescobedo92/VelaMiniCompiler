using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Vela.Backend.Tests;

public sealed partial class RangeComparisonTests
{
    [Fact]
    public void EveryPairOfLimitsGivesTheSameResult()
    {
        string[] limits = ["-2147483647", "-3", "0", "4", "2147483647"];
        CheckPairs("Int", limits, "-2147483647 - 1");
        CheckPairs("Long", ["-9223372036854775807L", "-3L", "0L", "4L", "9223372036854775807L"], "-9223372036854775807L - 1L");
    }

    private static void CheckPairs(string type, string[] limits, string least)
    {
        // Each function has the pairs of one operator.
        var program = new StringBuilder();
        var functions = 0;
        foreach (var join in new[] { "&&", "||" })
        {
            foreach (var first in new[] { "<", "<=", ">", ">=" })
            {
                program.Append(CultureInfo.InvariantCulture, $"fn test{functions++}(x: {type}) -> Text {{\n    var text = \"\";\n");
                foreach (var second in new[] { "<", "<=", ">", ">=" })
                {
                    foreach (var one in limits)
                    {
                        foreach (var other in limits)
                        {
                            program.Append(CultureInfo.InvariantCulture, $"    text += if x {first} {one} {join} x {second} {other} {{ \"1\" }} else {{ \"0\" }};\n");
                        }
                    }
                }

                program.Append("    return text;\n}\n");
            }
        }

        program.Append(CultureInfo.InvariantCulture, $"fn main() -> Void {{\n    for x in [{least}, {string.Join(", ", limits)}, {limits[1]} + {limits[3]}, {limits[3]} - {limits[1]}] {{\n");
        for (var index = 0; index < functions; index++)
        {
            program.Append(CultureInfo.InvariantCulture, $"        print(test{index}(x));\n");
        }

        program.Append("    }\n}\n");
        _ = GeneratedProgram.RunBothWays(program.ToString());

        // Half of the pairs have a start and an end, and more than a third of them are not empty.
        Assert.InRange(CountRanges(GeneratedProgram.Generate(program.ToString(), optimize: true)), 100, 400);
    }

    [Theory]
    [InlineData("x >= 0 && x < a.length")]
    [InlineData("0 <= x && a.length > x")]
    [InlineData("x < a.length && x >= 0")]
    [InlineData("x < 0 || x >= a.length")]
    [InlineData("ready && x > -1 && x <= a.length")]
    [InlineData("ready && (x >= 0 && x < a.length) && ready")]
    [InlineData("ready || x < 2 || x > 5")]
    [InlineData("a[2] >= 2 && a[2] <= x || !(x >= 1 && x <= 3)")]
    public void ARangeWithAKnownEndIsOneComparison(string condition)
    {
        _ = GeneratedProgram.RunBothWays(Program(condition));
        Assert.Equal(1, CountRanges(GeneratedProgram.Generate(Program(condition), optimize: true)));
    }

    [Theory]

    // With a negative end, a number below the start would be inside.
    [InlineData("x >= 0 && x < n")]
    [InlineData("x < 0 || x >= n")]
    [InlineData("x >= n && x < 5")]

    // Two numbers, two starts, or an empty range.
    [InlineData("x >= 0 && n < 5")]
    [InlineData("x >= 0 && x > 2")]
    [InlineData("x >= 0 || x < 5")]
    [InlineData("x >= 5 && x < 5")]
    [InlineData("x >= 5 && x <= 2")]

    // The second comparison only says something about the number when the first one is true.
    [InlineData("x >= 5 && x <= x")]
    [InlineData("x < 5 || x > x")]

    // The end can fail or do something else.
    [InlineData("x >= 0 && x < a[x]")]
    [InlineData("x >= 0 && x < next(a)")]
    [InlineData("x >= 0 && x < (a[x] & 7)")]
    [InlineData("x >= 0 && x < (next(a) & 7)")]
    [InlineData("next(a) >= 0 && next(a) < 5")]
    public void AnyOtherPairHasTwoComparisons(string condition)
    {
        _ = GeneratedProgram.RunBothWays(Program(condition));
        Assert.Equal(0, CountRanges(GeneratedProgram.Generate(Program(condition), optimize: true)));
    }

    private static string Program(string condition) => $$"""
        fn next(a: Array<Int>) -> Int { a[0] += 1; return a[0]; }

        fn run(a: Array<Int>, x: Int, n: Int, ready: Bool) -> Text {
            try {
                if {{condition}} { return $"yes {a[0]}"; }
                return $"no {a[0]}";
            } catch VelaRuntimeException error {
                return error.message;
            }
        }

        fn main() -> Void {
            for x in -2..8 {
                for n in -3..7 {
                    let a = Array<Int>(4);
                    a[2] = n;
                    print($"{run(a, x, n, true)} {run(a, x, n, false)}");
                }
            }
        }
        """;

    private static int CountRanges(string generated) => Range().Count(generated);

    [GeneratedRegex(@"\((uint|ulong)\)[^;]*? (<|<=|>|>=) ([0-9]+U?L?u?|\((uint|ulong)\))")]
    private static partial Regex Range();
}
