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
            Assert.True(fastLoops > 800, $"{name} only has {fastLoops.ToString(CultureInfo.InvariantCulture)} fast loops.");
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
    [InlineData("for i in 7..-1 step -1 { s = s * 3 % 1000 + a[i]; }", 8, "324", 1)]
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

    // While loops, which have some iterations of the normal loop first.
    [InlineData("for r in 0..2 { var c = 0; while c < 8 { a[r * 8 + c] = 3; c += 1; } } for x in a { s += x; }", 16, "48", 2)]
    [InlineData("var i = 14; while i >= 0 { a[i + 1] = i; i -= 1; } s = a[15] * 100 + a[1];", 16, "1400", 1)]
    [InlineData("var i = 0; while i < a.length { s += a[i] * b[i]; i += 1; } s = s * 100 + i;", 12, "50612", 1)]
    [InlineData("var i = 11; while i >= 0 && a[i] > b[2] { a[i] = 0; i -= 1; } s = i;", 12, "2", 1)]
    [InlineData("var i = 0; var j = 15; while i < j { let t = a[i]; a[i] = a[j] + b[i]; a[j] = t; i += 1; j -= 1; } s = i * 10 + j;", 16, "87", 1)]
    [InlineData("var i = 0; while i < 15 { s += a[i] + b[i]; i = i + 2; } s = s * 100 + i;", 16, "11216", 1)]
    [InlineData("var i = 0; while true { if i >= 12 { break; } s += a[i] * b[i]; i += 1; }", 12, "506", 1)]
    [InlineData("var i = 0; while true { if i >= 12 { return s; } s += a[i] * b[i]; i += 1; }", 12, "506", 1)]
    [InlineData("var i = 0; while i < 12 { if a[i] + b[i] == 18 { break; } i += 1; } s = i;", 12, "9", 1)]
    [InlineData("var i = 0; while i < 11 { let k = i + 1; i += 1; s += a[k] * a[i] + b[i]; }", 12, "572", 1)]
    [InlineData("var i = 0; while i < 16 { if a[i] % 3 == 0 { i += 2; } else { i += 1; } s += b[i]; } s = s * 100 + i;", 16, "10217", 1)]
    [InlineData("var i = 11; while 0 <= i { s = s * 3 % 1000 + a[i] * b[i]; i -= 1; }", 12, "974", 1)]
    [InlineData("var i = 11; while i >= 0 { let k = i % 3; s += k; if i >= 0 { let k = i; s += a[k] + b[k]; } i -= 1; }", 12, "144", 1)]

    // Conditions that search a map. The body uses the value that they find, and each version of the loop has its own searches.
    [InlineData("let m = HashMap<Int, Int>(); m[2] = 7; var i = 0; while i + 1 < 16 && m.contains(2) { s += (a[i] + a[i + 1]) * m[2]; i += 2; }", 16, "840", 1)]
    [InlineData("let m = HashMap<Int, Int>(); m[2] = 7; var i = 0; while m.contains(2) && i + 1 < 16 { s += (a[i] + a[i + 1]) * m[2]; i += 2; } if m.contains(2) { s += m[2]; }", 16, "847", 1)]
    [InlineData("let m = HashMap<Int, Int>(); for k in 5..12 { m[k] = k - 1; } var k = 11; var i = 0; while i + 1 < 12 && m.contains(k) { a[i + 1] = a[i] + m[k]; k = m[k]; i += 1; } s = i * 100 + a[i];", 12, "749", 1)]
    [InlineData("let m = HashMap<Int, Int>(); m[2] = 7; if m.contains(2) { var i = 0; while i < 15 && m.contains(i % 3 + 2) == false { i += 1; } while i < 15 && m.contains(2) { s += a[i] * b[i] + m[2]; m[2] = i; s += m[2]; i += 1; } }", 16, "1218", 1)]

    // A copy of a counter keeps its value when the counter changes.
    [InlineData("var i = 0; while i < 11 { let k = i; i += 1; a[k] = a[i] + b[i] + b[k]; } s = i;", 12, "11", 1)]
    [InlineData("var i = 11; while i > 0 { let k = i; i -= 1; a[k] = a[i] + b[i] + b[k]; } s = i;", 12, "0", 1)]
    [InlineData("var i = 0; while i < 11 { let k = (i); let q = k; i += 1; if q < 9 { s += a[q] * b[i] + a[i]; } }", 12, "285", 1)]
    [InlineData("var i = 0; while i < 11 { let k = i; if a[i] < 20 { i += 1; } s += a[k] * b[i]; }", 12, "440", 1)]

    // For loops that can end at any moment.
    [InlineData("for i in 0..12 { if a[i] + b[i] == 18 { s = i; break; } }", 12, "9", 1)]
    [InlineData("for i in 0..12 { if a[i] + b[i] == 18 { return i; } }", 12, "9", 1)]
    [InlineData("for i in 11..=0 step -1 { if a[i] + b[i] == 4 { s = i; break; } }", 12, "2", 1)]
    [InlineData("for i in 0..=15 step 2 { if a[i] + b[i] == 28 { s += i; break; } s += 100; }", 16, "714", 1)]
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
    [InlineData("for i in 0..8 step 2 { a[i] = b[i - 1] + b[i]; }", 8, "Index -1 is outside the valid range [0, 15] for length 16.", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[7 - i * 2] = 9; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "0 9 2 9 4 9 6 9")]
    [InlineData("for i in 0..8 { if i > 5 { a[i + 1] = 9; } a[i] = 1; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "1 1 1 1 1 1 1 9")]
    [InlineData("for r in 0..3 { for c in 0..4 { a[r * 4 + c] = r; } }", 10, "Index 10 is outside the valid range [0, 9] for length 10.", "0 0 0 0 1 1 1 1 2 2", 2)]

    // Only the program knows whether the indexes grow.
    [InlineData("let w = a.length / 8; for i in 0..8 { a[i * w + 1] = 9; }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "0 9 9 9 9 9 9 9")]
    [InlineData("let w = 0 - a.length / 8; for i in 0..8 { a[i * w + 6] = 9; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 7")]

    // An operation overflows, but the index with 64 bits is the one of an element.
    [InlineData("for i in 0..8 { a[i * m - i * m + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i + m + m + m - m - m - m] = 9; }", 8, "Arithmetic overflow during 'Int addition'", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[(i + 2147483644) - 2147483644] = 9; }", 8, "Arithmetic overflow during 'Int addition'", "9 9 9 9 4 5 6 7")]
    [InlineData("for i in 0..8 { let k = i + 2147483644; a[i] = k % 10; }", 8, "Arithmetic overflow during 'Int addition'", "4 5 6 7 4 5 6 7")]
    [InlineData("for i in 0..8 { let k = i + 2147483644; s = k / 2; a[i] = 9; }", 8, "Arithmetic overflow during 'Int addition'", "9 9 9 9 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i + (2147483647 * 2 + 2)] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i - 2147483647 - 5 + 2147483647 + 5] = 9; }", 8, "Arithmetic overflow during 'Int subtraction'", "0 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[-i * m + i * m + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 3 4 5 6 7")]

    // The parts with names add up to zero, but one of the operations overflows.
    [InlineData("for i in 0..8 { a[i] = 9; if i > 4 { s += b[m * m - m * m + 1]; } }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i > 4 { s += b[1 + (m * m - m * m)]; } }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i > 4 { s += b[(m * m - m * m + 1) * i]; } }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i > 4 { s += b[m * m * 0 + 1]; } }", 8, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i > 4 { let one = (m + n + m + m) - (m + m + m + n) + 1; s += b[i - one]; } }", 8, "Arithmetic overflow during 'Int addition'", "9 9 9 9 9 9 6 7")]
    [InlineData("var i = 0; while i < 12 { a[i] = 9; if i > 8 { s += b[m * m - m * m + 1]; } i += 1; }", 12, "Arithmetic overflow during 'Int multiplication'", "9 9 9 9 9 9 9 9 9 9 10 11")]

    // The product wraps around 64 bits, and gives zero.
    [InlineData("let w = 65536; let q = w * (a.length / 8); for i in 0..8 { a[w * q * w * q + i] = 9; }", 8, "Arithmetic overflow during 'Int multiplication'", "0 1 2 3 4 5 6 7")]
    [InlineData("var i = 0; let w = 65536 * (a.length / 8); while i < 8 { a[w * w * w * w * i + i] = 9; i += 1; }", 8, "Arithmetic overflow during 'Int multiplication'", "0 1 2 3 4 5 6 7")]

    // Each limit of a condition is the exact one.
    [InlineData("for i in 0..8 { a[i] = 9; if i > 1 { s += b[i - 3]; } }", 8, "Index -1 is outside the valid range [0, 15] for length 16.", "9 9 9 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i < 2 { } else { s += b[i - 3]; } }", 8, "Index -1 is outside the valid range [0, 15] for length 16.", "9 9 9 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i <= 5 { s += a[i + 3]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if 5 > i { } else { s += a[i + 2]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if s < 0 && i < 3 { } else { s += b[i - 3]; } }", 8, "Index -3 is outside the valid range [0, 15] for length 16.", "9 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i > 5 { } else { s += a[i + 3]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i <= 1 { } else { s += b[i - 3]; } }", 8, "Index -1 is outside the valid range [0, 15] for length 16.", "9 9 9 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i >= 6 { } else { s += a[i + 3]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i != 4 { s += b[i - 1]; } }", 8, "Index -1 is outside the valid range [0, 15] for length 16.", "9 1 2 3 4 5 6 7")]
    [InlineData("for i in 0..8 { a[i] = 9; if i != 4 { s += a[i + 1]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 9")]
    [InlineData("for i in 0..8 { a[i] = 9; if i == 7 { s += a[i + 1]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 9")]
    [InlineData("for i in 0..8 { a[i] = 9; if n - i > 1 { s += a[i + 3]; } }", 8, "Index 8 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 6 7")]
    [InlineData("for i in 7..=0 step -1 { a[i] = 9; s += a[i] + a[i - 1]; }", 8, "Index -1 is outside the valid range [0, 7] for length 8.", "9 9 9 9 9 9 9 9")]

    // While loops, which fail after the first iterations.
    [InlineData("var i = 0; while i < 13 { a[i] = b[i] + 1; i += 1; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "1 2 3 4 5 6 7 8 9 10 11 12")]
    [InlineData("var i = 11; while i >= -1 { a[i] = b[i + 1]; i -= 1; }", 12, "Index -1 is outside the valid range [0, 11] for length 12.", "1 2 3 4 5 6 7 8 9 10 11 12")]
    [InlineData("var i = 11; while i >= 0 { a[i] = b[i - 1] + b[i]; i -= 1; }", 12, "Index -1 is outside the valid range [0, 19] for length 20.", "0 1 3 5 7 9 11 13 15 17 19 21")]
    [InlineData("var i = 0; while i < 12 { i += 1; a[i] = b[i] + 1; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "0 2 3 4 5 6 7 8 9 10 11 12")]
    [InlineData("var i = 2147483636; while i <= 2147483647 { a[i - 2147483636] = b[i - 2147483636] + 1; i += 1; }", 12, "Arithmetic overflow during 'Int addition'", "1 2 3 4 5 6 7 8 9 10 11 12")]
    [InlineData("var i = 0; while i < a.length { a[i] = b[i] + 1; i += 1; if i > 9 { a[i * m] = 1; } }", 12, "Arithmetic overflow during 'Int multiplication'", "1 2 3 4 5 6 7 8 9 10 10 11")]
    [InlineData("var i = 0; while i < a.length - 1 { if b[i] % 2 != 0 { i += 1; } else { i += 2; } a[i] += 2; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "0 1 4 3 6 5 8 7 10 9 12 11")]
    [InlineData("var i = 0; while i < a.length - 1 { if b[i] % 2 == 0 { i += 2; } else { i += 1; } a[i] += 2; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "0 1 4 3 6 5 8 7 10 9 12 11")]
    [InlineData("var i = 11; while i >= 0 { if b[i] % 2 != 0 { i -= 1; } else { i -= 2; } a[i + 1] += 2; }", 12, "Index -1 is outside the valid range [0, 11] for length 12.", "0 3 2 5 4 7 6 9 8 11 10 13")]
    [InlineData("var i = 11; while i >= 0 { if b[i] % 2 == 0 { i -= 2; } else { i -= 1; } a[i + 1] += 2; }", 12, "Index -1 is outside the valid range [0, 11] for length 12.", "0 3 2 5 4 7 6 9 8 11 10 13")]
    [InlineData("var i = 0; while i < a.length { if b[i] % 4 == 3 { s += 1; } else { i += 1; } a[i] += 2; i += 1; }", 11, "Index 11 is outside the valid range [0, 10] for length 11.", "0 3 2 5 4 7 6 9 8 11 10")]
    [InlineData("var i = 2147483628; while i < m + 1147483647 { a[(i - 2147483628) / 2] = 9; s += b[i - 2147483628] + b[i - 2147483627]; i += 2; }", 12, "Arithmetic overflow during 'Int addition'", "9 9 9 9 9 9 9 9 9 9 10 11")]
    [InlineData("var i = 2147483636; while true { if i < 2147483644 { a[i - 2147483636] = b[i - 2147483636] + 1; } i += 1; }", 12, "Arithmetic overflow during 'Int addition'", "1 2 3 4 5 6 7 8 8 9 10 11", 1)]
    [InlineData("var i = 3; var j = 8; while j > 0 { if i < j { s += a[i + 1] + a[i]; a[i] = 9; } i += 1; j -= 1; }", 6, "Index 6 is outside the valid range [0, 5] for length 6.", "0 1 2 9 9 5")]
    [InlineData("var i = 11; var j = 4; while i > n - j { s += a[i] + b[i + 1]; a[i] = 9; i -= 1; j += 2; }", 12, "Index -1 is outside the valid range [0, 11] for length 12.", "9 9 9 9 9 9 9 9 9 9 9 9")]
    [InlineData("var i = 0; while i < 13 { let k = i; i += 1; a[i] = a[k] + b[k]; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "0 0 1 3 6 10 15 21 28 36 45 55")]
    [InlineData("var i = 0; while i < 20 { let k = i; i += 3; if k < 11 { a[i] = b[k]; } }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "0 1 2 0 4 5 3 7 8 6 10 11")]

    // Nothing limits a variable that grows and shrinks, or that changes in a statement that is not followed.
    [InlineData("var i = 3; while i < 12 { a[i] = b[i] + 1; i += 1; if i > 6 { i -= 8; } }", 12, "Index -1 is outside the valid range [0, 19] for length 20.", "0 1 2 4 5 6 7 7 8 9 10 11")]
    [InlineData("var i = 0; var j = 0; while i < 12 { switch s { case 0 { i += 1; } default { i += 2; } } if j < i { a[j] = b[j] + 1; } j += 1; }", 11, "Index 11 is outside the valid range [0, 10] for length 11.", "1 2 3 4 5 6 7 8 9 10 11")]

    // For loops that can end at any moment.
    [InlineData("for i in 0..20 { if a[i] + b[i] == 99 { break; } a[i] = 9; }", 12, "Index 12 is outside the valid range [0, 11] for length 12.", "9 9 9 9 9 9 9 9 9 9 9 9")]
    [InlineData("for i in 11..=-1 step -1 { if a[i] + b[i + 1] == 99 { return i; } a[i] = 9; }", 12, "Index -1 is outside the valid range [0, 11] for length 12.", "9 9 9 9 9 9 9 9 9 9 9 9")]
    public void AFailureHappensInTheSamePlace(string body, int count, string message, string elements, int fastLoops = 0)
    {
        var output = Run(body, count, fastLoops);
        Assert.StartsWith(message, output, StringComparison.Ordinal);
        Assert.EndsWith($"a {elements}\n", output, StringComparison.Ordinal);
    }

    [Theory]

    // The loop ends before the wrong index, which the test before it cannot know.
    [InlineData("for i in 0..20 { if i == a.length { break; } s += a[i] + a[i + 0]; }", 12, "132")]
    [InlineData("for i in 0..20 { if a[i] + b[i] == 18 { s = i; break; } }", 12, "9")]
    [InlineData("var i = 0; while i < 20 { if a[i] + b[i] == 18 { break; } i += 1; } s = i;", 12, "9")]
    [InlineData("var i = 0; while i < n - 8 { s += a[(i + i - 2147483647 - 1) * 1073741824 * 4]; i += 1; }", 8, "0")]
    [InlineData("var i = 0; while i < 2147483647 { if a[i] == 9 || a[i + 2] == 9 { break; } i += 1; } s = i;", 12, "7")]
    [InlineData("var i = 14; while i >= 0 && s < 3 { i -= 3; s += a[i] / 5 + b[i] / 5; } s = i;", 12, "11")]

    // Too few iterations.
    [InlineData("for i in 0..n { s += a[i]; }", 2, "1")]
    [InlineData("for i in 0..n { s += a[i]; }", 1, "0")]
    [InlineData("for i in 0..n { s += a[i]; }", 0, "0")]
    [InlineData("for i in 0..n { if a[i] + b[i] > 90 { break; } s += 1; }", 2, "2")]
    [InlineData("var i = 0; while i < n { s += a[i] + b[i]; i += 1; }", 3, "6")]
    [InlineData("var i = 0; while i < n { s += a[i] + b[i]; i += 1; }", 1, "0")]
    [InlineData("var i = 5; while i < n { s += a[i] + b[i]; i += 1; } s = i;", 3, "5")]

    // The array, a name of the index or the counter changes in a way that the program cannot test before.
    [InlineData("var c = a; for i in 0..8 { s += c[i]; if i == 3 { c = numbers(30); } }", 8, "28")]
    [InlineData("var c = a; var i = 0; while i < 12 { s += c[i] + c[i + 0]; if i == 3 { c = numbers(30); } i += 1; }", 12, "132")]
    [InlineData("var k = 0; for i in 0..8 { s += a[k + i]; if i == 6 { k -= 7; } }", 8, "21")]
    [InlineData("var i = 0; while i < 12 { s += a[i] + b[i]; i = i * 2 + 1; }", 12, "22")]
    [InlineData("var i = 0; while i < 12 { s += a[i] + b[i]; if i == 6 { i -= 3; s += 200; } else { i += 1; } if s > 700 { break; } }", 12, "714")]
    [InlineData("var i = 0; while i != 12 { s += a[i] + b[i]; i += 1; }", 12, "132")]
    [InlineData("var i = 0; var j = 6; while i < j { s += a[i] + b[i]; i += 1; switch i { case 5 { j += 6; } default { s += 0; } } }", 12, "132")]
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
                while i < a.length - 1 { s += a[i] * a[i + 1]; if i % 3 == 1 { let _ = next(); } i += 1; }
                for c in 0..4 { s += a[c + k - 2]; let _ = next(); }
                return s;
            }

            fn main() -> Void { print(grow(numbers(13))); }
            """;
        Assert.Equal("352\n", Run(Source, fastLoops: 0));
    }

    [Fact]
    public void AHandlerSeesTheVariablesOfTheIterationThatFails()
    {
        const string Source = Show + """
            fn walk(a: Array<Int>) -> Text {
                var i = 0;
                var s = 0;
                try {
                    while i < 9 { s += 10 / (7 - a[i]) + a[i + 1] - i - 1; i += 1; }
                } catch VelaRuntimeException error {
                    return $"{i} {s} {error.message}";
                }
                return "none";
            }

            fn main() -> Void { print(walk(numbers(10))); }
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

    // The compiler follows what comes after a search at most so many times in one function. When it stops between the two versions
    // of a loop, only the first one keeps the value.
    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(255, 30, 1)]
    public void EachVersionOfALoopHasItsOwnSearches(int before, int loops, int others)
    {
        var body = "let map = HashMap<Int, Int>(); map[1] = 1; map[2] = 7; "
            + string.Concat(Enumerable.Repeat("if !map.contains(1) { return -1; } ", before))
            + string.Concat(Enumerable.Range(0, loops).Select(static loop => $"var i{loop} = 0; while i{loop} + 1 < 16 && map.contains(2) {{ s += (a[i{loop}] + a[i{loop} + 1]) * map[2]; i{loop} += 2; }} "))
            + string.Concat(Enumerable.Repeat("s = s * 31 % 1000003 + n; ", before));
        var output = Run(body, 16, loops);
        Assert.True(before > 0 || output.StartsWith("840\n", StringComparison.Ordinal));
        var code = GeneratedProgram.Generate(Program(body, 16), optimize: true);

        // The program has the body of each loop four times. Where the compiler stops, only the one in the fast loop searches again.
        Assert.Equal(others, (code.Split("map.Get(").Length - 1) % 4);
        Assert.Contains("map.TryFind(", code, StringComparison.Ordinal);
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

    [Fact]
    public void ALimitCanBeFarFromTheNumbersOfAnInt()
    {
        // After the first two iterations, i is zero and its limit is 8589934592. With 64 bits, their products with w are zero.
        const string Source = """
            fn work(a: Array<Int>, w: Int, k1: Int, k2: Int, m1: Int, m2: Int, first: Int) -> Int {
                var s = 0;
                var i = -1048576;
                var j = first;
                var t = 0;
                while t < 4096 {
                    if t == 4095 {
                        if i + k1 + k2 < j + m1 + m2 { s += a[i * w] + a[(i + 0) * w]; }
                        return s;
                    }
                    i += 524288;
                    j -= 1048576;
                    t += 1;
                }
                return s;
            }

            fn main() -> Void {
                try { print(work(Array<Int>(8), -2147483647 - 1, -2147483647 - 1, -2145910784, 2147483647, 3670019, 2147483647)); }
                catch VelaRuntimeException error { print(error.message); }
            }
            """;
        Assert.StartsWith("Arithmetic overflow during 'Int multiplication'", Run(Source, fastLoops: 0), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var i = 0; while i < n {", "if a[i] == {0} { i += 1; }", "}")]
    [InlineData("var i = 0; while i < n {", "if i < m + {0} { i += 1; }", "s += a[i]; i += 1; }")]
    [InlineData("for i in 0..n { let k0 = i;", "let k{1} = k{0} + k{0};", "s += a[k40] + a[i]; }")]
    [InlineData("for i in 0..n { let k0 = i + n; let k1 = i;", "let k{2} = k{1} - k{0};", "s += a[k40] + a[i]; }")]
    [InlineData("for i in 0..n { s += a[i] + a[i", " + (n + m) * (m + {0})", "]; }")]
    [InlineData("for i in 0..n { s += a[i] + a[i", " * (n + m)", "]; }")]
    [InlineData("for i in 0..n {", "if i != b[{0}] { s += a[i];", "} } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } } }")]
    public void ALongBodyDoesNotNeedMuchMemory(string start, string part, string end)
    {
        var parts = Enumerable.Range(0, 40).Select(index => part
            .Replace("{0}", index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{1}", (index + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{2}", (index + 2).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        AssertMemory($$"""
            fn work(a: Array<Int>, b: Array<Int>, n: Int, m: Int) -> Int {
                var s = 0;
                {{start}}{{string.Concat(parts)}}{{end}}
                return s;
            }

            fn main() -> Void { print(work(Array<Int>(9), Array<Int>(50), 9, 1)); }
            """);
    }

    [Fact]
    public void AProductOfManySumsDoesNotNeedMuchMemory()
    {
        // Without its parentheses, it would have 262144 products.
        var names = Enumerable.Range(0, 36).Select(static index => "p" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var factors = names.Chunk(2).Select(static pair => $"({pair[0]} + {pair[1]})");
        AssertMemory($$"""
            fn work(a: Array<Int>, {{string.Join(", ", names.Select(static name => name + ": Int"))}}) -> Int {
                var s = 0;
                for i in 0..9 { s += a[i] + a[i + {{string.Join(" * ", factors)}}]; }
                return s;
            }

            fn main() -> Void { print(work(Array<Int>(9), {{string.Join(", ", names.Select(static _ => "0"))}})); }
            """);
    }

    [Fact]
    public void ALoopCanKeepElementsWhenAnotherIndexIsWrong()
    {
        const string Source = Show + """
            fn smooth(a: Array<Int>, b: Array<Int>, few: Array<Int>, n: Int) -> Int {
                var s = 0;
                for i in 1..n - 1 {
                    b[i] = a[i - 1] + a[i] * 2 + a[i + 1];
                    if a[i] == 50 { s += few[i * 3]; }
                }
                return s;
            }

            fn main() -> Void {
                let b = numbers(8);
                print(smooth(numbers(8), b, numbers(3), 8));
                show(b);
            }
            """;
        Assert.StartsWith("0\na 0 4 8 12 16 20 24 7\n", Run(Source, fastLoops: 0), StringComparison.Ordinal);

        // One loop keeps the elements and does not test the other index, and another one only keeps them.
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.Equal(2, generated.Split("_0 = __velaItems").Length - 1);
    }

    [Fact]
    public void ALoopKnowsTheSameNumbersAsTheNormalOne()
    {
        // The variable is never zero in any of the two loops, so it can be a divisor without a check.
        const string Source = """
            fn work(a: Array<Int>) -> Int {
                var i = 1;
                var s = 0;
                while i < a.length - 1 { s += (a[i] * a[i + 1] + 5) % i; i += 1; }
                return s;
            }

            fn main() -> Void {
                let a = Array<Int>(10);
                for i in 0..10 { a[i] = i; }
                print(work(a));
            }
            """;
        Assert.Equal("19\n", Run(Source, fastLoops: 2));
        Assert.DoesNotContain("VelaNumeric.Remainder", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("while i < a.length && a[i] != x { i += 1; }")]
    [InlineData("while i < x { let kept = a[i]; a[i] = a[x]; a[x] = kept; i += 1; x -= 1; }")]
    [InlineData("for k in 0..a.length { if a[k] == x { return k; } }")]
    [InlineData("while i < a.length { x += a[i]; i += 1; }")]
    public void ALoopWithLittleWorkIsWrittenOnce(string loop)
    {
        // It usually ends soon, and the functions that call this one can have its code if it is short.
        var generated = GeneratedProgram.Generate($$"""
            fn work(a: Array<Int>, last: Int) -> Int {
                var i = 0;
                var x = last;
                {{loop}}
                x += 1;
                return i + x;
            }

            fn main() -> Void { print(work(Array<Int>(9), 8)); }
            """, optimize: true);
        Assert.DoesNotContain("Unsafe.Add", generated, StringComparison.Ordinal);
    }

    [Theory]

    // The normal loop, and the one without tests.
    [InlineData("for k in 0..n { s += a[k]; if s == 12345 { s = 0; } }", 2)]
    [InlineData("for k in 0..n { if s == 12345 { continue; } s += a[k]; }", 2)]

    // Nobody knows how many iterations there are, so the first two go before the tests.
    [InlineData("for k in 0..n { s += a[k] * a[k + n]; if s == 12345 { break; } }", 4)]
    [InlineData("var k = 0; while k < n { s += a[k] * a[k + n]; k += 1; if s == 12345 { s = 0; } }", 4)]

    // They cannot continue with the next iteration.
    [InlineData("for k in 0..n { s += a[k] * a[k + n]; if s == 12345 { continue; } if s == 0 { break; } }", 1)]
    [InlineData("var k = 0; while k < n { s += a[k] * a[k + n]; k += 1; if s == 12345 { continue; } s += 1; }", 1)]
    public void TheProgramHasABodyAsManyTimesAsItsLoopNeeds(string loop, int times)
    {
        var generated = GenerateLoop(loop);
        Assert.Equal(times, generated.Split("== 12345").Length - 1);
        Assert.Equal(times == 4, generated.Contains("while (false);", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("for k in 0..n {{ s += a[k];{0} }}", 18, 30)]
    [InlineData("for k in 0..n {{ s += a[k] * a[k + n]; if s == 0 {{ break; }}{0} }}", 6, 12)]
    [InlineData("var k = 0; while k < n {{ s += a[k] * a[k + n];{0} k += 1; }}", 6, 12)]
    public void ALoopWithMuchOtherWorkIsWrittenOnce(string loop, int few, int many)
    {
        Assert.Contains("Unsafe.Add", Generate(few), StringComparison.Ordinal);
        Assert.DoesNotContain("Unsafe.Add", Generate(many), StringComparison.Ordinal);

        string Generate(int statements) => GenerateLoop(string.Format(CultureInfo.InvariantCulture, loop, string.Concat(Enumerable.Repeat(" if s > n { s -= n; }", statements))));
    }

    [Theory]

    // One with more tests for each element needs more.
    [InlineData("for i in 0..n { s = s * 3 % 1000 + a[i]; }", 1, 0)]
    [InlineData("for i in 0..n { s = s * 3 % 1000 + a[i]; }", 2, 1)]
    [InlineData("let w = math.min(m, 1); for i in 0..n { s = s * 3 % 1000 + b[w * w + i * w + w]; }", 5, 0)]
    [InlineData("let w = math.min(m, 1); for i in 0..n { s = s * 3 % 1000 + b[w * w + i * w + w]; }", 6, 1)]
    public void TheTestsNeedEnoughIterations(string loop, int count, int fastLoops) => _ = Run(loop, count, fastLoops);

    [Fact]
    public void ALoopCountsWithTheSameNumbersOnEveryPlatform()
    {
        // In the browser, a nint has 32 bits, and the last number plus one does not fit.
        const string Source = """
            fn work(a: Array<Int>, n: Int, m: Int) -> Int {
                var s = 0;
                for i in 0..=2147483647 { if i >= n { break; } s += a[i] + a[i * m]; }
                for i in 0..=n - 1 step m { s += a[i]; }
                var i = 0;
                while i < n { s += a[i] * a[i * m]; i += 1; }
                return s;
            }

            fn main() -> Void { print(work(Array<Int>(9), 9, 1)); }
            """;
        _ = Run(Source, fastLoops: 2);
        Assert.DoesNotContain("nint __vela", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
    }

    private static string GenerateLoop(string loop) => GeneratedProgram.Generate($$"""
        fn work(a: Array<Int>, n: Int) -> Int {
            var s = 0;
            {{loop}}
            return s;
        }

        fn main() -> Void { print(work(Array<Int>(9), 4)); }
        """, optimize: true);

    private static void AssertMemory(string source)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = GeneratedProgram.Generate(source, optimize: true);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    /// <summary>Runs a body that computes a number and changes an array, and shows both or the failure.</summary>
    private static string Run(string body, int count, int fastLoops) => Run(Program(body, count), fastLoops);

    private static string Program(string body, int count) => Show + $$"""
        // The other array is longer, so only the first one can fail near its end.
        fn work(a: Array<Int>, b: Array<Int>, n: Int, m: Int) -> Int {
            var s = 0;
            {{body}}
            return s;
        }

        fn main() -> Void {
            let a = numbers({{count.ToString(CultureInfo.InvariantCulture)}});
            try { print(work(a, numbers(a.length + 8), a.length, 1000000000)); } catch VelaRuntimeException error { print(error.message); }
            show(a);
        }
        """;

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
