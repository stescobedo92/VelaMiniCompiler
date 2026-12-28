using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class LinearIndexTests
{
    // A program that shows an array after a failure, so a test sees everything that has happened before it.
    private const string Show = """
        include vela.core.math as math;

        fn show(a: Array<Int>) -> Void {
            var text = "";
            for x in a { text += $" {x}"; }
            print($"a{text}");
        }

        // Its loop is never a fast one.
        fn numbers(count: Int) -> Array<Int> {
            let result = Array<Int>(count);
            for i in 0..count { result[i % count] = i; }
            return result;
        }


        """;

    [Fact]
    public void RandomTablesGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        _ = Parallel.For(1, 7, options, seed =>
        {
            var source = RandomTables.Create(seed);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var (actual, fastLoops) = WatchedElements.Run(source);
            var name = $"Seed {seed.ToString(CultureInfo.InvariantCulture)}";
            Assert.True(expected == actual, $"{name} gives another result.");
            Assert.True(fastLoops > 100, $"{name} only has {fastLoops.ToString(CultureInfo.InvariantCulture)} fast loops.");
        });
    }

    [Theory]

    // Rows, columns, neighbours and tables that are read from the end.
    [InlineData("for r in 0..3 { for c in 0..4 { s = s * 3 % 1000 + a[r * 4 + c]; } }", 12, "854", 3)]
    [InlineData("for c in 0..4 { for r in 0..3 { s += a[r * 4 + c] * c; } }", 12, "114", 4)]
    [InlineData("for r in 1..3 { for c in 0..4 { a[r * 4 + c] += a[(r - 1) * 4 + c]; } }", 12, "0", 2)]
    [InlineData("for i in 1..7 { a[i - 1] = a[i + 1]; }", 8, "0", 1)]
    [InlineData("for i in 0..8 { s = s * 3 % 1000 + a[7 - i]; }", 8, "324", 1)]
    [InlineData("for i in 0..8 { s = s * 3 % 1000 + a[a.length - 1 - i]; }", 8, "324", 1)]

    // Steps, loops that go down, and the largest number.
    [InlineData("for i in 7..=0 step -1 { s = s * 3 % 1000 + a[i]; }", 8, "324", 1)]
    [InlineData("for i in 0..8 step 3 { s = s * 10 + a[i]; }", 7, "36", 1)]
    [InlineData("for i in 7..0 step -3 { s = s * 10 + a[i]; }", 8, "741", 1)]
    [InlineData("let p = math.max(a.length / 4, 1); for i in 0..8 step p { s = s * 10 + a[i]; }", 8, "246", 1)]
    [InlineData("for i in 2147483640..=2147483647 { s += a[i - 2147483640]; }", 8, "28", 1)]
    [InlineData("for i in 0..8 { a[i + 2147483640 - 2147483640] = 9; }", 8, "0", 1)]

    // Conditions limit the numbers that use an element.
    [InlineData("for i in 0..8 { if i > 0 { s += a[i - 1]; } if i < 7 { s += a[i + 1]; } }", 8, "49", 1)]
    [InlineData("for i in 0..8 { if i == 0 || a[i - 1] % 2 == 0 { s += 1; } }", 8, "5", 1)]
    [InlineData("for i in 0..8 { if !(i == 0 || i >= 7) { s += a[i - 1] * a[i + 1]; } }", 8, "85", 1)]
    [InlineData("for i in 0..8 { if i == 0 { s += 5; } else { s += a[i - 1]; } if i != 7 { s += a[i + 1]; } }", 8, "54", 1)]
    [InlineData("for i in 7..=0 step -1 { if i != 7 && i != 3 { s += a[i + 1]; } if 0 != i { s += a[i - 1]; } }", 8, "45", 1)]
    [InlineData("for i in 0..8 { if i < 1 { continue; } s += a[i - 1]; }", 8, "21", 1)]
    [InlineData("for i in 0..8 { s += if i + 1 < a.length { a[i + 1] } else { 100 }; }", 8, "128", 1)]
    [InlineData("for i in 0..8 { if i > 90 { s += a[i + 50]; } s += a[i]; }", 8, "28", 1)]

    // A variable with an index.
    [InlineData("for r in 0..3 { for c in 0..4 { let k = r * 4 + c; a[k] = a[k] + k; s += a[k]; } }", 12, "132", 3)]
    [InlineData("for i in 0..7 { let k = i + 1; let j = k - 1; s += a[k] - a[j]; }", 8, "7", 1)]

    // While loops.
    [InlineData("var i = 0; while i < a.length { s += a[i]; i += 1; } s = s * 100 + i;", 8, "2808", 1)]
    [InlineData("var i = 7; while i >= 0 && a[i] > 2 { a[i] = 0; i -= 1; } s = i;", 8, "2", 1)]
    [InlineData("var i = 0; var j = 7; while i < j { let t = a[i]; a[i] = a[j]; a[j] = t; i += 1; j -= 1; } s = i * 10 + j;", 8, "43", 1)]
    [InlineData("var i = 0; while i < 7 { s += a[i]; i = i + 2; } s = s * 100 + i;", 8, "1208", 1)]
    [InlineData("var i = -1; while i < 7 { i += 1; if a[i] % 2 == 0 { continue; } s += a[i]; } s = s * 100 + i;", 8, "1607", 1)]
    [InlineData("var i = 0; while true { if i >= 8 { break; } s += a[i]; i += 1; }", 8, "28", 1)]
    [InlineData("var i = 0; while i < 8 { if a[i] == 5 { break; } i += 1; } s = i;", 8, "5", 1)]
    [InlineData("var i = 0; while i < 7 { let k = i + 1; i += 1; s += a[k] * a[i]; }", 8, "140", 1)]
    [InlineData("var i = 0; while i < 8 { if a[i] % 3 == 0 { i += 2; } else { i += 1; } s += 1; } s = s * 100 + i;", 10, "508", 1)]
    [InlineData("var i = 7; while 0 <= i { s = s * 3 % 1000 + a[i]; i -= 1; }", 8, "324", 1)]
    public void ALoopChecksItsIndexesOnce(string body, int count, string result, int fastLoops)
    {
        var output = Run(body, count, fastLoops);
        Assert.StartsWith(result + "\n", output, StringComparison.Ordinal);
    }

    [Theory]

    // The last iterations, the first ones and the ones in the middle fail after the elements before them have changed.
    [InlineData("for i in 0..9 { a[i] = a[i] * 2; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "0 2 4 6 8 10 12 14")]
    [InlineData("for i in 7..=-1 step -1 { a[i] = 0 - i; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "0 -1 -2 -3 -4 -5 -6 -7")]
    [InlineData("for i in -1..8 { a[i] = 9; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; a[i + 1] = 7; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 9")]
    [InlineData("for i in 0..8 { a[7 - i * 2] = 9; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "0 9 2 9 4 9 6 9")]
    [InlineData("for i in 0..8 { if i > 5 { a[i + 1] = 9; } a[i] = 1; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "1 1 1 1 1 1 1 9")]
    [InlineData("for r in 0..3 { for c in 0..4 { a[r * 4 + c] = r; } }", 10, "Index 10 is outside the valid range [0, 9] for length 10.", "0 0 0 0 1 1 1 1 2 2", 2)]

    // An operation overflows, but the index with 64 bits is the one of an element.
    [InlineData("for i in 0..8 { a[i * m - i * m + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i + m + m + m - m - m - m] = 9; }", 8, "Arithmetic overflow during 'Int addition'", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[(i + 2147483644) - 2147483644] = 9; }", 8, "Arithmetic overflow during 'Int addition'", "9 9 9 9 4 5 6 7")]
    [InlineData("for i in 0..8 { let k = i + 2147483644; a[i] = k % 10; }", 8, "Arithmetic overflow during 'Int addition'", "4 5 6 7 4 5 6 7")]
    [InlineData("for i in 0..8 { a[-i * m + i * m + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 3 4 5 6 7")]

    // The product wraps around 64 bits, and gives zero.
    [InlineData("let w = 65536; let q = w * (a.length / 8); for i in 0..8 { a[w * q * w * q + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "0 1 2 3 4 5 6 7")]
    [InlineData("var i = 0; let w = 65536 * (a.length / 8); while i < 8 { a[w * w * w * w * i + i] = 9; i += 1; }", 8, "Arithmetic overflow during 'Int multiplication'", "0 1 2 3 4 5 6 7")]

    // While loops.
    [InlineData("var i = 0; while i < 9 { a[i] = 0 - i; i += 1; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "0 -1 -2 -3 -4 -5 -6 -7")]
    [InlineData("var i = 7; while i >= -1 { a[i] = 9; i -= 1; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 9")]
    [InlineData("var i = 0; while i < 8 { i += 1; a[i] = 9; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "0 9 9 9 9 9 9 9")]
    [InlineData("var i = 2147483640; while i <= 2147483647 { a[i - 2147483640] = 9; i += 1; }", 8, "Arithmetic overflow during 'Int addition'", "9 9 9 9 9 9 9 9")]
    [InlineData("var i = 0; while i < a.length { a[i] = 9; i += 1; if i > 5 { a[i * m] = 1; } }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 6 7")]
    public void AFailureHappensInTheSamePlace(string body, int count, string message, string elements, int fastLoops = 0)
    {
        var output = Run(body, count, fastLoops);
        Assert.StartsWith(message, output, StringComparison.Ordinal);
        Assert.EndsWith($"a {elements}\n", output, StringComparison.Ordinal);
    }

    [Theory]

    // The loop ends before the wrong index, which the test before it cannot know.
    [InlineData("for i in 0..20 { if i == a.length { break; } s += a[i]; }", 8, "28")]
    [InlineData("for i in 0..20 { if a[i] == 6 { s = i; break; } }", 8, "6")]
    [InlineData("for i in 0..9 { if i < i - i + n { s += a[i]; } }", 8, "28")]
    [InlineData("var i = 0; while i < 20 { if a[i] == 6 { break; } i += 1; } s = i;", 8, "6")]
    [InlineData("var i = 9; while i >= 0 && s < 1 { i -= 9; s += a[i] + 1; } s = i;", 8, "0")]

    // Too few iterations.
    [InlineData("for i in 0..n { s += a[i]; }", 1, "0")]
    [InlineData("for i in 0..n { s += a[i]; }", 0, "0")]
    [InlineData("var i = 0; while i < n { s += a[i]; i += 1; }", 1, "0")]
    [InlineData("var i = 5; while i < n { s += a[i]; i += 1; } s = i;", 3, "5")]

    // The array, a name of the index or the counter changes in a way that the program cannot test before.
    [InlineData("var b = a; for i in 0..8 { s += b[i]; if i == 3 { b = numbers(30); } }", 8, "28")]
    [InlineData("var k = 0; for i in 0..8 { s += a[k + i]; if i == 6 { k -= 7; } }", 8, "21")]
    [InlineData("var i = 0; while i < 8 { s += a[i]; i = i * 2 + 1; }", 8, "11")]
    [InlineData("var i = 0; while i < 8 { s += a[i]; if i == 6 { i -= 3; s += 100; } else { i += 1; } if s > 400 { break; } }", 8, "475")]
    [InlineData("var i = 0; while i != 8 { s += a[i]; i += 1; }", 8, "28")]
    [InlineData("var i = 0; var j = 3; while i < j { s += a[i]; i += 1; switch i { case 2 { j += 5; } default { s += 0; } } }", 8, "28")]
    [InlineData("var i = 0; for t in 0..8 { let i = t; s += i; }", 8, "28")]
    public void ALoopThatIsNotSafeKeepsItsChecks(string body, int count, string result)
    {
        var output = Run(body, count, fastLoops: 0);
        Assert.StartsWith(result + "\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ANameCanHideTheVariableOfTheLoop()
    {
        const string Source = Show + """
            fn hide(a: Array<Int>) -> Int {
                var s = 0;
                for i in 0..4 {
                    if a[i] >= 0 {
                        let i = i * 2;
                        s = s * 10 + a[i];
                    }
                    s = s * 10 + a[i];
                }
                var j = 0;
                while j < 4 {
                    if a[j] > 1 {
                        var j = 7;
                        j -= 1;
                        s = (s * 10 + a[j]) % 1000000;
                    }
                    s = (s * 10 + a[j]) % 1000000;
                    j += 1;
                }
                return s;
            }

            fn main() -> Void { print(hide(numbers(8))); }
            """;
        Assert.Equal("16263\n", Run(Source, fastLoops: 1));
    }

    [Fact]
    public void AFunctionValueSeesTheVariables()
    {
        const string Source = Show + """
            fn grow(a: Array<Int>) -> Int {
                var i = 0;
                var k = 0;
                let next = fn() -> Int { i += 1; k += 1; return i; };
                var s = 0;
                while i < a.length { s += a[i]; let _ = next(); }
                for c in 0..4 { s += a[c + k - 8]; let _ = next(); }
                return s;
            }

            fn main() -> Void { print(grow(numbers(8))); }
            """;
        Assert.Equal("40\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AHandlerSeesTheVariablesOfTheIterationThatFails()
    {
        const string Source = Show + """
            fn walk(a: Array<Int>) -> Text {
                var i = 0;
                var s = 0;
                try {
                    while i < 9 { s += 10 / (7 - a[i]); i += 1; }
                } catch VelaRuntimeException error {
                    return $"{i} {s} {error.message}";
                }
                return "none";
            }

            fn main() -> Void { print(walk(numbers(9))); }
            """;
        Assert.StartsWith("7 24 ", Run(Source, fastLoops: 0), StringComparison.Ordinal);
    }

    [Fact]
    public void TheArraysCanBeTheSameOne()
    {
        const string Source = Show + """
            fn add(a: Array<Int>, b: Array<Int>, c: Array<Int>) -> Void {
                for i in 1..7 { a[i] = b[i - 1] + c[i + 1]; }
            }

            fn move(a: Array<Int>, b: Array<Int>) -> Void {
                var i = 0;
                while i < 7 { b[i + 1] = a[i]; i += 1; }
            }

            fn main() -> Void {
                let a = numbers(8);
                add(a, a, a);
                show(a);
                move(a, a);
                show(a);
            }
            """;
        Assert.Equal("a 0 2 5 9 14 20 27 7\na 0 0 0 0 0 0 0 0\n", Run(Source, fastLoops: 2));
    }

    [Fact]
    public void ArraysOfOtherNumbersAndBoolsHaveTheSameLoops()
    {
        const string Source = """
            fn reals(a: Array<Double>, n: Int) -> Double {
                var s = 0.0;
                for r in 1..n { for c in 0..n { a[r * n + c] = a[(r - 1) * n + c] * 0.5 + Double(c); if a[r * n + c] > 1.0 { s += 1.0; } } }
                return s;
            }

            fn longs(a: Array<Long>, n: Int) -> Long {
                var i = n - 1;
                while i > 0 && a[i] >= 0L { a[i - 1] = a[i] + 3L; i -= 1; }
                return a[0];
            }

            fn bools(a: Array<Bool>, n: Int) -> Int {
                var s = 0;
                for i in 0..n - 1 { a[i + 1] = !a[i]; if a[i] { s += i; } }
                return s;
            }

            fn main() -> Void {
                print(reals(Array<Double>(16), 4));
                print(longs(Array<Long>(9), 9));
                print(bools(Array<Bool>(9), 9));
            }
            """;
        Assert.Equal("8\n24\n16\n", Run(Source, fastLoops: 5));
    }

    [Fact]
    public void ALoopCanKeepElementsAndCheckTheOthersOnce()
    {
        const string Source = Show + """
            fn smooth(a: Array<Int>, b: Array<Int>, n: Int) -> Void {
                for i in 1..n - 1 { b[i] = a[i - 1] + a[i] * 2 + a[i + 1]; }
            }

            fn main() -> Void {
                let b = numbers(8);
                smooth(numbers(8), b, 8);
                show(b);
                try { smooth(numbers(7), b, 9); } catch VelaRuntimeException error { print(error.message); }
                show(b);
            }
            """;
        var output = Run(Source, fastLoops: 1);
        Assert.StartsWith("a 0 4 8 12 16 20 24 7\nIndex 7 is outside the valid range [0, 6] for length 7.", output, StringComparison.Ordinal);
        Assert.Contains("__velaKept", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
    }

    /// <summary>Runs a body that computes a number and changes an array, and shows both or the failure.</summary>
    private static string Run(string body, int count, int fastLoops) => Run(Show + $$"""
        fn work(a: Array<Int>, n: Int, m: Int) -> Int {
            var s = 0;
            {{body}}
            return s;
        }

        fn main() -> Void {
            let a = numbers({{count.ToString(CultureInfo.InvariantCulture)}});
            try { print(work(a, a.length, 1000000000)); } catch VelaRuntimeException error { print(error.message); }
            show(a);
        }
        """, fastLoops);

    /// <summary>Checks that a program does the same with the optimizer, and that it starts as many fast loops as expected.</summary>
    private static string Run(string source, int fastLoops)
    {
        var expected = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n");
        var (actual, count) = WatchedElements.Run(source);
        Assert.Equal(expected, actual.ReplaceLineEndings("\n"));
        Assert.Equal(fastLoops, count);
        return expected;
    }
}
