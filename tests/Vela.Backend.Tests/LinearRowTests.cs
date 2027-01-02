using System.Globalization;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Tests the loops that read once the rows of a table that is an array of arrays.</summary>
public sealed class LinearRowTests
{
    // The element at (i, j) of a table of numbers is i * 10 + j. None of these loops is a fast one.
    private const string Tables = """
        include vela.core.math as math;

        fn numbers(count: Int, first: Int) -> Array<Int> {
            let result = Array<Int>(count);
            for i in 0..count { result[i % count] = first + i; }
            return result;
        }

        fn table(height: Int, width: Int) -> Array<Array<Int>> {
            let result = Array<Array<Int>>(height);
            for i in 0..height { result[i] = numbers(width, i * 10); }
            return result;
        }

        // A table without its third row.
        fn holed(t: Array<Array<Int>>) -> Array<Array<Int>> {
            let result = Array<Array<Int>>(4);
            result[0] = t[0];
            result[1] = t[1];
            result[3] = t[3];
            return result;
        }

        fn show(t: Array<Array<Int>>) -> Void {
            var text = "";
            for i in 0..t.length {
                text += "|";
                try { for x in t[i] { text += $" {x}"; } } catch VelaRuntimeException error { text += $" {error.message}"; }
            }
            print(text);
        }


        """;

