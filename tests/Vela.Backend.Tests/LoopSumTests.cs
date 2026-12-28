using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A sum in a loop that cannot overflow, which needs no check.</summary>
public sealed class LoopSumTests
{
    private const string Header = """
        fn attempt(work: Fn<(), Void>) -> Void {
            try { work(); } catch VelaRuntimeException error { print(error.message); }
        }
        fn numbers(count: Int) -> List<Int> {
            let values = List<Int>();
            for i in 0..count { values.append(i * 1000003 - 700); }
            return values;
        }
        fn longs(count: Int, value: Long) -> Array<Long> {
            let values = Array<Long>(count);
            for i in 0..count { values[i] = value; }
            return values;
        }

        """;

    [Fact]
    public void RandomSumsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 7, options, seed =>
        {
            var source = RandomSums.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var actual = GeneratedProgram.Run(source, optimize: true);
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            Assert.Contains("overflow", expected, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("var total = 0L; for value in values { total += Long(value); }", true)]
    [InlineData("var total = 0L; for value in values { total = total + Long(value); }", true)]
    [InlineData("var total = 10L; for value in values { total -= Long(value) * 3L; }", false)]
    [InlineData("var total = 10L; for value in values { total -= Long(value); }", true)]
    [InlineData("var total = 0; for value in values { total += 1; }", true)]
    [InlineData("var total = 0; for value in values { total += 2; }", false)]
    [InlineData("var total = 1; for value in values { total += 1; }", false)]
    [InlineData("var total = 0; for value in values { total += value; }", false)]
    [InlineData("var total = 0; for i in 0..100 { total += values[i % 3] % 1000; }", true)]
    [InlineData("var total = 0; for i in 0..n { total += i; }", false)]
    [InlineData("var total = 0L; for i in 0..n { total += i; }", true)]
    [InlineData("var total = 0L; for i in 0L..Long(n) { total += i; }", true)]
    [InlineData("var total = 0L; for i in 0..1000 { for value in values { total += Long(value % 100); } }", true)]
    [InlineData("var total = 0L; for one in values { for two in values { total += Long(one % 7 + two % 7); } }", false)]
    [InlineData("var total = 0L; for value in values { if value % 2 == 0 { total += Long(value); } else { total += 1L; } }", false)]
    [InlineData("var total = 0L; for value in values { total = Long(value); total += 1L; }", true)]
    [InlineData("var total = 0L; for value in values { total = 1L - total; }", false)]
    [InlineData("var total = 0L; var i = 0; while i < n { total += Long(values[0]); i += 1; }", false)]
    [InlineData("var total = 0L; for value in values { if value == 5 { continue; } total += Long(value); if value > 9000000 { break; } }", true)]
    [InlineData("var total = 9223372036854775807L; for value in values { total += Long(value); }", false)]
    public void OnlyASumThatFitsHasNoCheck(string statement, bool isProven)
    {
        var source = Header + $$"""
            fn work(values: List<Int>, n: Int) -> Void {
                {{statement}}
                print(total);
            }
            fn main() -> Void { attempt(fn() -> Void { work(numbers(9), 9); }); }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        var lines = code.Split('\n').Where(static line => line.TrimStart().StartsWith("total = ", StringComparison.Ordinal) && line.Contains("total ", StringComparison.Ordinal) | line.Contains("(total,", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(lines);
        Assert.Equal(isProven, !lines.Any(static line => line.Contains("VelaNumeric.", StringComparison.Ordinal) || line.Contains("VelaChecked.", StringComparison.Ordinal)));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void TheLimitIsKnownAfterTheLoop()
    {
        const string source = Header + """
            fn work(first: List<Int>, second: List<Int>) -> Long {
                var total = 0L;
                var count = 0;
                for value in first { total += Long(value); count += 1; }
                for value in second { total += Long(value); }
                return total + Long(count);
            }
            fn main() -> Void { print(work(numbers(9), numbers(4))); }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains("return (total + ((long)(count)));", code, StringComparison.Ordinal);
        Assert.Equal("41991035" + Environment.NewLine, GeneratedProgram.RunBothWays(source));
    }

    [Fact]
    public void AValueOutsideTheLimitsStillFails()
    {
        var output = GeneratedProgram.RunBothWays(Header + """
            fn from(start: Int, values: List<Int>) -> Int {
                var total = start;
                for value in values { total += 1; }
                return total;
            }
            fn near(values: List<Int>) -> Int {
                var total = 2147483645;
                for value in values { total += 1; }
                return total;
            }
            fn hidden(values: List<Int>) -> Long {
                var total = 0L;
                for value in values {
                    var total = 9223372036854775800L;
                    total += Long(value);
                    print(total);
                }
                return total;
            }
            fn restarted(values: List<Int>) -> Int {
                var last = 0;
                for i in 0..3 {
                    var total = 2147483640;
                    for value in values { total += i; }
                    last = total;
                }
                return last;
            }
            fn main() -> Void {
                attempt(fn() -> Void { print(from(2147483640, numbers(7))); });
                attempt(fn() -> Void { print(from(2147483640, numbers(8))); });
                attempt(fn() -> Void { print(near(numbers(2))); });
                attempt(fn() -> Void { print(near(numbers(3))); });
                attempt(fn() -> Void { print(hidden(numbers(3))); });
                attempt(fn() -> Void { print(restarted(numbers(3))); });
                attempt(fn() -> Void { print(restarted(numbers(4))); });
            }
            """);
        Assert.Equal(4, output.Split("overflow", StringSplitOptions.None).Length - 1);
        Assert.Contains("2147483647", output, StringComparison.Ordinal);
    }

    [Fact]
    public void LoopsWithoutLimitsProveNothing()
    {
        const string source = Header + """
            fn nested(from: Long, to: Long) -> Long {
                var total = 0L;
                for i in from..to { for j in from..to { total += 4611686018427387904L; } }
                return total;
            }
            fn once(from: Long, to: Long) -> Long {
                var total = 0L;
                for i in from..to { total += 4611686018427387904L; }
                return total;
            }
            fn main() -> Void {
                attempt(fn() -> Void { print(nested(0L, 1L)); });
                attempt(fn() -> Void { print(nested(0L, 2L)); });
                attempt(fn() -> Void { print(once(0L, 2L)); });
            }
            """;
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Equal(2, output.Split("overflow", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void ALoopWithoutIterationsLeavesTheVariableAsItWas()
    {
        const string source = Header + """
            fn move(start: Int, end: Int) -> Int {
                var pos = start;
                if pos < 0 { return 0; }
                for i in pos..100 { pos += 1; }
                return pos + 1000;
            }
            fn back(start: Int) -> Int {
                var limit = start;
                if limit > 200 { return 0; }
                for i in 100..limit { limit -= 1; }
                return limit - 1000;
            }
            fn main() -> Void {
                attempt(fn() -> Void { print(move(2147483647, 100)); });
                attempt(fn() -> Void { print(move(-5, 100)); });
                attempt(fn() -> Void { print(back(-2147483648)); });
                attempt(fn() -> Void { print(back(107)); });
            }
            """;
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Equal(2, output.Split("overflow", StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData("return x % 7L + add;", true)]
    [InlineData("if x > 5L { return 1L; } return -2147483648L;", true)]
    [InlineData("if x > 5L { return 1L; } return -2147483649L;", false)]
    [InlineData("if x > 5L { return 1L; } return x;", false)]
    [InlineData("return x * 3L;", false)]
    [InlineData("return x % 7L + big;", false)]
    [InlineData("let half = x / 4294967296L; return half;", true)]
    public void AFunctionValueSaysWhetherItsResultsAreSmall(string body, bool isSmall)
    {
        var source = Header + $$"""
            fn apply(values: Array<Long>, work: Fn<(Long), Long>) -> Long {
                var total = 0L;
                for value in values { total += work(value); }
                return total;
            }
            fn main() -> Void {
                let big = Long(numbers(3).count) * 1000000000000L;
                for i in 0..3 {
                    let add = Long(i);
                    attempt(fn() -> Void { print(apply(longs(4, 9L), fn(x: Long) -> Long { {{body}} })); });
                    print(apply(longs(4, 9L), fn(x: Long) -> Long { {{body}} }));
                }
                print(big);
            }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains(".IsSmall ? total + work.Invoke(value) : VelaChecked.Add(total, work.Invoke(value)", code, StringComparison.Ordinal);
        Assert.Equal(isSmall, code.Contains("static bool IsSmall => true;", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionValueWithLargeResultsStillFails()
    {
        var output = GeneratedProgram.RunBothWays(Header + """
            fn apply(values: Array<Long>, work: Fn<(Long), Long>) -> Long {
                var total = 0L;
                for value in values { total += work(value); }
                return total;
            }
            fn started(values: Array<Long>, start: Long, work: Fn<(Long), Long>) -> Long {
                var total = start;
                for value in values { total += work(value); }
                return total;
            }
            fn direct(values: Array<Long>) -> Void {
                try { print(apply(values, fn(x: Long) -> Long { return x + 1L; })); } catch VelaRuntimeException error { print(error.message); }
                try { print(started(values, 9223372036854775806L, fn(x: Long) -> Long { return x % 2L; })); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                direct(longs(1, 4611686018427387903L));
                direct(longs(2, 4611686018427387903L));
            }
            """);
        Assert.Equal(2, output.Split("overflow", StringSplitOptions.None).Length - 1);
        Assert.Contains("4611686018427387904", output, StringComparison.Ordinal);
        Assert.Contains("9223372036854775807", output, StringComparison.Ordinal);
    }
}
