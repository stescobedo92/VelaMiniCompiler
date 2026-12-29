using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with random loops whose branches add to a variable or choose between two values. Many sums
/// overflow, many divisors are zero and many indexes are wrong, but only when their branch runs.
/// </summary>
internal sealed class RandomBranches(int seed)
{
    private const int Functions = 40;
    private const int Calls = 8;
    private static readonly string[] Comparisons = ["<", "<=", ">", ">=", "==", "!="];
    private static readonly string[] Ints = ["p", "q", "x", "x", "y", "y", "k", "k", "a[i]", "a[i]", "b[i]", "a[p]", "b[x & 7]", "i", "i", "c.size", "c.inner.size", "2147483647"];
    private static readonly string[] Longs = ["n", "t", "u[i]", "Long(x)", "Long(a[i])", "9223372036854775807L", "7919L"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();

    public static string Create(int seed) => new RandomBranches(seed).Write();

    private string Write()
    {
        _text.Append("""
            class Inner(start: Int) { var size: Int = start; }

            class Cell(start: Int) { var size: Int = start; var inner: Inner = Inner(start * 3); }

            fn ints(count: Int, seed: Int, scale: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = ((i * 7919 + seed * 104729) % 17 - 8) * scale; }
                return result;
            }

            fn longs(count: Int, seed: Int, scale: Long) -> Array<Long> {
                let result = Array<Long>(count);
                for i in 0..count { result[i] = Long((i * 31 + seed * 17) % 9 - 4) * scale; }
                return result;
            }

            fn smaller<T: Comparable>(one: T, other: T) -> Bool { return one < other; }

            fn places<T: Comparable>(items: List<T>, limit: T) -> Text {
                var before = 0;
                var after = 0;
                var steps = 0;
                for item in items {
                    if item < limit { before += 1; } else { after += 1; }
                    if item >= limit { steps -= 1; }
                }
                var m = 0;
                while m + 1 < items.count {
                    m = 2 * m + 1;
                    if m + 1 < items.count && items[m + 1] > items[m] { m += 1; }
                    if m < items.count && items[m] <= limit { steps += m; }
                }
                return $"{before} {after} {steps} {m}";
            }


            """);
        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);

            // One function for all the calls of a program takes .NET much longer to compile.
            Line(0, $"fn calls{index}() -> Void {{");
            for (var call = 0; call < Calls; call++)
            {
                var size = _random.Next(6) == 0 ? _random.Next(3) : 4 + _random.Next(30);
                var scale = Pick(["1", "1", "1", "1000003", "268435455"]);
                var longScale = Pick(["1L", "1L", "4294967296L", "2305843009213693951L"]);
                Line(1, $"print(l{index}(ints({size}, {call}, {scale}), ints({Math.Max(0, size - (_random.Next(5) == 0 ? 1 : 0))}, {call + 1}, 1), longs({size}, {call}, {longScale}), {_random.Next(-3, 9)}));");
            }

            Line(0, "}");
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"calls{index}();");
        }

        Line(1, "print(places<Int>([3, 1, 4, 1, 5, 9, 2, 6], 4));");
        Line(1, "print(places<Long>([3L, 1L, 4L, 1L, 5L, 9L, 2L, 6L], 4L));");
        Line(1, "print(places<Double>([3.5, 1.0, 4.0, -0.0, 0.0, 9.25], 0.0));");
        Line(1, "print(places<Text>([\"b\", \"a\", \"c\", \"a\", \"\", \"cc\"], \"b\"));");
        Line(0, "}");
        return _text.ToString();
    }

    private void WriteFunction(int index)
    {
        Line(0, $"fn l{index}(a: Array<Int>, b: Array<Int>, u: Array<Long>, k: Int) -> Text {{");
        foreach (var name in new[] { "p", "q" })
        {
            Line(1, $"var {name} = {Pick(["0", "1", "k", "7", "2147483640", "-2147483640"])};");
        }

        foreach (var name in new[] { "n", "t" })
        {
            Line(1, $"var {name} = {Pick(["0L", "1L", "Long(k)", "9223372036854775800L", "-9223372036854775800L"])};");
        }

        Line(1, "let cells = [Cell(k), Cell(2), Cell(-7)];");
        Line(1, "var step = 0;");
        Line(1, "try {");
        var isWhile = _random.Next(3) == 0;
        if (isWhile)
        {
            Line(2, "var i = 0;");
        }

        Line(2, isWhile ? $"while {Pick(["i < a.length", "i < b.length", "i < 12", "i + 2 < a.length", "i + 1 < b.length && step < 40"])} {{" : $"for i in {Pick(["0..", "0..", "0..", "0..", "0..", "-1..="])}a.length {{");
        Line(3, "step += 1;");
        Line(3, "let c = cells[step % 3];");
        Line(3, $"let x = {Pick(["step * 5 % 11 - 5", "k - step", "step & 3", "if step > 3 { a[step - 3] } else { 2 }"])};");
        Line(3, $"let y = {Pick(["x + 1", "step % 3", "k"])};");
        for (var count = 1 + _random.Next(4); count > 0; count--)
        {
            WriteBranch(3);
            if (isWhile && _random.Next(3) == 0)
            {
                // An index that a branch moves. Some copies of the loop do not test the indexes.
                Line(3, $"if {Pick([Condition(), "a[i + 1] > a[i]", "b[step & 3] > 2"])} {{ i += {Pick(["1", "1", "2"])}; }}");
                Line(3, $"p = {Pick(["a[i]", "a[i] + a[i + 1]", "b[i] * 2"])};");
            }
        }

        if (isWhile)
        {
            Line(3, "i += 1;");
        }

        Line(2, "}");
        Line(1, "} catch VelaRuntimeException error {");
        Line(2, "return $\"{p} {q} {n} {t} {step} {error.message}\";");
        Line(1, "}");
        Line(1, "return $\"{p} {q} {n} {t} {step}\";");
        Line(0, "}");
    }

    private void WriteBranch(int depth)
    {
        var condition = Condition();
        switch (_random.Next(7))
        {
            case 0 or 1:
                Line(depth, $"if {condition} {{ {Sum()} }}");
                break;
            case 2:
                Line(depth, $"if {condition} {{ {Sum()} {Sum()} }}");
                break;
            case 3:
                Line(depth, $"if {condition} {{ {Sum()} }} else {{ {Sum()} }}");
                break;
            case 4:
                var number = Pick(["p", "q"]);
                Line(depth, $"if {condition} {{ {number} = {IntValue()}; }} else {{ {number} = {IntValue()}; }}");
                break;
            case 5:
                var big = Pick(["n", "t"]);
                var test = _random.Next(2) == 0 ? $"{big} % 2L {Pick(["==", "!="])} 0L" : condition;
                Line(depth, $"if {test} {{ {big} = {LongValue(big)}; }} else {{ {big} = {LongValue(big)}; }}");
                break;
            default:
                Line(depth, $"if {Condition()} {{ step += 2; step -= 2; }} else if {condition} {{ {Sum()} }}{(_random.Next(2) == 0 ? $" else {{ {Sum()} }}" : string.Empty)}");
                break;
        }
    }

    private string Condition() => _random.Next(13) switch
    {
        0 or 1 => $"{Pick(Ints)} {Pick(Comparisons)} {Pick(Ints)}",
        2 => $"{Pick(Longs)} {Pick(Comparisons)} {Pick(Longs)}",
        3 => $"{Pick(["x", "p", "a[i]"])} % 2 {Pick(["==", "!="])} 0{Pick([string.Empty, string.Empty, "L"])}",
        4 => $"x {Pick(Comparisons)} {_random.Next(-4, 5)} {Pick(["&&", "||"])} y {Pick(Comparisons)} {Pick(["k", "2", "x"])}",
        5 => $"i >= 0 && i < {Pick(["a", "b"])}.length && {Pick(["a[i]", "b[i]"])} {Pick(Comparisons)} {Pick(["x", "k", "0"])}",
        6 => $"!({Pick(Ints)} {Pick(Comparisons)} {Pick(Ints)}{Pick([string.Empty, " && a[p] > 0", " || b[i] < 3"])})",
        7 => $"smaller<{Pick(["Int>(x, a[i]", "Long>(n, u[i]", "Double>(Double(x), 0.5"])})",
        8 => $"{Pick(["x", "y", "a[i]"])} {Pick([">=", ">"])} {_random.Next(-6, 3)} && x {Pick(["<", "<="])} {Pick(["a.length", "k", _random.Next(-4, 8).ToString(CultureInfo.InvariantCulture)])}",
        9 => $"{Pick(["Double(x) * 0.5", "Double(a[i])", "Float(k)"])} {Pick(Comparisons)} {Pick(["Double(y)", "0.5", "Double(a[p])"])}{Pick([string.Empty, " && x < 4", " || 1.5 < Double(k)"])}",
        10 => $"{Pick(["Decimal(x)", "Decimal(a[i])"])} {Pick(Comparisons)} {Pick(["0.5m", "Decimal(k)"])}{Pick([string.Empty, $" && UInt(y & 7) {Pick(Comparisons)} 3U", $" || !(Float(x) {Pick(Comparisons)} 1.0f)"])}",
        11 => $"{Pick([string.Empty, "!"])}(({Pick(Ints)} {Pick(Comparisons)} {Pick(Ints)}) {Pick(["==", "!="])} (Float({Pick(Ints)}) {Pick(Comparisons)} {Pick(["Float(a[i])", "0.5f"])}))",
        _ => $"p > 0 && a[p - 1] {Pick(Comparisons)} {Pick(["a[p]", "k"])}"
    };

    private string Sum() => _random.Next(3) == 0
        ? $"{Pick(["n", "t"])} {Pick(["+=", "-="])} {LongValue("n")};"
        : _random.Next(4) == 0 ? $"p = p {Pick(["+", "-"])} {IntValue()};" : $"{Pick(["p", "q"])} {Pick(["+=", "-="])} {IntValue()};";

    private string IntValue() => _random.Next(8) switch
    {
        0 or 1 => _random.Next(1, 4).ToString(CultureInfo.InvariantCulture),
        2 => $"{Pick(Ints)} {Pick(["+", "-", "*"])} {Pick(Ints)}",
        3 => $"{Pick(Ints)} {Pick(["/", "%"])} {Pick(["2", "3", "x", "k", "y"])}",
        4 => $"3 * {Pick(Ints)} + 1",
        5 => $"a[{Pick(["i - 1", "p", "x"])}]",
        _ => Pick(Ints)
    };

    private string LongValue(string name) => _random.Next(9) switch
    {
        0 or 1 => $"{name} / 2L",
        2 => $"3L * {name} + 1L",
        3 => $"{Pick(Longs)} {Pick(["+", "-", "*"])} {Pick(Longs)}",
        4 => $"{name} - 1L",
        5 => $"Long({Pick(Ints)})",

        // An Int that a Long receives can still overflow as an Int.
        6 => IntValue(),
        7 => $"{Pick(["p", "x"])} / 2L * {Pick(["k", "1000003"])} + {Pick(Longs)}",
        _ => Pick(Longs)
    };

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(text).Append('\n');
}
