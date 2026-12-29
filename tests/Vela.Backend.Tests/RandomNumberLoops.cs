using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with the loops that the compiler computes several iterations at a time: products of matrices,
/// sums of divisions, rows of a table that depend on the element before, and operations that are repeated until a number is
/// too large. Many of them fail in the middle, and some parameters are the same array.
/// </summary>
internal sealed class RandomNumberLoops(int seed)
{
    private const int Functions = 40;
    private const int Calls = 6;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();

    public static string Create(int seed) => new RandomNumberLoops(seed).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.math as math;

            fn cell(i: Int, j: Int) -> Double { return 1.0 / Double((i + j) * (i + j + 1) / 2 + i + 1); }
            fn mixed(i: Int, j: Int, x: Double) -> Double { return Double(i * 3 - j) / (x + Double(j)); }
            fn square(x: Double) -> Double { return x * x; }
            fn pick(v: Array<Double>, i: Int) -> Double { return v[i]; }
            fn weight(v: Array<Double>, i: Int, x: Double) -> Double { return x / v[i]; }
            fn chosen(v: Array<Int>, i: Int) -> Int { return v[i]; }

            fn show(a: Array<Double>) -> Void {
                var text = "  ";
                for x in a { text += $"{x} "; }
                print(text);
            }

            fn show_row(a: Array<Int>) -> Void {
                var text = "  ";
                for x in a { text += $"{x} "; }
                print(text);
            }

            fn reals(count: Int, seed: Int, scale: Double) -> Array<Double> {
                let result = Array<Double>(count);
                for i in 0..count { result[i] = Double((i * 7919 + seed * 104729) % 23 - 7) * scale; }
                return result;
            }