    [Fact]
    public void RandomTablesOfRowsGiveTheSameResultsAndFailures()
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        var loopsWithRows = 0;
        _ = Parallel.For(1, 5, options, seed =>
        {
            var source = RandomTables.Create(seed, hasArraysOfArrays: true);
            var expected = GeneratedProgram.Run(source, optimize: false);
            var (actual, fastLoops) = WatchedElements.Run(source, part: "VelaLoops.Row(");
            Assert.True(expected == actual, $"Seed {seed.ToString(CultureInfo.InvariantCulture)} gives another result.");
            _ = Interlocked.Add(ref loopsWithRows, fastLoops);
        });
        Assert.True(loopsWithRows > 500, $"The programs only have {loopsWithRows.ToString(CultureInfo.InvariantCulture)} fast loops with rows.");
    }

    [Theory]

    // Rows, neighbour rows, columns, and both in one loop.
    [InlineData("for i in 0..4 { for j in 0..n { s += t[i][j] * u[i][j]; } }", "10420", 4)]
    [InlineData("for i in 1..4 { for j in 1..n { t[i][j] = t[i - 1][j - 1] + t[i][j - 1]; } } s = t[3][5];", "235", 3)]
    [InlineData("for i in 0..4 { s = s * 100 + t[i][k]; }", "2122232", 1)]
    [InlineData("for i in 0..4 { for j in 0..4 { s = (s * 3 + t[j][i]) % 1000; } }", "160", 4)]
    [InlineData("for j in 0..4 { t[k][j] = t[j][k]; } s = t[k][0] * 100 + t[k][3];", "232", 1)]
    [InlineData("for i in 0..4 { t[i][k] -= t[3 - i][k + 1]; } s = t[3][k] * 100 + t[0][k];", "2869", 1)]
    [InlineData("for i in 0..4 { let r = u[i]; t[i][k] = r[k] + r[k + 1]; } s = t[3][k];", "65", 1)]
    [InlineData("for j in 0..n { t[k][n - 1 - j] = j; } s = t[k][0] * 10 + t[k][5];", "50", 1)]
    [InlineData("for j in 0..n { let c = j; if t[k][c] % 2 == 0 { s += t[k + 1][c]; } }", "96", 1)]
    [InlineData("for j in 0..n { if j == 0 { continue; } t[k][j] += t[k - 1][j]; } s = t[k][0] * 100 + t[k][5];", "2040", 1)]

    // The loop can call a short function, change an array of anything that is not a row, and keep the element of the iteration before.
    [InlineData("for j in 0..n { s += plain(t[k][j]) + after(j); }", "162", 1)]
    [InlineData("let names = Array<Text>(n); for j in 0..n { names[j] = if t[k][j] > 22 { \"a\" } else { \"b\" }; s += t[k][j]; }", "135", 1)]
    [InlineData("let marks = Array<Bool>(n); for j in 0..n { marks[j] = t[k][j] > 22; s += t[k][j]; }", "135", 1)]
    [InlineData("let boxes = Array<Box>(n); let box = Box(t); for j in 0..n { boxes[j] = box; s += t[k][j]; }", "135", 1)]
    [InlineData("let a = u[1]; for j in 1..n { s += a[j] - a[j - 1] + t[k][j]; }", "120", 1)]

    // An assignment is the value of another one, or of an operation.
    [InlineData("for j in 1..n { t[k][j] = u[1][j] = t[k][j - 1] + 1; } s = t[k][5] * 100 + u[1][5];", "2525", 1)]
    [InlineData("var c = 5; for j in 0..n - 1 { s += t[k][(c = c - 1)] = u[1][j]; } s = s * 100 + t[k][0];", "6014", 1)]

    // The length of a row is a limit, or a part of an index.
    [InlineData("for j in 0..t[k].length { s = s * 3 % 1000 + t[k][j]; }", "459", 1)]
    [InlineData("for j in 0..n { t[k][t[k].length - 1 - j] = j; } s = t[k][0] * 10 + t[k][5];", "50", 1)]
    [InlineData("for i in 1..4 { s += t[i].length * t[i - 1][k]; }", "216", 1)]

    // While loops, whose condition can have a row too.
    [InlineData("var j = 0; while j < t[k].length { s += t[k][j] * u[k][j]; j += 1; }", "3055", 1)]
    [InlineData("var j = 0; while j < t[k].length - 1 { t[k][j] = t[k][j + 1]; j += 1; } s = t[k][0] * 100 + t[k][5];", "2125", 1)]
    [InlineData("for i in 0..4 { var j = 0; while j < n { s += t[i][j]; if t[i][j] == 13 { break; } j += 1; } }", "391", 4)]
    [InlineData("var j = 5; while j >= 0 && t[k][j] > u[1][j] { s += j; j -= 1; }", "15", 1)]

    // The table can change between two loops, and hide another one.
    [InlineData("var x = t; for i in 0..3 { for j in 0..n { s += x[i][j] - t[0][j]; } x = u; }", "180", 3)]
    [InlineData("for j in 0..n { let u = j; s += t[u % 4][0] + t[k][u]; }", "205", 1)]
    [InlineData("for j in 0..n { let t = u; s += t[k][j]; }", "135", 0)]

    // No table has a row there, so nobody looks for it before the loop.
    [InlineData("for j in 0..n { if j > n { s += t[0 - 1][j]; } s += t[k][j] * u[k][j]; }", "3055", 1)]
    public void ALoopReadsItsRowsOnce(string body, string result, int fastLoops)
    {
        var output = Run(string.Empty, body, fastLoops);
        Assert.StartsWith(result + "\n", output, StringComparison.Ordinal);
    }

    [Theory]

    // A row that does not exist, or that is shorter, only fails where the program uses it.
    [InlineData("u = holed(t);", "for j in 0..n { t[1][j] = 0; if j == 3 { s += u[k][j]; } }", "Cannot dereference a null value.", "0 0 0 0 14 15")]
    [InlineData("u = holed(t);", "for i in 0..4 { t[1][i] = 0; s += u[i][k]; }", "Cannot dereference a null value.", "0 0 0 13 14 15", 1)]
    [InlineData("u = holed(t);", "var j = 0; while j < u[k].length { s += t[1][j] * u[k][j]; j += 1; }", "Cannot dereference a null value.", "10 11 12 13 14 15")]
    [InlineData("u = holed(t);", "var j = 0; while j < n { t[1][j] = 0; if j == 4 { s += u[k].length; } j += 1; }", "Cannot dereference a null value.", "0 0 0 0 0 15")]
    [InlineData("u[2] = numbers(4, 0);", "for j in 0..n { t[1][j] = 0; s += u[k][j]; }", "Index 4 is outside the valid range [0, 3] for length 4.", "0 0 0 0 0 15")]
    [InlineData("u[2] = numbers(2, 0);", "for i in 0..4 { t[1][i] = 0; s += u[i][k]; }", "Index 2 is outside the valid range [0, 1] for length 2.", "0 0 0 13 14 15", 1)]
    [InlineData("", "for j in 0..n { t[1][j] = 0; if j == 3 { s += t[k + 2][j]; } }", "Index 4 is outside the valid range [0, 3] for length 4.", "0 0 0 0 14 15")]
    [InlineData("", "for j in 0..n { t[1][j] = 0; if j == 3 { s += t[k - 3][j]; } }", "Index -1 is outside the valid range [0, 3] for length 4.", "0 0 0 0 14 15")]
    [InlineData("", "for i in 0..5 { t[1][i] = 0; s += t[i][k]; }", "Index 4 is outside the valid range [0, 3] for length 4.", "0 0 0 0 0 15")]
    [InlineData("", "var j = 0; while j <= t[k].length { t[1][j] = t[k][j] * 2; j += 1; }", "Index 6 is outside the valid range [0, 5] for length 6.", "40 42 44 46 48 50")]

    // The index of the row overflows, although it is the one of a row with 64 bits or nobody needs its value.
    [InlineData("", "for j in 0..n { t[1][j] = 0; if j == 3 { s += t[k * 1073741824][j]; } }", "Arithmetic overflow during 'Int multiplication'", "0 0 0 0 14 15")]
    [InlineData("", "for j in 0..n { t[1][j] = 0; if j == 3 { s += t[m * m - m * m + k][j]; } }", "Arithmetic overflow during 'Int multiplication'", "0 0 0 0 14 15")]

    // The value of an element fails, after the fast loop has changed the ones before it.
    [InlineData("", "for j in 0..n { t[1][j] += 2147483633; }", "Arithmetic overflow during 'Int addition'", "2147483643 2147483644 2147483645 2147483646 2147483647 15", 1)]
    [InlineData("", "for i in 0..4 { t[1][i] = 100 / (t[i][k] - 22); }", "Invalid arithmetic operation 'Int division", "-5 -10 12 13 14 15", 1)]
    public void AFailureHappensInTheSamePlace(string setup, string body, string message, string row, int fastLoops = 0)
    {
        var output = Run(setup, body, fastLoops);
        Assert.StartsWith(message, output, StringComparison.Ordinal);
        Assert.Equal(row, output.Split("| ")[2]);
    }

    [Theory]

    // Nobody uses the row that is missing.
    [InlineData("for j in 0..n { t[1][j] = 0; if j > n { s += u[k][j]; } }")]
    [InlineData("for j in 0..n { t[1][j] = 0; if j > n { s += t[k - 3][j]; } }")]
    [InlineData("for j in 0..n { t[1][j] = 0; if j > n { s += t[m * m][j]; } }")]
    [InlineData("var j = 0; while j < n { t[1][j] = 0; if j > n { s += u[k][j]; } j += 1; }")]
    public void ARowThatNobodyUsesDoesNotFail(string body) =>
        Assert.Equal("0\n| 0 1 2 3 4 5| 0 0 0 0 0 0| 20 21 22 23 24 25| 30 31 32 33 34 35\n", Run("u = holed(t);", body, fastLoops: 0));

    [Theory]

    // Two tables, or two indexes, can have the same row.
    [InlineData("u = t;", "for j in 0..5 { t[k][j + 1] = u[k][j] + 1; }")]
    [InlineData("u[0] = t[2];", "for j in 0..5 { t[k][j + 1] = u[0][j] + 1; }")]
    [InlineData("t[1] = t[2];", "for j in 0..5 { t[k][j + 1] = t[1][j] + 1; }")]
    [InlineData("u = t;", "var j = 0; while j < 5 { t[k][j + 1] = u[k][j] + 1; j += 1; }")]
    public void TheRowsCanBeTheSameOne(string setup, string body) =>
        Assert.Equal("20 21 22 23 24 25", Run(setup, body, fastLoops: 1).Split("| ")[3]);

    [Theory]

    // A loop that gives a table another row sees it in the next iteration, whatever the name of the table is.
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { t[k] = u[0]; } }", "20210203")]
    [InlineData("u = t;", "for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { u[k] = u[0]; } }", "20210203")]
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { let r = t; r[k] = u[0]; } }", "20210203")]
    [InlineData("", "let r = t; for j in 0..4 { s = s * 100 + t[k][j]; if j > 5 { let r = u[1]; r[0] = 1; } if j == 1 { r[k] = u[0]; } }", "20210203")]
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { let r = t; r[k] = u[0]; } if j > 5 { let r = u[1]; r[0] = 1; } }", "20210203")]
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { replace(t, k); } }", "20210203")]
    [InlineData("", "let all = [t]; for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { all[0][k] = u[0]; } }", "20210203")]
    [InlineData("", "let box = Box(t); for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { box.table[k] = u[0]; } }", "20210203")]
    [InlineData("", "let box = Box(t); for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { box.replace(k); } }", "20210203")]
    [InlineData("", "let next = fn() -> Void { t[k] = t[0]; }; for j in 0..4 { s = s * 100 + t[k][j]; if j == 1 { next(); } }", "20210203")]
    [InlineData("", "var x = t; let next = fn() -> Int { x = u; return 0; }; for j in 0..4 { s = s * 100 + x[k][j]; if j == 1 { u[k][j + 1] = 5; s += next(); } }", "20210523")]
    [InlineData("u[2] = numbers(6, 50);", "var x = t; let next = fn() -> Int { x = u; return 0; }; for j in 0..4 { s = s * 100 + x[j][k]; if j == 1 { s += next(); } }", "2125232")]
    [InlineData("", "var i = k; let next = fn() -> Int { i -= 1; return 0; }; for j in 0..4 { s = s * 100 + t[i][j]; if j == 1 { s += next(); } }", "20211213")]

    // The assignment that gives the row is a value.
    [InlineData("", "for j in 0..4 { s = s * 100 + (t[k] = u[0])[j] + t[k][j]; }", "20406")]
    [InlineData("", "for j in 0..4 { let r = t[k] = u[0]; s = s * 100 + t[k][j] + r[j]; }", "20406")]

    // The call looks like the one of a function that only computes a number, but it is a function value.
    [InlineData("", "let plain = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; for j in 0..4 { s = s * 100 + t[k][j] + plain(j); }", "20210203")]
    [InlineData("", "for j in 0..4 { let plain = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; s = s * 100 + t[k][j] + plain(j); }", "20210203")]
    [InlineData("", "let change = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; for j in 0..4 { let plain = change; s = s * 100 + t[k][j] + plain(j); }", "20210203")]
    [InlineData("", "let Long = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; for j in 0..4 { s = s * 100 + t[k][j] + Long(j); }", "20210203")]
    [InlineData("", "let change = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; for j in 0..4 { s = s * 100 + t[k][j] + call(j, change); }", "20210203")]
    [InlineData("", "let change = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; s = follow(t, change, 4, k);", "20210203")]

    // The value that the call leaves out is another call.
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j] + near(j, t, k); }", "20210203")]
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j] + around(j, t, k); }", "20210203")]
    [InlineData("", "var j = 0; while j < 4 { s = s * 100 + t[k][j] * u[1][0] / 10 + near(j, t, k); j += 1; }", "20210203")]
    [InlineData("", "for j in 0..4 { s = s * 100 + t[k][j] + between(x: j, t: t, k: k, z: 0); }", "20210203")]

    // The loop is in a value that a call leaves out, so its variables are not the ones of the function that has the call.
    [InlineData("", "let change = fn(x: Int) -> Int { if x == 1 { t[k] = u[0]; } return 0; }; s = run(t, k, change);", "20210203")]

    // The type of the value is not known, and it is a row.
    [InlineData("", "s = put(t, u[0], t, 4, k);", "20210203")]
    [InlineData("", "let w = Array<Array<Array<Int>>>(1); w[0] = t; s = put_inside(w, u[0], t, 4, k);", "20210203")]
    public void ALoopThatReplacesARowReadsItAgain(string setup, string body, string result) =>
        Assert.StartsWith(result + "\n", Run(setup, body, fastLoops: 0), StringComparison.Ordinal);

    [Fact]
    public void ALoopThatOnlyMakesRowsIsWrittenOnce()
    {
        var generated = GeneratedProgram.Generate(Tables + "fn main() -> Void { show(table(4, 6)); }", optimize: true);
        Assert.DoesNotContain("Unsafe.Add", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void AnyIndexUsesTheRowThatTheLoopHasFound()
    {
        // Only the index of the other array grows with the loop. The normal loop finds the row in each iteration.
        var generated = GeneratedProgram.Generate("""
            fn count(t: Array<Array<Int>>, a: Array<Int>, k: Int) -> Int {
                var s = 0;
                for j in 0..a.length { t[k][a[j]] += 1; s += t[k][a[j] / 2] * t[k].length; }
                return s;
            }

            fn main() -> Void { print(count(Array<Array<Int>>(1), Array<Int>(9), 0)); }
            """, optimize: true);
        var loops = generated.Split("else");
        Assert.Contains("t.Get(k", loops[0], StringComparison.Ordinal);
        Assert.DoesNotContain("t.Get(k", loops[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ATableCanHaveTablesAsRows()
    {
        const string Source = Tables + """
            fn work(w: Array<Array<Array<Int>>>, i: Int, n: Int) -> Int {
                var s = 0;
                for j in 0..n { s = s * 3 % 1000 + w[1][i][j] * w[i][1][j]; }
                for j in 0..n { s = s * 3 % 1000 + w[1][j][i] * w[j][i][1]; }
                return s;
            }

            fn main() -> Void {
                let w = Array<Array<Array<Int>>>(4);
                for i in 0..4 { w[i] = table(4, 6); }
                print(work(w, 2, 4));
                w[1] = holed(w[0]);
                try { print(work(w, 2, 4)); } catch VelaRuntimeException error { print(error.message); }
                w[1] = w[0];
                w[3] = table(2, 6);
                try { print(work(w, 2, 4)); } catch VelaRuntimeException error { print(error.message); }
            }
            """;
        var output = Run(Source, fastLoops: 4).Split('\n');
        Assert.Equal("1630", output[0]);
        Assert.StartsWith("Cannot dereference a null value. (program.vela:35:", output[1], StringComparison.Ordinal);
        Assert.StartsWith("Index 2 is outside the valid range [0, 1] for length 2. (program.vela:36:", output[2], StringComparison.Ordinal);
    }

    [Fact]
    public void ARowThatIsMissingFailsInItsPlaceAmongOperationsThatWait()
    {
        // The operations with reals are verified together, so the program does them again to know which one fails first.
        const string Source = """
            fn work(g: Array<Array<Double>>, d: Array<Double>, i: Int, n: Int) -> Double {
                var s = 0.0;
                for j in 0..n { s += d[j] * 2.0 + g[j][i] * d[j + 1] + g[i][j]; }
                for j in 0..n { g[i][j] = g[i][j] * 0.5 + g[j][i] * d[j]; s += g[i][j]; }
                return s;
            }

            fn reals(count: Int) -> Array<Double> {
                let result = Array<Double>(count);
                for i in 0..count { result[i % count] = Double(i) + 0.5; }
                return result;
            }

            fn main() -> Void {
                let g = Array<Array<Double>>(5);
                for i in 0..4 { g[i] = reals(5); }
                let d = reals(6);
                print(work(g, d, 1, 4));
                try { print(work(g, d, 4, 4)); } catch VelaRuntimeException error { print(error.message); }
                try { print(work(g, d, 1, 5)); } catch VelaRuntimeException error { print(error.message); }
                d[2] = 1.7e308;
                d[3] = 1.7e308;
                try { print(work(g, d, 1, 5)); } catch VelaRuntimeException error { print(error.message); }
            }
            """;
        var output = Run(Source, fastLoops: 4).Split('\n');
        Assert.StartsWith("Cannot dereference a null value. (program.vela:3:", output[1], StringComparison.Ordinal);
        Assert.StartsWith("Cannot dereference a null value. (program.vela:3:", output[2], StringComparison.Ordinal);
        Assert.Contains("(program.vela:3:", output[3], StringComparison.Ordinal);
        Assert.DoesNotContain("null", output[3], StringComparison.Ordinal);
    }

    [Fact]
    public void TheRowsCanHaveBoolsAndLongs()
    {
        const string Source = """
            fn neighbours(alive: Array<Array<Bool>>, seen: Array<Array<Long>>, i: Int, n: Int) -> Long {
                var s = 0L;
                for j in 1..n - 1 {
                    if alive[i - 1][j] || alive[i][j + 1] { seen[i][j] = seen[i][j - 1] + 3L; }
                    s += seen[i][j];
                }
                return s;
            }

            fn main() -> Void {
                let alive = Array<Array<Bool>>(3);
                let seen = Array<Array<Long>>(3);
                for i in 0..3 { alive[i] = Array<Bool>(8); seen[i] = Array<Long>(8); }
                alive[0][2] = true;
                alive[0][3] = true;
                alive[1][5] = true;
                print(neighbours(alive, seen, 1, 8));
            }
            """;
        Assert.Equal("18\n", Run(Source, fastLoops: 1));
    }

    [Fact]
    public void AFunctionWithALocalArrayHasTheSameLoops()
    {
        // The array with few elements has no object, and the one with many Bools has a bit for each one.
        const string Source = Tables + """
            fn work(t: Array<Array<Int>>, a: Array<Int>, n: Int) -> Int {
                let few = Array<Int>(8);
                let bits = Array<Bool>(1024);
                var s = 0;
                for i in 1..n { few[i % 8] = a[i] - a[i - 1]; bits[a[i]] = a[i] % 2 == 0; }
                for i in 0..4 { for j in 0..n { if bits[j] { s += t[i][j] * few[j % 8]; } } }
                var i = 0;
                while i < n { s += a[i] * few[i % 8] + a[n - 1 - i]; i += 1; }
                return s;
            }

            fn main() -> Void { print(work(table(4, 6), numbers(6, 0), 6)); }
            """;
        Assert.Equal("174\n", Run(Source, fastLoops: 6));
    }

    [Theory]
    [InlineData("other: Tools", "", "tools.near(j)", 1)]
    [InlineData("tools: Tools", "", "tools.near(j)", 0)]
    [InlineData("other: Tools", "let tools = other;", "tools.near(j)", 0)]
    [InlineData("other: Tools", "", "ask(j, other)", 0)]

    // The method returns a function, and the function of the module a number.
    [InlineData("other: Tools", "let next = tools.pick(0);", "next(j)", 1)]
    [InlineData("tools: Tools", "let next = tools.pick(0);", "next(j)", 0)]
    public void AVariableHidesAModule(string parameter, string first, string call, int rows)
    {
        VelaSourceDocument[] program =
        [
            new(new SourceText("module app.tools;\nfn near(x: Int) -> Int { return x + 1; }\nfn pick(x: Int) -> Int { return x; }", "src/tools.vela")),
            new(new SourceText($$"""
                include app.tools as tools;
                class Tools(table: Array<Array<Int>>) {
                    table: Array<Array<Int>> = table;
                    fn near(x: Int) -> Int { self.table[x] = self.table[0]; return x; }
                    fn pick(x: Int) -> Fn<(Int), Int> { return fn(y: Int) -> Int { return self.near(x + y); }; }
                }

                fn next(x: Int) -> Int { return x + 1; }
                fn ask(x: Int, tools: Tools) -> Int { return tools.near(x); }

                fn work(t: Array<Array<Int>>, {{parameter}}, k: Int, n: Int) -> Int {
                    var s = 0;
                    {{first}}
                    for j in 0..n { s = s * 3 % 1000 + t[k][j] + {{call}}; }
                    return s;
                }

                fn main() -> Void { }
                """, "src/main.vela"))
        ];
        var compilation = VelaCompiler.Compile(program);
        Assert.False(compilation.HasErrors, string.Join('\n', compilation.Diagnostics));
        Assert.Equal(rows, RowReads(compilation.GeneratedSource!));
    }

    [Theory]
    [InlineData(32, 32)]
    [InlineData(33, 32)]
    public void ABodyWithManyRowsOnlyReadsSomeBeforeTheLoop(int rows, int reads)
    {
        var generated = GeneratedProgram.Generate($$"""
            fn work(t: Array<Array<Int>>, n: Int) -> Int {
                var s = 0;
                for j in 0..n {{{string.Concat(Enumerable.Range(0, rows).Select(static row => $" s += t[{row.ToString(CultureInfo.InvariantCulture)}][j];"))}} }
                return s;
            }

            fn main() -> Void { print(work(Array<Array<Int>>(1), 0)); }
            """, optimize: true);
        Assert.Equal(reads, RowReads(generated));
    }

    private static int RowReads(string generated) => generated.Split("VelaLoops.Row(").Length - 1;

    /// <summary>Runs a body that computes a number and changes a table, and shows both or the failure.</summary>
    private static string Run(string setup, string body, int fastLoops) => Run(Tables + $$"""
        class Box(table: Array<Array<Int>>) {
            table: Array<Array<Int>> = table;
            fn replace(k: Int) -> Void { self.table[k] = self.table[0]; }
        }

        fn replace(t: Array<Array<Int>>, k: Int) -> Void { t[k] = t[0]; }
        fn plain(x: Int) -> Int { return x + 1; }
        fn call(x: Int, plain: Fn<(Int), Int>) -> Int { return plain(x); }
        fn after(x: Int, by: Int = 1) -> Int { return x + by; }

        fn change(t: Array<Array<Int>>, k: Int, x: Int) -> Int { if x == 1 { t[k] = t[0]; } return 0; }
        fn near(x: Int, t: Array<Array<Int>>, k: Int, y: Int = change(t, k, x)) -> Int { return y; }
        fn around(x: Int, t: Array<Array<Int>>, k: Int) -> Int { return near(x, t, k); }
        fn between(x: Int, t: Array<Array<Int>>, k: Int, y: Int = change(t, k, x), z: Int = 1) -> Int { return y + z; }

        fn run(t: Array<Array<Int>>, k: Int, f: Fn<(Int), Int>, work: Fn<(Array<Array<Int>>, Int, Fn<(Int), Int>), Int> =
            fn(t: Array<Array<Int>>, k: Int, plain: Fn<(Int), Int>) -> Int {
                var s = 0;
                for j in 0..4 { s = s * 100 + t[k][j] + plain(j); }
                return s;
            }) -> Int { return work(t, k, f); }

        fn follow(t: Array<Array<Int>>, plain: Fn<(Int), Int>, n: Int, k: Int) -> Int {
            var s = 0;
            for j in 0..n { s = s * 100 + t[k][j] + plain(j); }
            return s;
        }

        fn put<T>(a: Array<T>, value: T, t: Array<Array<Int>>, n: Int, k: Int) -> Int {
            var s = 0;
            for j in 0..n { s = s * 100 + t[k][j]; if j == 1 { a[k] = value; } }
            return s;
        }

        fn put_inside<T>(a: Array<Array<T>>, value: T, t: Array<Array<Int>>, n: Int, k: Int) -> Int {
            var s = 0;
            for j in 0..n { s = s * 100 + t[k][j]; if j == 1 { a[0][k] = value; } }
            return s;
        }

        fn work(t: Array<Array<Int>>, u: Array<Array<Int>>, n: Int, k: Int, m: Int) -> Int {
            var s = 0;
            {{body}}
            return s;
        }

        fn main() -> Void {
            let t = table(4, 6);
            var u = table(4, 6);
            {{setup}}
            try { print(work(t, u, 6, 2, 1000000000)); } catch VelaRuntimeException error { print(error.message); }
            show(t);
        }
        """, fastLoops);

    private static string Run(string source, int fastLoops) => WatchedElements.RunBothWays(source, fastLoops);
}
