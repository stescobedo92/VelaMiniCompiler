using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with loops that move an index over the elements of an array or a list, or with conditions on
/// several elements. Many of them leave the elements, and the numbers are often the smallest or the largest ones.
/// </summary>
internal sealed class RandomScans(int seed, bool hasConditions)
{
    private const int Functions = 40;
    private const int Calls = 6;
    private static readonly string[] Comparisons = ["<", "<=", ">", ">=", "==", "!="];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private int _identifier;

    /// <param name="hasConditions">Whether the program has conditions on several elements instead of loops that move an index.</param>
    public static string Create(int seed, bool hasConditions) => new RandomScans(seed, hasConditions).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.text as text;

            struct Tally {
                var hits: Int;
                var sum: Int;
                fn add(value: Int) -> Void { self.hits += 1; self.sum = (self.sum ^ value) & 65535; }
            }

            struct Pair { var tally: Tally; var other: Int; }

            class Source(first: Int) {
                var asked: Int = first;
                fn more() -> Bool { self.asked += 1; return self.asked % 211 != 0; }
            }

            fn ints(count: Int, seed: Int, mask: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = i * i * 7 + seed * 13 & mask; }
                return result;
            }

            fn longs(from: Array<Int>) -> Array<Long> {
                let result = Array<Long>(from.length);
                for i in 0..from.length { result[i] = Long(from[i]) - 1L; }
                return result;
            }

            fn flags(from: Array<Int>, bit: Int) -> Array<Bool> {
                let result = Array<Bool>(from.length + 1);
                for i in 0..from.length { result[i] = (from[i] & bit) == 0; }
                return result;
            }

            fn reals(from: Array<Int>) -> Array<Double> {
                let result = Array<Double>(from.length);
                for i in 0..from.length { result[i] = if from[i] == 0 { -0.0 } else { Double(from[i]) }; }
                return result;
            }

            fn items(from: Array<Int>) -> List<Int> {
                let result = List<Int>();
                for x in from { result.append(x); }
                return result;
            }


            """);
        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);

            // One function for all the calls of a program takes .NET much longer to compile.
            Line(0, $"fn calls{index}() -> Void {{");
            for (var call = 0; call < Calls; call++)
            {
                WriteCall(index, call);
            }

            Line(0, "}");
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"calls{index}();");
        }

        Line(0, "}");
        return _text.ToString();
    }

    private void WriteFunction(int index)
    {
        // A loop inside a try has only one version.
        var isGuarded = _random.Next(8) == 0;
        Line(0, $"fn f{index}(a: Array<Int>, b: Array<Int>, u: Array<Long>, p: Array<Bool>, q: Array<Bool>, d: Array<Double>, s: List<Int>, g: Tally, source: Source, from: Int, to: Int, first: Int, last: Int, x: Int, depth: Int) -> Text {{");
        Line(1, "var i = from;");
        Line(1, "var j = to;");
        Line(1, "var total = 0;");
        Line(1, "var sum = 0L;");
        Line(1, "var seen = false;");
        Line(1, "var word = \"\";");
        Line(1, "var c = b;");
        Line(1, "let own = Tally(0, 1);");
        Line(1, "let pair = Pair(Tally(2, 3), 4);");
        Line(1, "let view = text.trim(\" one more \");");
        Line(1, "let marks = Array<Bool>(2000);");
        Line(1, "let año = Array<Int>(16);");
        if (isGuarded)
        {
            Line(1, "try {");
        }

        if (hasConditions)
        {
            var isCounted = _random.Next(4) > 0;
            Line(1, isCounted ? $"for k in {Pick(["first", "first", "0"])}..{Pick(["last", "last", "a.length", "=last", "=3 * last step 3"])} {{"
                : $"var k = first; while k < {Pick(["last", "a.length"])}{Pick(["", "", " && source.more()", " && total < 50"])} {{");
            WriteCondition(2, index);
            if (_random.Next(6) == 0)
            {
                WriteScan(2, "i", isUp: true);
            }

            if (_random.Next(2) == 0)
            {
                WriteCondition(2, index);
            }

            WriteUse(2);
            Line(1, isCounted ? "}" : "k += 1; }");
        }
        else
        {
            // The second version is only for loops that look long when they start.
            var hasCounter = _random.Next(4) == 0;
            Line(1, hasCounter ? $"for k in 0..{Pick(["3", "last", "300", "300"])} {{" : $"var k = 0; var stop = 300; while k < stop{Pick(["", "", " && i <= j", " && i < a.length", " && source.more()"])} {{");
            WriteScan(2, "i", _random.Next(4) > 0);
            if (_random.Next(3) > 0)
            {
                WriteScan(2, "j", _random.Next(4) == 0);
            }

            WriteUse(2);
            if (_random.Next(4) == 0)
            {
                WriteRepetition(2, index);
            }

            Line(1, hasCounter ? "}" : $"k += 1; if k == {Pick(["3", "last", "50"])} {{ stop = 0; }} }}");
        }

        if (isGuarded)
        {
            Line(1, "} catch VelaRuntimeException error {");
            Line(2, "return $\"{i} {j} {total} {sum} {seen} {word} {own.hits} {own.sum} {error.message}\";");
            Line(1, "}");
        }

        Line(1, "return $\"{i} {j} {total} {sum} {seen} {word} {c.length} {own.hits} {own.sum} {pair.tally.sum} {pair.other} {g.hits} {g.sum} {source.asked} {marks[7]} {año[5]}\";");
        Line(0, "}");
        Line(0, string.Empty);
    }

    /// <summary>Writes a call of the function to itself, whose loops change the forecast of the one that is running.</summary>
    private void WriteRepetition(int level, int index) =>
        Line(level, $"if depth > 0 && (k == 2 || k == 5) {{ word = f{index}(a, b, u, p, q, d, s, own, source, from, to, first, last, x, depth - 1); }}");

    private void WriteCall(int index, int call)
    {
        var name = $"{index}_{call}";
        var size = Pick(["0", "1", "3", "4", "5", "9", "17", "40", "300"]);
        var count = int.Parse(size, CultureInfo.InvariantCulture);
        Line(1, $"let a{name} = ints({size}, {call}, {Pick(["0", "1", "3", "15"])});");
        if (count > 0 && _random.Next(2) == 0)
        {
            Line(1, $"a{name}[{_random.Next(count)}] = {Pick(["2147483647", "-2147483647 - 1", "7", "3"])};");
        }

        Line(1, $"let b{name} = {(_random.Next(3) == 0 ? $"a{name}" : $"ints({Math.Max(0, count + _random.Next(-1, 2))}, {call + 1}, {Pick(["0", "1", "3"])})")};");
        Line(1, "try {");
        Line(2, $"print($\"f{name} {{f{index}(a{name}, b{name}, longs(a{name}), flags(a{name}, 1), flags(b{name}, 2), reals(a{name}), items(a{name}), Tally({call}, 1), Source({_random.Next(211)}), {Edge()}, {Edge()}, {_random.Next(-1, 2)}, {_random.Next(count + 2)}, {Pick(["0", "1", "3", "7", "-1", "2147483647", "-2147483647 - 1", size])}, {_random.Next(3)})}}\");");
        Line(1, "} catch VelaRuntimeException error {");
        Line(2, "print(error.message);");
        Line(1, "}");
        Line(1, $"var text{name} = \"\";");
        Line(1, $"for x in a{name} {{ text{name} += $\"{{x}} \"; }}");
        Line(1, $"print(text{name});");

        string Edge() => _random.Next(3) switch
        {
            0 => _random.Next(count + 1).ToString(CultureInfo.InvariantCulture),
            1 => Pick(["0", "0", $"{size} - 1", size]),
            _ => Pick(["-1", $"{size} + 1", "2147483647", "2147483646", "-2147483647 - 1"])
        };
    }

    private void WriteScan(int level, string index, bool isUp)
    {
        var step = _random.Next(3) == 0 ? $"{index} = {index} {(isUp ? "+" : "-")} 1;" : $"{index} {(isUp ? "+=" : "-=")} 1;";
        var test = Test(index, isSimple: _random.Next(8) > 0);
        var bound = _random.Next(3) == 0 ? string.Empty
            : _random.Next(4) == 0 ? $"{Limit(isUp)} {(isUp ? Pick([">", ">="]) : Pick(["<", "<="]))} {index}"
            : $"{index} {(isUp ? Pick(["<", "<="]) : Pick([">", ">="]))} {Limit(isUp)}";
        var condition = bound.Length == 0 ? test : _random.Next(5) == 0 ? $"{test} && {bound}" : $"{bound} && {test}";
        Line(level, $"while {condition} {{ {step} }}");
    }

    private string Limit(bool isUp) => isUp ? Pick(["a.length", "a.length", "b.length", "to", "x", "7", "s.count"]) : Pick(["0", "0", "from", "x", "2", "-1"]);

    /// <summary>Writes what a loop does after its scans: it reads and changes elements, and moves the indexes.</summary>
    private void WriteUse(int level)
    {
        for (var count = _random.Next(4); count > 0; count--)
        {
            Line(level, Pick(
            [
                "if i <= j { let t = a[i]; a[i] = a[j]; a[j] = t; i += 1; j -= 1; }",
                "let n = a[i]; i += 1; total += n & 7;",
                "a[i + 1] = a[i]; i += 1;",
                "a[i] = i; i = i * 2;",
                "i = a[i]; i += 1;",
                "total += b[j - 1] & 3; j -= 1;",
                "let n = d[i]; i += 1; if n > 2.0 { total += 1; }",
                "if a[j] > 1 || b[i] > 1 { i += 1; } else { j -= 1; }",
                "if s[i] > 1 { i += 2; }",
                "total += Int(u[j]) & 7; j += 1;",
                "i += 1;",
                "j -= 1;",
                "sum += Long(i) * 3L;",
                "seen = !seen;",
                "if total % 7 == 1 { word += \"w\"; }",
                "if k == 2 { c = a; } total += c[k] & 3;",
                "own.add(k);",
                "own.sum = total & 7;",
                "pair.tally.add(total); pair.other += 1;",
                "g.add(k); g.hits += 1;",
                "if k < text.length(view) { total += text.code_at(view, k) & 7; }",
                "marks[k] = true; if marks[total & 1023] { total += 1; }",
                "marks[i] = !marks[i];",
                "año[k & 15] += 1; total += año[total & 15];",
                "if k == 3 { word = $\"{pair.other}:12:30\"; }"
            ]).Replace("let n =", $"let n{++_identifier} =", StringComparison.Ordinal).Replace("n & 7", $"n{_identifier} & 7", StringComparison.Ordinal).Replace("if n >", $"if n{_identifier} >", StringComparison.Ordinal));
        }
    }

    private void WriteCondition(int level, int index)
    {
        // Most of the conditions are simple, because the others seldom have a version with one jump.
        var isSimple = _random.Next(4) > 0;
        var chain = Pick(["&&", "||"]);
        var tests = Enumerable.Range(0, isSimple ? _random.Next(3, 5) : _random.Next(2, 6)).Select(_ => _random.Next(8) switch
        {
            0 => $"({Test(Index(isSimple), isSimple: true)} {Pick(["&&", "||"])} {Test(Index(isSimple), isSimple: true)})",
            1 => Pick(["k < last", "x > 1", "total < 5"]),
            _ => Test(Index(isSimple), isSimple || _random.Next(4) > 0)
        });
        Line(level, _random.Next(5) == 0
            ? $"let ok{++_identifier} = {string.Join($" {chain} ", tests)}; if ok{_identifier} {{ total += 1; }} else {{ total += 2; }}"
            : $"if {string.Join($" {chain} ", tests)} {{ total += 1; {Pick(["", "", "a[k] = total & 3;", "i += 1;", "p[k] = !p[k];", "seen = !seen;", "c = a;", "own.add(k);", "g.sum += 1;"])} }}");
        if (_random.Next(8) == 0)
        {
            WriteRepetition(level, index);
        }
    }

    private string Index(bool isSimple) => isSimple || _random.Next(2) == 0
        ? Pick(["k", "k", "k", "k", "k + 1", "k - 1", "k + x", "x - k", "x - k + last", "x + k - 1", "x", "x * last + k", "k - first", "0"])
        : Pick(["k * 2", "a[k]", "i + k", "i", "j", "k + 1 - 1 + 1"]);

    private string Test(string index, bool isSimple)
    {
        var comparison = Pick(Comparisons);

        // A loop with real numbers has only one version, and so does a condition with a list.
        var (element, value) = _random.Next(isSimple ? 24 : 28) switch
        {
            < 9 => ($"{Pick(["a", "a", "a", "a", "a", "b", "b", "b", "s"])}[{index}]", Pick(["x", "x", "1", "0", "3", "-1", "2147483647", "total"])),
            < 13 => ($"u[{index}]", Pick(["x", "1", "1L", "-1L", "Long(x)", "4294967296L"])),
            13 => ($"d[{index}]", Pick(["x", "1.0", "0.0", "2.5", "-0.0"])),
            < 24 => ($"{Pick(["p", "q"])}[{index}]", string.Empty),
            _ => ($"a[{index}]", Pick(["x + 1", "b[0]", $"b[{index}]", "a[x]", "1.5", "2L", "a.length"]))
        };
        return value.Length == 0 ? Pick(["", "!", "!"]) + element
            : _random.Next(5) == 0 ? $"{value} {comparison} {element}"
            : _random.Next(10) == 0 ? $"!({element} {comparison} {value})"
            : $"{element} {comparison} {value}";
    }

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int level, string text) => _text.Append(' ', level * 4).Append(CultureInfo.InvariantCulture, $"{text}").Append('\n');
}
