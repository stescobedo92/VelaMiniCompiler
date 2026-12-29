using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with random loops over tables that one array keeps by rows. The indexes are sums and products of
/// the variables of the loops and of numbers that can be very large, so many loops fail in the middle and some overflow.
/// The programs can also have tables that are arrays of arrays, with rows that are missing, short or in two places.
/// </summary>
internal sealed partial class RandomTables(int seed, bool hasArraysOfArrays)
{
    private const int Functions = 40;
    private const int Calls = 8;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<string> _indexes = [];
    private bool _hasRows;
    private bool _hasLocalArrays;
    private bool _isGeneric;

    // Most of the loops with these indexes can read their rows before they start. With the others, most cannot.
    private bool _hasUsualIndexes;
    private int _identifier;

    // The statements that change the variables of a while loop, or nothing in a for loop, whose variable never changes.
    private string[] _steps = [];

    // How many of the indexes are from outside the current block, which can hide them.
    private int _outerIndexes;

    public static string Create(int seed, bool hasArraysOfArrays = false) => new RandomTables(seed, hasArraysOfArrays).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.math as math;

            fn show(a: Array<Int>, b: Array<Int>, d: Array<Double>, f: Array<Bool>) -> Void {
                var text = "  ";
                for x in a { text += $"{x} "; }
                text += "| ";
                for x in b { text += $"{x} "; }
                text += "| ";
                for x in d { text += $"{x} "; }
                text += "| ";
                for x in f { text += if x { "1" } else { "0" }; }
                print(text);
            }