            fn ints(count: Int, seed: Int, first: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = first + (i * 7919 + seed * 104729) % 19; }
                return result;
            }


            """);
        for (var index = 0; index < Functions; index++)
        {
            switch (index % 4)
            {
                case 0:
                    WriteProduct(index);
                    break;
                case 1:
                    WriteSum(index);
                    break;
                case 2:
                    WriteRow(index);
                    break;
                default:
                    WriteRepetition(index);
                    break;
            }
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"calls{index}();");
        }

        Line(0, "}");
        return _text.ToString();
    }

    /// <summary>Writes a loop that adds to the same elements in each iteration.</summary>
    private void WriteProduct(int index)
    {
        var isList = _random.Next(4) == 0;
        var type = isList ? "List<Array<Double>>" : "Array<Double>";
        string Element(string name, string row, string column) => isList ? $"{name}[{row}][{column}]" : $"{name}[{row} * w + {column}]";
        Line(0, $"fn f{index}(a: {type}, b: {type}, c: {type}, n: Int, w: Int, h: Int, y: Double) -> Void {{");
        var isNested = _random.Next(3) != 0;
        if (isNested)
        {
            Line(1, "for i in 0..h {");
        }
        else
        {
            Line(1, "let i = 1;");
        }

        var depth = isNested ? 2 : 1;
        Line(depth, $"for k in {Pick(["0", "0", "0", "1", "k0"]).Replace("k0", "h - n", StringComparison.Ordinal)}..{Pick(["n", "n", "n", "n + 1"])} {{");
        var names = new List<string> { "y", "2.0", "Double(k)" };
        if (_random.Next(4) != 0)
        {
            Line(depth + 1, $"let x = {Pick([Element("a", "i", "k"), Element("a", "i", "k"), Element("a", "k", "i"), Element("a", "i", "k") + " * y", "y / " + Element("a", "i", "k"), "1.0 / (" + Element("a", "i", "k") + " * 1.0e3)", "Double(k) * 0.5 + y", "1.0e300 * Double(k)", "math.abs(y) - Double(i)", isList ? "pick(a[i], k)" : "pick(c, i * w + k)", isList ? "pick(c[0], k)" : "pick(c, k)", isList ? "pick(b[k], i)" : "pick(b, k * w)"])};");
            names.AddRange(["x", "x", "x", "x"]);
        }

        var row = "k";
        if (_random.Next(5) == 0)
        {
            Line(depth + 1, $"let r = k{Pick([" + 1", " - 1", " + 2147483640", string.Empty])};");
            row = Pick(["r", "k"]);
        }

        Line(depth + 1, $"for j in {Pick(["0", "0", "0", "1", "2"])}..{Pick(["w", "w", "w", "w - 1", "w - i"])} {{");
        var read = Element("b", row, "j");
        var written = Element("c", "i", "j");
        if (!isList && _random.Next(3) == 0)
        {
            Line(depth + 2, $"let start = {row} * w{Pick([" + 1", " - 1", " + 2147483500", string.Empty])};");
            Line(depth + 2, "let at = start + j;");
            Line(depth + 2, "let to = i * w + j;");
            (read, written) = ("b[at]", Pick([written, "c[to]"]));
        }

        var factor = Pick([.. names]);
        var other = Pick([read, read, read, Element("a", "i", "k"), Element("c", row, "j"), $"(-{read})"]);
        var value = Pick([
            $"{factor} * {other}", $"{factor} * {other}", $"{other} * {factor}", $"{other} / {factor}", $"{factor} / {other}",
            $"{factor} * {other} + {Element("a", row, "j")}", $"({factor} + {other}) * 0.5", other, factor, $"{factor} * {other} * {Pick([.. names])}", $"math.sqrt({other})",
            $"{factor} * {(isList ? $"pick(b[{row}], j)" : $"pick(b, {row} * w + j)")}", isList ? "pick(c[i], 0) * y" : $"{factor} * pick(c, {row} * w + j)"]);
        Line(depth + 2, $"{written} {Pick(["+=", "+=", "+=", "-=", "-=", "*=", "="])} {value};");
        Line(depth + 1, "}");
        Line(depth, "}");
        if (isNested)
        {
            Line(1, "}");
        }

        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < Calls; call++)
        {
            var (width, height) = (_random.Next(5) == 0 ? _random.Next(1, 16) : _random.Next(16, 28), _random.Next(2, 12));
            var scale = Pick(["0.25", "0.25", "1.0", "1.0e100", "1.0e152", "3.0e153", "1.0e307"]);
            foreach (var name in new[] { "a", "b", "c" })
            {
                var length = _random.Next(6) == 0 ? "- 1" : "+ 0";
                var shared = name != "a" && _random.Next(6) == 0;
                if (isList)
                {
                    Line(1, $"let {name}{call} = {(shared ? $"a{call}" : "List<Array<Double>>()")};");
                    Line(1, shared ? string.Empty : $"for row in 0..{height} {length} {{ {name}{call}.append(reals({width}, row + {_random.Next(50)}, {scale})); }}");
                }
                else
                {
                    Line(1, $"let {name}{call} = {(shared ? $"a{call}" : $"reals({width * height} {length}, {_random.Next(50)}, {scale})")};");
                }
            }

            if (_random.Next(3) == 0)
            {
                Line(1, $"b{call}{(isList ? $"[{_random.Next(height - 1)}][{_random.Next(width)}]" : $"[{_random.Next((width * height) - 1)}]")} = 1.7e308;");
            }

            Attempt(1, $"f{index}(a{call}, b{call}, c{call}, {(_random.Next(5) == 0 ? _random.Next(height + 1) : height)}, {width}, {height}, {Pick(["0.5", "0.0", "-3.0", "1.0e10"])});");
            Line(1, isList ? $"for row in c{call} {{ show(row); }}" : $"show(c{call});");
        }

        Line(0, "}");
    }

    /// <summary>Writes a loop that adds or subtracts numbers that need a division.</summary>
    private void WriteSum(int index)
    {
        Line(0, $"fn f{index}(v: Array<Double>, w: Array<Double>, from: Int, to: Int, m: Int, y: Double) -> Double {{");
        Line(1, $"var sum = {Pick(["0.0", "0.0", "y", "1.0e308"])};");
        Line(1, $"for j in from..{Pick(["", "", "="])}to {{");
        var reals = new List<string> { "y", "1.0", "0.5", "Double(j)", "v[j]", "v[j]", "w[j]", "Double(j + 1)", "v[j - m]" };
        var ints = new List<string> { "j", "m", "j", "(j + 1)", "j * m", "(m - j)" };
        if (_random.Next(3) == 0)
        {
            Line(2, $"let k = {Int(ints, 2)};");
            ints.AddRange(["k", "k"]);
            reals.Add("v[k]");
        }

        if (_random.Next(2) == 0)
        {
            Line(2, $"let x = {Real(reals, ints, 2)};");
            reals.AddRange(["x", "x", "x"]);
        }

        var numerator = Real(reals, ints, 1);
        var value = Pick([
            $"{numerator} / {Real(reals, ints, 1)}", $"{numerator} / ({Real(reals, ints, 2)})", $"1.0 / Double({Int(ints, 3)})", $"cell(j, m) * {numerator}", $"cell(m, j) * v[j]",
            $"mixed(j, m, {Pick(["y", "2.0"])})", $"math.sqrt({Real(reals, ints, 2)})", $"{numerator} / math.min({Real(reals, ints, 1)}, 3.0)", $"math.abs({numerator}) / (1.0 + square({Real(reals, ints, 1)}))",
            $"math.sqrt(math.abs({numerator})) / {Pick(["y", "2.0"])}", $"pick(v, j) / {Real(reals, ints, 1)}", $"weight(v, j, {Pick(["y", "x0", "1.0"]).Replace("x0", reals[^1], StringComparison.Ordinal)})", $"square({reals[^1]}) / {Real(reals, ints, 1)}"]);
        Line(2, Pick(["sum += V;", "sum += V;", "sum -= V;", "sum = sum + V;", "sum = sum - V;", "sum *= V;"]).Replace("V", value, StringComparison.Ordinal));
        Line(1, "}");
        Line(1, "return sum;");
        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < Calls * 2; call++)
        {
            var count = _random.Next(6) == 0 ? _random.Next(4) : _random.Next(8, 40);
            var from = _random.Next(3) == 0 ? _random.Next(-1, 4) : _random.Next(4) == 0 ? Pick([46330, 65530, 2147483600]) : 1;
            var scale = Pick(["1.0", "0.1", "0.1", "1.0e150", "1.0e307"]);
            Attempt(1, $"print($\"l {{f{index}(reals({count + 5}, {_random.Next(50)}, {scale}), reals({count + _random.Next(2, 5)}, {_random.Next(50)}, {scale}), {from}, {Math.Min(int.MaxValue, (long)from + count)}, {Pick(["0", "1", "1", "2", "3", "-1", "46340"])}, {Pick(["0.5", "0.0", "2.0", "-3.0", "1.0e200"])})}}\");");
        }

        Line(0, "}");
    }

    private string Int(List<string> names, int depth) => depth == 0 || _random.Next(4) == 0
        ? Pick([.. names])
        : $"({Int(names, depth - 1)} {Pick(["+", "+", "*", "-"])} {(_random.Next(3) == 0 ? Pick(["1", "2", "7"]) : Int(names, depth - 1))}){Pick([string.Empty, string.Empty, " / 2", " % 7"])}";

    private string Real(List<string> names, List<string> ints, int depth) => (depth == 0 || _random.Next(4) == 0) switch
    {
        true => _random.Next(5) == 0 ? $"Double({Int(ints, 2)})" : Pick([.. names]),
        _ => $"({Real(names, ints, depth - 1)} {Pick(["+", "*", "*", "-", "/"])} {Real(names, ints, depth - 1)})"
    };

    /// <summary>Writes a loop whose elements are the smallest or the largest of some numbers and the element before.</summary>
    private void WriteRow(int index)
    {
        var isTable = _random.Next(4) == 0;
        var (above, current) = isTable ? ("t[(r - 1) * n + ", "t[r * n + ") : ("p[", "c[");
        var isSmallest = _random.Next(2) == 0;
        Line(0, isTable
            ? $"fn f{index}(t: Array<Int>, u: Array<Int>, q: Array<Int>, r: Int, n: Int, gap: Int) -> Void {{"
            : $"fn f{index}(p: Array<Int>, u: Array<Int>, q: Array<Int>, c: Array<Int>, r: Int, n: Int, gap: Int) -> Void {{");
        Line(1, $"for j in {Pick(["1", "1", "1", "2", "gap"])}..{Pick(["n", "n", "n", "=n", "n - 1"])} {{");
        var numbers = new List<string> { $"{above}j - 1]", $"{above}j]", "u[j - 1]", "q[j]", "u[r]", "1", "gap", _random.Next(4) == 0 ? $"chosen({(isTable ? "t" : "c")}, j)" : "q[j - 1]" };
        Line(2, $"var x = {Number(numbers, 1)};");
        numbers.Add("x");
        for (var count = _random.Next(4); count > 0; count--)
        {
            switch (_random.Next(5))
            {
                case 0:
                    var name = $"y{count}";
                    Line(2, $"let {name} = {Number(numbers, 2)};");
                    numbers.Add(name);
                    break;
                case 1:
                    Line(2, $"if {Test(numbers)} {{ x {Pick(["+=", "-=", "="])} {Number(numbers, 1)}; }}{(_random.Next(2) == 0 ? $" else {{ x += {Number(numbers, 0)}; }}" : string.Empty)}");
                    break;
                case 2:
                    var smaller = Number(numbers, 1);
                    var equal = Pick([string.Empty, "="]);
                    Line(2, _random.Next(2) == 0
                        ? $"if {smaller} {(isSmallest ? "<" : ">")}{equal} x {{ x = {smaller}; }}"
                        : $"if x {(isSmallest ? ">" : "<")}{equal} {smaller} {{ x = {smaller}; }}");
                    break;
                case 3:
                    Line(2, $"x = if {Test(numbers)} {{ {Number(numbers, 1)} }} else {{ {Number(numbers, 1)} }};");
                    break;
                default:
                    Line(2, $"x = math.{Pick(["min", "max"])}(x, {Number(numbers, 1)});");
                    break;
            }
        }

        var step = $"{current}j - 1]{(_random.Next(8) == 0 ? string.Empty : $" {(isSmallest ? "+" : "-")} {Pick(["1", "1", "2", "gap", "0", "u[r]"])}")}";
        Line(2, Pick([$"if {step} {(isSmallest ? "<" : ">")} x {{ x = {step}; }}", $"x = math.{(isSmallest ? "min" : "max")}({step}, x);", $"x = math.{(isSmallest ? "min" : "max")}(x, {step});"]));
        if (_random.Next(5) == 0)
        {
            Line(2, $"x {Pick(["+=", "-="])} {Pick(["1", "gap", "q[j]"])};");
        }

        Line(2, $"{current}j] = x;");
        Line(1, "}");
        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < Calls; call++)
        {
            var size = _random.Next(6) == 0 ? _random.Next(2, 16) : _random.Next(17, 50);
            string Row(int count) => $"ints({count - (_random.Next(8) == 0 ? 1 : 0)}, {_random.Next(50)}, {Pick(["0", "0", "0", "-9", "268435440", "2147483600", "-2147483640"])})";
            Line(1, $"let u{call} = ints({size + 1}, {_random.Next(50)}, 0);");
            Line(1, $"let q{call} = {Row(size + 1)};");
            if (isTable)
            {
                Line(1, $"let t{call} = {Row((size * 3) + 1)};");
            }
            else
            {
                Line(1, $"let p{call} = {Row(size + 1)};");
                Line(1, $"let c{call} = {(_random.Next(6) == 0 ? $"{Pick(["p", "q", "u"])}{call}" : $"ints({size + 1}, {_random.Next(50)}, {Pick(["0", "5", "2147483600"])})")};");
            }

            if (_random.Next(4) == 0)
            {
                Line(1, $"{(isTable ? "t" : "p")}{call}[{_random.Next(1, size - 1)}] = {Pick(["2147483647", "-2147483647", "268435455", "268435456", "-268435456", "-268435457"])};");
            }

            Attempt(1, $"f{index}({(isTable ? $"t{call}" : $"p{call}")}, u{call}, q{call}, {(isTable ? string.Empty : $"c{call}, ")}{_random.Next(1, 3)}, {size}, {Pick(["1", "1", "2", "0", "-1", "1048576", "1048577", "300000000"])});");
            Line(1, $"show_row({(isTable ? "t" : "c")}{call});");
        }

        Line(0, "}");
    }

    private string Number(List<string> names, int depth) => depth == 0 || _random.Next(3) == 0
        ? Pick([.. names])
        : $"{Pick([.. names])} {Pick(["+", "+", "-"])} {(depth > 1 && _random.Next(3) == 0 ? $"({Number(names, depth - 1)})" : Pick([.. names]))}";

    private string Test(List<string> names)
    {
        var test = $"{Number(names, 1)} {Pick(["==", "!=", "!=", "<", "<=", ">", ">="])} {Number(names, 0)}";
        return _random.Next(5) switch
        {
            0 => $"{test} {Pick(["&&", "||"])} {Number(names, 0)} {Pick(["==", "<", ">"])} {Number(names, 0)}",
            1 => $"!({test})",
            _ => test
        };
    }

    /// <summary>Writes a loop whose iterations repeat some operations until a condition is false.</summary>
    private void WriteRepetition(int index)
    {
        Line(0, $"fn f{index}(v: Array<Double>, from: Int, to: Int, limit: Int, y: Double) -> Double {{");
        Line(1, "var total = 0.0;");
        Line(1, "var steps = 0;");
        if (_random.Next(2) == 0)
        {
            Line(1, $"for unused in 0..{_random.Next(3)} {{ steps += unused; }}");
        }

        Line(1, $"for n in from..{Pick([string.Empty, string.Empty, "="])}to {{");
        var outside = new List<string> { "y", "0.5", "2.0", "Double(n)", "Double(limit)" };
        if (_random.Next(8) == 0)
        {
            Line(2, $"let k = n * {_random.Next(1, 4)};");
            outside.Add("Double(k)");
        }

        Line(2, $"{Pick(["let", "let", "var"])} c = {(_random.Next(6) == 0 ? "pick(v, n)" : Repeated(outside, 2))};");
        outside.Add("c");
        outside.Add("c");
        Line(2, $"var a = {Pick(["0.0", "1.0", "y", "c", "Double(n)"])};");
        Line(2, $"var b = {Pick(["0.0", "0.5", "c * 0.5", "y"])};");
        var counter = Pick(["0", "0", "0", "0", "0", "1", "1", "n % 3", "limit - 9"]);
        Line(2, $"var i = {counter};");
        var names = new List<string>(outside) { "a", "a", "b", "b" };
        if (_random.Next(5) == 0)
        {
            names.Add(Pick(["Double(i)", "Double(i * 2 + 1)", "Double(i * n - 7)", "Double(i * 200000000)"]));
        }

        if (_random.Next(6) == 0)
        {
            names.Add(Pick(["pick(v, 1)", "v[1]", "weight(v, 1, y)"]));
        }

        var count = Pick(["i < limit", "i < limit", "i < limit", "i < 30", "limit > i", "i < 12", "i < limit - 1"]);
        var end = Pick(["a * a + b * b <= 4.0", "a * a <= 1.0e3", "math.abs(a - b) > 0.001", "a < c + 100.0", "a * a - b > -50.0", "math.sqrt(a * a) < 1.0e200", $"{Repeated(names, 1)} {Pick(["<", "<=", ">", ">="])} {Repeated(names, 1)}"]);
        Line(2, $"while {Pick([$"{count} && {end}", $"{count} && {end}", $"{end} && {count}", count, $"{count} && {end} && b < 1.0e6"])} {{");
        if (_random.Next(3) == 0)
        {
            Line(3, "i += 1;");
            counter = string.Empty;
        }

        if (_random.Next(2) == 0)
        {
            Line(3, $"let t = {Repeated(names, 2)};");
            names.AddRange(["t", "t"]);
        }

        for (var step = _random.Next(1, 4); step > 0; step--)
        {
            Line(3, Pick([$"a = {Repeated(names, 2)};", $"b = {Repeated(names, 2)};", $"a {Pick(["+=", "-=", "*=", "/="])} {Repeated(names, 1)};", $"b {Pick(["+=", "-=", "*="])} {Repeated(names, 1)};", "a = 0.5 * (a + c / a);", "b = 2.0 * a * b + c;"]));
        }

        if (counter.Length > 0)
        {
            Line(3, Pick(["i += 1;", "i = i + 1;"]));
        }

        Line(2, "}");
        Line(2, Pick(["steps += i;", "if i == limit { steps += 1; }", "v[n] = a;", "v[n + 1] = a;", "v[n + 1] -= b;", "v[n] += a * b;", $"if i > {_random.Next(1, 20)} {{ continue; }}", "if a > 1.0e5 { return a; }", "steps -= i;", "if a > 2.0 { v[n] = b; } else { v[n] = -a; }", "if i == 3 { break; }", "c0 = a;"]).Replace("c0 = a;", "steps += n;", StringComparison.Ordinal));
        Line(2, Pick(["total += a;", "total += a * b;", "total = a - b;", "v[n - 1] = b;"]));
        Line(1, "}");
        Line(1, "return total + Double(steps);");
        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < Calls; call++)
        {
            var from = _random.Next(4) == 0 ? 0 : 1;
            var size = _random.Next(5) == 0 ? _random.Next(4) : _random.Next(8, 30);
            Line(1, $"let v{call} = reals({size + 1}, {_random.Next(50)}, 0.5);");
            Attempt(1, $"print($\"l {{f{index}(v{call}, {from}, {size}, {Pick(["20", "20", "50", "3", "0", "1"])}, {Pick(["0.5", "0.25", "-1.5", "0.0", "3.0", "1.0e10", "1.0e100", "1.0e154", "1.0e160"])})}}\");");
            Line(1, $"show(v{call});");
        }

        Line(0, "}");
    }

    private string Repeated(List<string> names, int depth) => depth == 0 || _random.Next(4) == 0
        ? Pick([.. names])
        : _random.Next(12) switch
        {
            0 => $"math.{Pick(["min", "max"])}({Repeated(names, depth - 1)}, {Repeated(names, depth - 1)})",
            1 => $"math.sqrt(math.abs({Repeated(names, depth - 1)}))",
            2 => $"(-{Repeated(names, depth - 1)})",
            3 or 4 => $"square({Pick([.. names])})",
            _ => $"({Repeated(names, depth - 1)} {Pick(["+", "+", "-", "*", "*", "*", "/"])} {Repeated(names, depth - 1)})"
        };

    private void Attempt(int depth, string statement)
    {
        Line(depth, "try {");
        Line(depth + 1, statement);
        Line(depth, "} catch VelaRuntimeException error {");
        Line(depth + 1, "print(error.message);");
        Line(depth, "}");
    }

    private T Pick<T>(T[] values) => values[_random.Next(values.Length)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(CultureInfo.InvariantCulture, $"{text}\n");
}