            fn ints(count: Int, seed: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = (i * 7919 + seed * 104729) % 1000 & 7; }
                return result;
            }

            fn reals(count: Int, seed: Int) -> Array<Double> {
                let result = Array<Double>(count);
                for i in 0..count { result[i] = Double((i * 31 + seed * 17) % 9) / 4.0; }
                return result;
            }


            """);
        if (hasArraysOfArrays)
        {
            _text.Append("""
                fn rows(t: Array<Array<Int>>) -> Void {
                    var text = "  ";
                    for i in 0..t.length {
                        try { for x in t[i] { text += $"{x} "; } } catch VelaRuntimeException error { text += error.message; }
                        text += "/ ";
                    }
                    print(text);
                }

                fn rows_of_reals(t: Array<Array<Double>>) -> Void {
                    var text = "  ";
                    for i in 0..t.length {
                        try { for x in t[i] { text += $"{x} "; } } catch VelaRuntimeException error { text += error.message; }
                        text += "/ ";
                    }
                    print(text);
                }

                fn change(t: Array<Array<Int>>, x: Int) -> Int { if x > 0 && x < t.length { t[x] = t[0]; } return x & 1; }
                fn turn(x: Int, t: Array<Array<Int>>, y: Int = change(t, x)) -> Int { return y; }
                fn after(x: Int, by: Int = 1) -> Int { return x + by; }
                fn near(x: Int) -> Int { return x & 7; }
                fn ask(x: Int, near: Fn<(Int), Int>) -> Int { return near(x); }


                """);
        }

        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);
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

    private void WriteCall(int index, int call)
    {
        var name = $"{index}_{call}";
        var width = _random.Next(6) == 0 ? _random.Next(4) : 5 + _random.Next(7);
        var size = Math.Max(0, (width * (width + 1)) + (_random.Next(4) == 0 ? _random.Next(-3, 4) : 3));
        Line(1, $"let a{name} = ints({size}, {call});");
        Line(1, $"let b{name} = {(_random.Next(4) == 0 ? $"a{name}" : $"ints({size}, {call + 1})")};");
        Line(1, $"let d{name} = reals({size}, {call});");
        Line(1, $"let f{name} = Array<Bool>({size});");
        if (_random.Next(5) == 0 && size > 2)
        {
            Line(1, $"a{name}[{_random.Next(size)}] = {Pick(["2147483647", "-2147483647", "2147483000"])};");
        }

        if (_random.Next(6) == 0 && size > 2)
        {
            Line(1, $"d{name}[{_random.Next(size)}] = 1.7e308;");
        }

        var tables = hasArraysOfArrays ? WriteTables(name, width) : string.Empty;
        if (_isGeneric)
        {
            tables += $"t{name}, {Pick([$"u{name}[0]", $"a{name}"])}, ";
        }

        Line(1, "try {");
        Line(2, $"print($\"t{name} {{t{index}(a{name}, b{name}, d{name}, f{name}, {tables}{width}, {Number(width)}, {Number(1 + _random.Next(2))})}}\");");
        Line(1, "} catch VelaRuntimeException error {");
        Line(2, "print(error.message);");
        Line(1, "}");
        Line(1, $"show(a{name}, b{name}, d{name}, f{name});");
        if (hasArraysOfArrays)
        {
            Line(1, $"rows(t{name}); rows(u{name}); rows_of_reals(g{name}); rows(w{name}[0]);");
        }

        string Number(int usual) => _random.Next(8) == 0
            ? Pick(["2147483647", "-2147483647 - 1", "46341", "65536", "-1", "0", "1073741824", "2147483646", "-5"])
            : usual.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Writes the tables of a call, and returns its arguments with them.</summary>
    private string WriteTables(string name, int width)
    {
        var height = Math.Max(1, width + (_random.Next(4) == 0 ? _random.Next(-3, 2) : 1));
        foreach (var (table, type, create) in new[] { ("t", "Int", "ints"), ("u", "Int", "ints"), ("g", "Double", "reals") })
        {
            Line(1, $"let {table}{name} = Array<Array<{type}>>({height});");
            Line(1, $"for i in 0..{height} {{ {table}{name}[i] = {create}({width} + {Pick(["1", "1", "0", "i % 3"])}, i); }}");
        }

        // One array can be a row of several tables, or be there twice, and a row can be shorter or missing.
        var row = _random.Next(height).ToString(CultureInfo.InvariantCulture);
        Line(1, _random.Next(8) switch
        {
            0 => $"t{name}[{row}] = a{name};",
            1 => $"u{name}[{row}] = t{name}[0];",
            2 => $"t{name}[{row}] = ints({_random.Next(width + 1)}, 5);",
            3 => $"g{name}[{row}] = d{name};",
            _ => string.Empty
        });
        if (_random.Next(5) == 0)
        {
            Line(1, $"let v{name} = Array<Array<Int>>({height}); for i in 0..{height} {{ if i != {row} {{ v{name}[i] = t{name}[i]; }} }}");
        }
        else
        {
            Line(1, $"let v{name} = {Pick(["t", "u"])}{name};");
        }

        Line(1, $"let w{name} = Array<Array<Array<Int>>>(3); w{name}[0] = u{name}; w{name}[1] = v{name}; w{name}[2] = t{name};");
        if (_random.Next(6) == 0)
        {
            Line(1, $"if t{name}[0].length > 0 {{ t{name}[0][0] = {Pick(["2147483647", "-2147483647", "2147483000"])}; }}");
        }

        return $"t{name}, u{name}, v{name}, g{name}, w{name}, ";
    }

    private void WriteFunction(int index)
    {
        _indexes.Clear();
        var tables = hasArraysOfArrays ? "t: Array<Array<Int>>, u: Array<Array<Int>>, v: Array<Array<Int>>, g: Array<Array<Double>>, w: Array<Array<Array<Int>>>, " : string.Empty;
        _isGeneric = hasArraysOfArrays && _random.Next(5) == 0;
        if (_isGeneric)
        {
            tables += "o: Array<T>, item: T, ";
        }

        Line(0, $"fn t{index}{(_isGeneric ? "<T>" : string.Empty)}(a: Array<Int>, b: Array<Int>, d: Array<Double>, f: Array<Bool>, {tables}n: Int, m: Int, k: Int) -> Text {{");
        Line(1, "var total = 1;");
        Line(1, "var sum = 0.5;");
        Line(1, "var h = k;");
        Line(1, "var p = a;");
        Line(1, "let s = math.max(k, 1);");
        if (hasArraysOfArrays)
        {
            Line(1, "var x = t;");

            // It has the name of a function that changes nothing, and it does.
            if (_random.Next(6) == 0)
            {
                Line(1, $"let near = fn(x: Int) -> Int {{ if x > 0 && x < t.length {{ t[x{Pick(["", " - 1"])}] = {Pick(["u[0]", "p", "t[0]"])}; }} return x & 3; }};");
            }
        }

        _hasUsualIndexes = hasArraysOfArrays && _random.Next(3) > 0;

        // These arrays are not objects: one has a place in the stack, and the other one has a bit for each element.
        _hasLocalArrays = hasArraysOfArrays && _random.Next(4) == 0;
        if (_hasLocalArrays)
        {
            Line(1, "let few = Array<Int>(8);");
            Line(1, "let bits = Array<Bool>(1024);");
        }

        // Without them, some loops would have two billion iterations.
        Line(1, "let q = math.min(m, 500);");
        Line(1, "let z = math.max(k, -500);");
        var isFunctionValue = _random.Next(6) == 0;
        if (isFunctionValue)
        {
            Line(1, "let grow = fn() -> Int { h += 1; return h; };");
        }

        var isGuarded = _random.Next(4) == 0;
        if (isGuarded)
        {
            Line(1, "try {");
        }

        _hasRows = _random.Next(5) > 0;
        if (_hasRows)
        {
            Line(1, $"for r in {Pick(["0", "1", "1"])}..{Pick(["n", "n", "n - 1", "q"])} {{");
            if (_random.Next(4) == 0)
            {
                Line(2, "total += p[r * n];");
            }
        }

        if (_random.Next(5) < 2)
        {
            WriteWhile();
        }
        else
        {
            WriteLoop(isFunctionValue);
        }

        if (_hasRows)
        {
            Line(2, "if total > 1000000 { total = total & 255; }");
            Line(1, "}");
        }

        if (isGuarded)
        {
            Line(1, "} catch VelaRuntimeException error {");
            Line(2, "return $\"{total} {sum} {h} {error.message}\";");
            Line(1, "}");
        }

        Line(1, "return $\"{total} {sum} {h}\";");
        Line(0, "}");
        Line(0, string.Empty);
    }

    private void WriteWhile()
    {
        var isGrowing = _random.Next(2) == 0;
        var (first, last) = (Pick(["0", "0", "1", "k", Row]), Pick(["n - 1", "n - 1", "n", "n - 2", "q", "m"]));
        Line(2, $"var c = {(isGrowing ? first : last)};");
        Line(2, $"var e = {(isGrowing ? last : first)};");
        Line(2, "var fuel = 60;");
        var (up, down) = isGrowing ? ("c", "e") : ("e", "c");
        _steps =
        [
            $"{up} += {Pick(["1", "1", "2"])};", $"{down} -= {Pick(["1", "1", "3"])};", $"{up} = {up} + 1;", $"{down} = {down} - 1;",
            _random.Next(8) == 0 ? Pick(["c += k;", "e = c;", "c = 2;"]) : $"{up} += 1;"
        ];
        var condition = _random.Next(12) switch
        {
            < 3 => $"{up} < {Pick(["n", "n - 1", "q", "m", "a.length"])}",
            < 6 => $"{down} {Pick(["> 0", ">= 0", ">= 1", "> k"])}",
            6 => $"{up} < {down}",
            7 => $"{down} >= {up}",
            8 => $"{up} <= n - 1 && {down} > 0",
            9 => $"!({up} >= n || {down} < 0)",
            10 => $"n - {up} > {Pick(["0", "1", "k"])}",
            _ => "true"
        };
        var other = _random.Next(3) == 0 ? $" && ({Condition()})" : string.Empty;
        Line(2, _random.Next(2) == 0 ? $"while {condition}{other} && fuel > 0 {{" : $"while fuel > 0 && {condition}{other} {{");
        Line(3, "fuel -= 1;");
        WriteBlock(3, 1 + _random.Next(4), 0);
        if (_random.Next(8) > 0)
        {
            Line(3, _steps[isGrowing ? 0 : 1]);
        }

        WriteBlock(3, _random.Next(3) == 0 ? 1 : 0, 0);
        Line(2, "}");
        _steps = [];
        Line(2, "total = total ^ (c & 1023) ^ (e & 511) ^ fuel;");
    }

    private void WriteLoop(bool isFunctionValue)
    {
        var range = _random.Next(14) switch
        {
            < 7 => $"{Pick(["0", "0", "1", "1", "2", "z"])}..{Pick(["n", "n", "n - 1", "q", "n + 1"])}",
            7 => "0..=n - 1",
            8 => "0..n step 2",
            9 => "1..=n step 3",
            10 => "n - 1..=0 step -1",
            11 => "n..0 step -2",
            12 => "z..n step s",
            _ => $"{Pick(["2147483640", "-2147483647", "-3"])}..{Pick(["2147483647", "n"])} step {Pick(["700000000", "1000000007"])}"
        };
        Line(2, $"for c in {range} {{");
        if (isFunctionValue && _random.Next(2) == 0)
        {
            Line(3, "total = total ^ grow();");
        }

        WriteBlock(3, 1 + _random.Next(5), 0);
        if (_random.Next(12) == 0)
        {
            Line(3, Pick(hasArraysOfArrays ? ["h += 1;", "p = b;", "x = v;", "x = u;"] : ["h += 1;", "p = b;"]));
        }

        Line(2, "}");
    }

    private void WriteBlock(int level, int count, int depth)
    {
        var (known, outer) = (_indexes.Count, _outerIndexes);
        for (var index = 0; index < count; index++)
        {
            _outerIndexes = known;
            WriteStatement(level, depth);
        }

        _outerIndexes = outer;
        _indexes.RemoveRange(known, _indexes.Count - known);
    }

    private void WriteStatement(int level, int depth)
    {
        if (_steps.Length > 0 && _random.Next(6) == 0)
        {
            Line(level, _random.Next(12) == 0 ? $"switch {Value(0)} {{ case 1 {{ {Pick(_steps)} }} default {{ total += 1; }} }}" : Pick(_steps));
            return;
        }

        if (hasArraysOfArrays && _random.Next(3) == 0)
        {
            Line(level, _random.Next(27) switch
            {
                24 when _isGeneric => $"o[{RowIndex()}] = item;",
                24 or 25 => $"total += near({Pick(["c", "c", Row, "k"])});",
                26 => _random.Next(3) switch
                {
                    0 => $"total += ask({Pick(["c", "c", Row])}, near);",
                    1 => $"total += turn({Pick(["c", "c", Row])}, {Pick(["t", "u", "v", "x"])});",
                    _ => $"total += after({Pick(["c", "k"])});"
                },
                0 => $"{Pick(["t", "u", "x"])}[{RowIndex()}] = {Pick(["t", "v", "x"])}[{RowIndex()}];",
                1 => $"{Pick(["t", "u"])}[{RowIndex()}] = p;",
                < 7 => $"g[{RowIndex()}][{ColumnIndex()}] {Pick(["=", "+=", "*="])} {Real(1)};",
                < 9 => $"w[{TableIndex()}][{RowIndex()}][{ColumnIndex()}] {Pick(["=", "+="])} {Value(1)};",
                < 14 when _hasLocalArrays => Pick([$"few[{ColumnIndex()}] {Pick(["=", "+="])} {Value(1)};", $"total += few[{ColumnIndex()}];", $"if bits[{ColumnIndex()}] {{ total += 1; }}", $"bits[{Index(0)}] = {Condition()};"]),
                9 => $"if k > 0 {{ let line = {Pick(["t", "u"])}[{RowIndex()}]; line[{ColumnIndex()}] = {Value(1)}; total += line[{ColumnIndex()}]; }}",
                _ => $"{Pick(["t", "u", "v", "x"])}[{RowIndex()}][{ColumnIndex()}] {Pick(["=", "=", "+=", "-="])} {Value(1)};"
            });
            return;
        }

        switch (_random.Next(depth < 2 ? 18 : 11))
        {
            case 0 or 1:
                var name = _random.Next(5) == 0 && _outerIndexes > 0 ? _indexes[_random.Next(_outerIndexes)] : $"w{_identifier++}";
                if (_indexes.IndexOf(name, _outerIndexes) >= 0)
                {
                    break;
                }

                // A copy of a variable keeps its value when the variable changes.
                Line(level, $"let {name} = {(_random.Next(4) == 0 ? (_steps.Length > 0 ? Pick(["c", "e", "(c)"]) : "c") : Index(1))};");
                _indexes.Add(name);
                break;
            case 2 or 3 or 4 or 5:
                Line(level, $"{Pick(["a", "b", "p"])}[{Index(2)}] {Pick(["=", "=", "+=", "-="])} {Value(1)};");
                break;
            case 6:
                Line(level, $"d[{Index(1)}] {Pick(["=", "+=", "*="])} {Real(1)};");
                break;
            case 7:
                Line(level, $"f[{Index(1)}] = {Condition()};");
                break;
            case 8 or 9:
                Line(level, $"total {Pick(["=", "+=", "-="])} {Value(2)};");
                break;
            case 10:
                Line(level, $"sum {Pick(["=", "+="])} {Real(2)};");
                break;
            case 11 or 12 or 13 or 14 or 15:
                Line(level, $"if {Condition()} {{");
                WriteBlock(level + 1, 1 + _random.Next(2), depth + 1);
                if (_random.Next(3) == 0)
                {
                    Line(level, _random.Next(3) == 0 ? $"}} else if {Condition()} {{" : "} else {");
                    WriteBlock(level + 1, 1 + _random.Next(2), depth + 1);
                }

                Line(level, "}");
                break;
            default:
                Line(level, $"if {Condition()} {{");
                WriteBlock(level + 1, _random.Next(2), depth + 1);
                Line(level + 1, Pick(["break;", "return $\"out {total}\";", "continue;", "continue;"]));
                Line(level, "}");
                break;
        }
    }

    private string Row => _hasRows ? "r" : "k";

    private string TableIndex() => _hasUsualIndexes ? Pick(["0", "1", "2", "k"]) : RowIndex();

    private string RowIndex() => _hasUsualIndexes ? Pick([Row, Row, Row, Row, "0", "k", "k - 1", _random.Next(4) == 0 ? "c" : $"n - 1 - {Row}"]) : Changed(_indexes.Count > 0 && _random.Next(8) == 0 ? _indexes[_random.Next(_indexes.Count)] : Pick(
        [Row, Row, Row, $"{Row} - 1", $"{Row} + 1", "0", "1", "k", "k - 1", "c", "c", "c - 1", $"n - 1 - {Row}", "m * m - m * m + 1", "c / 2", "b[k]"]));

    private string ColumnIndex() => _hasUsualIndexes ? Changed(Pick(["c", "c", "c", "c", _random.Next(4) == 0 ? "c - 1" : "c", "0", Row]))
        : _random.Next(8) == 0 ? Index(0)
        : Changed(Pick(["c", "c", "c", "c", "c - 1", "c + 1", "c - k", "n - 1 - c", Row, "0", "k", "a[c] % 4", "c * 2"]));

    // In a while loop with two variables, the index can have the other one.
    private string Changed(string index) => _steps.Length > 0 && _random.Next(3) == 0 ? LoopVariable().Replace(index, "e") : index;

    private string Index(int depth)
    {
        var index = AnyIndex(depth);
        return _steps.Length > 0 && _random.Next(3) == 0 ? LoopVariable().Replace(index, "e") : index;
    }

    private string AnyIndex(int depth)
    {
        if (_hasUsualIndexes)
        {
            return Pick(["c", "c", "c + 1", $"{Row} * n + c", Row]);
        }

        if (_indexes.Count > 0 && _random.Next(3) == 0)
        {
            return _indexes[_random.Next(_indexes.Count)] + Pick(["", "", " - 1", " + 1", " + n", " - n"]);
        }

        return _random.Next(depth > 0 ? 25 : 20) switch
        {
            < 5 => $"{Row} * n + c{Pick(["", "", " - 1", " + 1", " + 2"])}",
            < 7 => $"({Row} - 1) * n + c{Pick(["", " - 1", " + 1"])}",
            7 => $"({Row} + 1) * n + c",
            8 or 9 => $"c * n + {Row}",
            10 => $"{Row} * m + c",
            11 or 12 => $"c{Pick(["", " - 1", " + 1", " - k", " + k", " * 2", " - 2147483647"])}",
            13 => "n - 1 - c",
            14 => "a.length - 1 - c",
            15 => Row,
            16 => Pick(["0", "1", "k", "h", "c * h + 1", "-c + n", "c / 2", "-1"]),
            17 => $"(c - 1) * m + {Row} * k",
            18 => $"({Row} * n + c) * k",
            19 => "c * m - c * m + c",
            20 => $"{Index(0)} + {Index(0)} - {Index(0)}",
            21 => $"m * m + {Index(0)} - m * m",
            22 => $"({Index(0)}) * {Pick(["k", "m", "2", "-1", "0"])}",
            23 => $"{Pick(["m * m - m * m", "(m + k) - (k + m)", "k * m * 0"])} + {Pick(["c", "1", "k"])}",
            _ => $"b[{Index(0)}] + {Pick(["c", "k"])}"
        };
    }

    private string Condition()
    {
        var condition = AnyCondition();
        if (_indexes.Count > 0 && _random.Next(6) == 0)
        {
            return LoopVariable().Replace(condition, _indexes[_random.Next(_indexes.Count)]);
        }

        return _steps.Length > 0 && _random.Next(3) == 0 ? LoopVariable().Replace(condition, "e") : condition;
    }

    private string AnyCondition() => _random.Next(17) switch
    {
        0 or 1 => $"c {Pick([">", ">=", "!=", "=="])} {Pick(["0", "1", "k", Row])}",
        2 or 3 => $"c {Pick(["<", "<=", "!=", "=="])} {Pick(["n - 1", "n - 2", "m", Row])}",
        4 => $"{Row} > 0",
        5 => $"c > 0 && {Value(0)} {Pick(["<", ">"])} {Value(0)}",
        6 => $"c < 1 || {Value(0)} == {Value(0)}",
        7 => $"!(c + 1 >= {Pick(["n", "m"])})",
        8 => $"n - c {Pick([">", ">=", "<", "<=", "=="])} {Pick(["1", "2", "k"])}",
        9 => $"c > 1 && c < n - 1",
        10 => $"!(c == 0 || c > {Pick(["n - 2", "k + 2"])})",
        11 => $"c + {Row} * m < n",
        12 => $"c {Pick(["<", ">", "!=", "<="])} {(_steps.Length > 0 ? Pick(["e", "e + 1", "e - e + n", "n - e"]) : "c * 2 - 3")}",
        _ => $"{Value(0)} {Pick(["<", ">", "=="])} {Value(1)}"
    };

    private string Value(int depth) => hasArraysOfArrays && _random.Next(2) == 0 ? Element() : AnyValue(depth);

    private string Element() => _random.Next(8) switch
    {
        0 => $"w[{TableIndex()}][{RowIndex()}][{ColumnIndex()}]",
        1 => $"{Pick(["t", "x"])}[{RowIndex()}].length",
        _ => $"{Pick(["t", "u", "v", "x"])}[{RowIndex()}][{ColumnIndex()}]"
    };

    private string AnyValue(int depth) => _random.Next(depth == 0 ? 6 : 12) switch
    {
        < 4 => $"{Pick(["a", "b", "p"])}[{Index(depth)}]",
        4 => Pick(["c", "1", "2", Row, "total"]),
        5 => $"(if {(depth == 0 ? "c > 0" : Condition())} {{ {Pick(["a", "b"])}[{Index(0)}] }} else {{ {Pick(["c", "0", "7"])} }})",
        6 or 7 => $"({Value(depth - 1)} {Pick(["+", "-", "+", "*", "&"])} {Value(depth - 1)})",
        8 => $"math.{Pick(["min", "max"])}({Value(depth - 1)}, {Value(depth - 1)})",
        9 => $"{Value(depth - 1)} % 5",
        10 => $"(if f[{Index(0)}] {{ 1 }} else {{ 2 }})",
        _ => $"{Value(depth - 1)} + 1"
    };

    private string Real(int depth) => hasArraysOfArrays && _random.Next(2) == 0 ? $"g[{RowIndex()}][{ColumnIndex()}]" : AnyReal(depth);

    private string AnyReal(int depth) => _random.Next(depth == 0 ? 4 : 8) switch
    {
        < 3 => $"d[{Index(depth)}]",
        3 => Pick(["1.5", "sum", "Double(c)", "0.25"]),
        4 or 5 => $"({Real(depth - 1)} {Pick(["+", "-", "*"])} {Real(depth - 1)})",
        6 => $"Double({Value(depth - 1)})",
        _ => $"{Real(depth - 1)} / {Pick(["2.0", "4.0", Real(depth - 1)])}"
    };

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    [GeneratedRegex(@"\bc\b")]
    private static partial Regex LoopVariable();

    private void Line(int level, string text) => _text.Append(' ', level * 4).Append(CultureInfo.InvariantCulture, $"{text}").Append('\n');
}
