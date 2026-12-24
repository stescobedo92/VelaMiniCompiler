using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with random arithmetic, close to the limits of the numeric types. Each function runs with
/// several arguments, and the program prints the result or the failure and everything that the function could change.
/// </summary>
internal sealed class RandomProgram(int seed)
{
    private const int Functions = 30;
    private const int ShortFunctions = 12;
    private const int WholeFunctions = 8;
    private static readonly string[] IntLiterals = ["0", "1", "2", "3", "7", "-1", "-3", "46341", "65536", "2147483647", "-2147483647", "1000000000", "5"];
    private static readonly string[] LongLiterals = ["0L", "1L", "2L", "-1L", "3037000500L", "4294967296L", "9223372036854775807L", "-9223372036854775807L", "48271L"];
    private static readonly string[] DoubleLiterals = ["0.0", "1.0", "-1.0", "0.5", "3.25", "1.0e308", "-1.7e308", "1.0e-308", "1.0e154", "2147483648.0", "-0.75"];
    private static readonly string[] FloatLiterals = ["0.0f", "1.5f", "-2.0f", "3.0e38f", "1.0e-38f", "1.0e19f"];

    // Most values are small, so that most functions reach their end.
    private static readonly string[] SmallInts = ["0", "1", "2", "3", "7", "-1", "-3", "5", "1", "2"];
    private static readonly string[] SmallLongs = ["0L", "1L", "2L", "-1L", "12L", "48271L"];
    private static readonly string[] SmallDoubles = ["0.0", "1.0", "-1.0", "0.5", "3.25", "-0.75", "2.0", "1.5"];
    private static readonly string[] SmallFloats = ["0.0f", "1.5f", "-2.0f", "0.25f"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<(string Name, string Type, bool Mutable)> _names = [];
    private int _identifier;
    private int _indentation;
    private int _loops;
    private int _shortFunctions;
    private bool _usesFunctionValues;

    // One of these many literals is close to a limit.
    private int _rarity;

    public static string Create(int seed) => new RandomProgram(seed).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.math as math;

            class Box(a: Double, b: Double, n: Int) {
                var x: Double = a;
                var y: Double = b;
                var k: Int = n;
                next: Box? = nil;
            }

            fn show(name: Text, d: Array<Double>, v: List<Double>, q: List<Int>, g: Array<Float>, p: Box, r: Box, large: Large) -> Void {
                print($"{name} {d[0]} {d[1]} {d[2]} {d[3]} | {v[0]} {v[1]} {v[2]} | {q[0]} {q[1]} {q[2]} | {g[0]} {g[1]}");
                print($"  {p.x} {p.y} {p.k} | {r.x} {r.y} {r.k} | {large.inner.x} {large.inner.y} {large.inner.k}");
            }

            class Large() {
                w: Array<Double> = Array<Double>(40);
                z: List<Double> = List<Double>();
                h: Array<Float> = Array<Float>(40);
                m: Array<Array<Double>> = Array<Array<Double>>(3);
                var inner: Box = Box(1.0, 2.0, 0);
            }

            fn fill(large: Large, seed: Int, limit: Double, place: Int) -> Void {
                for row in 0..3 {
                    large.m[row] = Array<Double>(40);
                }
                for index in 0..40 {
                    let value = Double((index * 7 + seed) % 11) - 4.5;
                    large.w[index] = value;
                    large.z.append(value * 0.5);
                    large.h[index] = Float((index * 5 + seed) % 7) - 3.0f;
                    for row in 0..3 {
                        large.m[row][index] = value + Double(row);
                    }
                }
                large.w[place] = limit;
                large.z[(place * 3) % 40] = limit;
                large.m[1][(place * 7) % 40] = limit;
                if seed % 3 == 0 {
                    large.m[2] = large.m[0];
                }
                if seed % 5 == 0 {
                    large.m[2] = large.w;
                }
            }

            fn touch(p: Box, d: Array<Double>, amount: Double) -> Double {
                p.x = p.x * 0.5 + amount;
                d[1] = d[1] - 1.0;
                p.k = (p.k + 1) % 5;
                return p.y + amount;
            }

            fn replace(large: Large, p: Box, amount: Double) -> Double {
                large.inner = Box(amount, large.inner.x, large.inner.k + 1);
                p.k = (p.k + 1) % 3;
                return amount * 0.5;
            }

            fn next(p: Box) -> Int {
                p.k += 1;
                return p.k;
            }

            fn half(value: Double) -> Double {
                return value * 0.5 + 1.0;
            }

            fn cell(a: Int, b: Int) -> Double {
                return 1.0 / Double((a + b) * (a + b + 1) / 2 + a + 1);
            }

            fn reduce<T, R>(items: List<T>, start: R, step: Fn<(R, T), R>) -> R {
                var result = start;
                for item in items {
                    result = step(result, item);
                }
                return result;
            }

            fn each(count: Int, work: Fn<(Int), Void>) -> Void {
                for index in 0..count {
                    work(index);
                }
            }

            fn show_large(large: Large) -> Void {
                for index in 0..40 {
                    print($"  {index}: {large.w[index]} {large.z[index]} {large.h[index]} {large.m[0][index]} {large.m[1][index]} {large.m[2][index]}");
                }
            }


            """);
        for (; _shortFunctions < ShortFunctions; _shortFunctions++)
        {
            WriteShortFunction();
        }

        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);
        }

        for (var index = 0; index < WholeFunctions; index++)
        {
            WriteWholeFunction(index);
        }

        Line("fn main() -> Void {");
        _indentation++;
        WriteWholeCalls();
        for (var index = 0; index < Functions; index++)
        {
            for (var call = 0; call < 4; call++)
            {
                WriteCall(index, call);
            }
        }

        _indentation--;
        Line("}");
        return _text.ToString();
    }

    private void WriteFunction(int index)
    {
        _names.Clear();
        _rarity = _random.Next(3) == 0 ? 2 : 12;
        _usesFunctionValues = _random.Next(4) == 0;
        _names.AddRange([
            ("i", "Int", false), ("j", "Int", false), ("l", "Long", false), ("x", "Double", false), ("y", "Double", false), ("f", "Float", false)
        ]);
        Line($"fn f{index}(i: Int, j: Int, l: Long, x: Double, y: Double, f: Float, d: Array<Double>, v: List<Double>, q: List<Int>, g: Array<Float>, p: Box, r: Box, large: Large) -> Double {{");
        _indentation++;

        // The same optimizations work in the body of a function value.
        var isFunctionValue = _random.Next(3) == 0;
        if (isFunctionValue)
        {
            Line("let work = fn(i: Int, j: Int, x: Double) -> Double {");
            _indentation++;
        }

        Line("var e = d;");
        if (IsVectorFunction(index))
        {
            Line("let w = large.w;");
            Line("let z = large.z;");
            Line("let h = large.h;");
            for (var loop = 0; loop < 3; loop++)
            {
                WriteVectorLoop();
            }
        }
        else
        {
            WriteStatements(4 + _random.Next(8), 0);
        }

        Line($"return {Expression("Double", 3)};");
        if (isFunctionValue)
        {
            _indentation--;
            Line("};");
            Line("return work(i, j, x);");
        }

        _indentation--;
        Line("}");
        Line(string.Empty);
    }

    // One test covers these operations, which use some results more than once. The values are close to powers of two, so
    // that a wrong result often goes around the 64 bits and looks right.
    private void WriteWholeFunction(int index)
    {
        Line($"fn w{index}(first: Int, second: Int, third: Int) -> Int {{");
        _indentation++;
        foreach (var (name, value) in new[] { ("a", "first"), ("b", "second"), ("c", "third") })
        {
            Line(_random.Next(8) == 0 ? $"let {name} = {value};" : $"let {name} = {value} & 2147483647;");
        }

        List<string> results = ["a", "b", "c", $"({string.Join(" + ", Enumerable.Range(0, 2 + _random.Next(8)).Select(_ => Pick(["a", "b", "c"])))})"];
        for (var step = 0; step < 4; step++)
        {
            var left = results[^(1 + _random.Next(3))];
            var right = Pick([.. results, "1", "2"]);
            results.Add($"({left} {Pick(["+", "+", "+", "*", "*", "-", "/ 2 +"])} {right})");
        }

        Line($"return {results[^1]};");
        _indentation--;
        Line("}");
        Line(string.Empty);
    }

    private void WriteWholeCalls()
    {
        const string Values = "[1, 536870912, 1073741824, 2147483647]";
        Line($"for a in {Values} {{ for b in {Values} {{ for c in {Values} {{");
        for (var index = 0; index < WholeFunctions; index++)
        {
            Line($"    try {{ print($\"w{index} {{a}} {{b}} {{c}} {{w{index}(a, b, c)}}\"); }} catch VelaRuntimeException error {{ print(error.message); }}");
        }

        Line("} } }");
    }

    // The compiler writes the expression of such a function in the place of the call.
    private void WriteShortFunction()
    {
        _rarity = _random.Next(3) == 0 ? 3 : 25;
        Line($"fn s{_shortFunctions}(a: Int, b: Int, u: Double, o: Box) -> {ShortType(_shortFunctions)} {{");
        Line($"    return {ShortExpression(ShortType(_shortFunctions), 3)};");
        Line("}");
        Line(string.Empty);
    }

    private static string ShortType(int index) => index % 2 == 0 ? "Int" : "Double";

    private string ShortExpression(string type, int depth)
    {
        string Part() => ShortExpression(type, depth - 1);
        if (depth == 0 || _random.Next(6) == 0)
        {
            return type == "Int" ? Pick(["a", "b", "a", "b", "a", "b", "o.k", Literal("Int")]) : Pick(["u", "u", "o.x", "o.y", Literal("Double")]);
        }

        return (type, _random.Next(15)) switch
        {
            (_, 0) when _shortFunctions > 1 && ShortCall(type, _random.Next(_shortFunctions), () => ShortExpression("Int", 1), () => ShortExpression("Double", 1), "o") is { } call => call,
            (_, 14) => $"(-{Part()})",
            ("Int", 1) => $"({Part()} / {Pick(["2", "2", "3", "7", "-1", "b", "(b & 3)"])})",
            ("Int", 2) => $"({Part()} % {Pick(["2", "5", "a", "-1"])})",
            ("Int", 3) => $"({Part()} {Pick(["& 255", "& 1023", ">> 3", "<< 2", "| 5"])})",
            ("Int", 4) => $"({Part()} {Pick(["&", "|", "^"])} {Part()})",
            ("Int", _) => $"({Part()} {Pick(["+", "+", "*", "-"])} {Part()})",
            (_, < 5) => $"Double({ShortExpression("Int", depth - 1)})",
            (_, 5) => $"({Part()} / {Part()})",
            (_, 6) => $"math.{Pick(["min", "max"])}({Part()}, {Part()})",
            (_, 7) => $"math.{Pick(["sqrt", "abs", "floor"])}({Part()})",
            _ => $"({Part()} {Pick(["+", "-", "*"])} {Part()})"
        };
    }

    private static string? ShortCall(string type, int index, Func<string> whole, Func<string> real, string box) =>
        ShortType(index) == type ? $"s{index}({whole()}, {whole()}, {real()}, {box})" : null;

    // One of every three functions has loops over large collections.
    private static bool IsVectorFunction(int index) => index % 3 == 2;

    private void WriteVectorLoop()
    {
        var name = $"n{_identifier++}";
        var isFloat = _random.Next(5) == 0;
        var start = Pick(["0", "0", "0", "1", "3", "i", "p.k"]);
        var end = Pick(["40", "40", "w.length", "39", "36", "36", "20 + i", "Int(z.count)", "41", "33"]);
        Line($"for {name} in {start}{(_random.Next(6) == 0 ? "..=" : "..")}{end} {{");
        _indentation++;
        var place = $"n{_identifier++}";
        var hasPlace = _random.Next(3) == 0;
        if (hasPlace)
        {
            Line($"let {place} = {VectorIndex(name)};");
        }

        var values = new List<string>();
        for (var count = _random.Next(3); count > 0; count--)
        {
            var value = $"n{_identifier++}";
            Line($"let {value} = {VectorExpression(name, hasPlace ? place : null, isFloat, values, 2)};");
            values.Add(value);
        }

        var target = VectorElement(name, hasPlace ? place : null, isFloat);
        Line($"{target} {Pick(["=", "=", "+=", "-=", "*=", "/="])} {VectorExpression(name, hasPlace ? place : null, isFloat, values, 3)};");
        _indentation--;
        Line("}");
    }

    private string VectorIndex(string name) => _random.Next(12) switch
    {
        < 5 => name,
        5 => $"{name} + 1",
        6 => $"{name} - 1",
        7 => $"i + {name}",
        8 => $"{name} + 4",
        9 => $"j * 2 + {name}",
        10 => $"({name} + 3) - i",
        _ => $"39 - {name}"
    };

    private string VectorElement(string name, string? place, bool isFloat)
    {
        var index = place is not null && _random.Next(2) == 0 ? place : VectorIndex(name);
        var collection = isFloat ? Pick(["h", "large.h"]) : Pick(["w", "w", "z", "z", "large.w", "large.m[0]", "large.m[1]", "large.m[2]", "large.m[i & 1]"]);
        return $"{collection}[{index}]";
    }

    private string VectorExpression(string name, string? place, bool isFloat, List<string> values, int depth)
    {
        if (depth == 0 || _random.Next(4) == 0)
        {
            return _random.Next(10) switch
            {
                < 5 => VectorElement(name, place, isFloat),
                < 7 when values.Count > 0 => values[_random.Next(values.Count)],
                7 when !isFloat => Pick(["w[5]", "z[i]", "large.m[0][2]", "p.x", "r.y", "d[0]", "(x / y)", "(x * r.x)"]),
                8 when !isFloat => Pick(["x", "y", "(2 * x)", "(x + y)", "Double(i)"]),
                _ => Literal(isFloat ? "Float" : "Double")
            };
        }

        string Part() => VectorExpression(name, place, isFloat, values, depth - 1);
        return _random.Next(13) switch
        {
            0 when !isFloat => $"math.sqrt(math.abs({Part()}))",
            1 when !isFloat => $"math.sqrt({Part()})",
            2 => $"math.{Pick(["min", "max"])}({Part()}, {Part()})",
            3 => $"(-{Part()})",
            4 => $"({Part()} / {Part()})",
            5 => Rounding(Part()),
            _ => $"({Part()} {Pick(["+", "-", "*"])} {Part()})"
        };
    }

    private void WriteCall(int index, int call)
    {
        var suffix = $"{index}_{call}";
        _rarity = call < 3 ? 25 : 2;
        Line($"let d{suffix} = Array<Double>(4);");
        Line($"d{suffix}[0] = {Value("Double")}; d{suffix}[1] = {Value("Double")}; d{suffix}[2] = 2.5;");
        Line($"let v{suffix} = List<Double>(); v{suffix}.append({Value("Double")}); v{suffix}.append(1.25); v{suffix}.append({Value("Double")});");
        Line($"let q{suffix} = List<Int>(); q{suffix}.append({Value("Int")}); q{suffix}.append(4); q{suffix}.append({Value("Int")});");
        Line($"let g{suffix} = Array<Float>(2); g{suffix}[0] = {Value("Float")}; g{suffix}[1] = {Value("Float")};");
        Line($"let p{suffix} = Box({Value("Double")}, {Value("Double")}, {Value("Int")});");

        Line($"let large{suffix} = Large();");
        Line($"fill(large{suffix}, {_random.Next(20)}, {(_random.Next(2) == 0 ? Pick(DoubleLiterals) : "0.5")}, {_random.Next(40)});");

        // The two objects are sometimes the same one, so an assignment to one changes the other.
        Line($"let r{suffix} = {(_random.Next(3) == 0 ? $"p{suffix}" : $"Box({Value("Double")}, {Value("Double")}, {Value("Int")})")};");
        Line("try {");
        Line($"    print(f{index}({Value("Int")}, {Value("Int")}, {Value("Long")}, {Value("Double")}, {Value("Double")}, {Value("Float")}, d{suffix}, v{suffix}, q{suffix}, g{suffix}, p{suffix}, r{suffix}, large{suffix}));");
        Line("} catch VelaRuntimeException error {");
        Line("    print(error.message);");
        Line("}");
        Line($"show(\"f{suffix}\", d{suffix}, v{suffix}, q{suffix}, g{suffix}, p{suffix}, r{suffix}, large{suffix});");
        if (IsVectorFunction(index))
        {
            Line($"show_large(large{suffix});");
        }
    }

    private void WriteStatements(int count, int depth)
    {
        var visible = _names.Count;
        for (var index = 0; index < count; index++)
        {
            WriteStatement(depth);
        }

        _names.RemoveRange(visible, _names.Count - visible);
    }

    private void WriteStatement(int depth)
    {
        if (_random.Next(12) == 0)
        {
            Line($"e = {Pick(["d", "large.w", "large.m[i & 1]", "Array<Double>(3)"])};");
            return;
        }

        if (_random.Next(8) == 0)
        {
            WriteCallAssignment();
            return;
        }

        if (_usesFunctionValues && depth < 3 && _random.Next(4) == 0)
        {
            WriteFunctionValue();
            return;
        }

        switch (_random.Next(depth < 3 ? 22 : 14))
        {
            case < 4:
                Declare(_random.Next(3) switch { 0 => "Int", 1 => "Double", _ => RandomType() });
                break;
            case < 8:
                AssignVariable();
                break;
            case < 11:
                Assign($"{Pick(["p", "r", "p", "r", "large.inner"])}.{Pick(["x", "y"])}", "Double");
                break;
            case 11:
                Assign($"{Pick(["p", "r"])}.k", "Int");
                break;
            case 12:
                Assign($"{Pick(["d", "v", "e", "large.m[p.k & 1]"])}[{Index()}]", "Double");
                break;
            case 13:
                Assign(_random.Next(2) == 0 ? $"q[{Index()}]" : $"g[{Index()}]", null);
                break;
            case < 17:
                WriteIf(depth);
                break;
            case < 20 when _loops < 2:
                WriteLoop(depth);
                break;
            case 20 when _loops < 2:
                WriteWhile(depth);
                break;
            default:
                WriteTry(depth);
                break;
        }
    }

    // Some of these functions change a variable that they share with the ones around them, and others only read them.
    private void WriteFunctionValue()
    {
        var identifier = _identifier++;
        var (item, sum, type) = ($"a{identifier}", $"b{identifier}", _random.Next(2) == 0 ? "Int" : "Double");
        var visible = _names.Count;
        var kind = _random.Next(4);
        Line(kind switch
        {
            0 => $"each({Pick(["2", "3", "j"])}, fn({item}: Int) -> Void {{",
            1 => $"let n{identifier} = reduce({(type == "Int" ? "q" : "v")}, {Operand(type)}, fn({sum}: {type}, {item}: {type}) -> {type} {{",
            _ => $"let n{identifier} = q.map(fn({item}: Int) -> {type} {{"
        });
        _names.Add((item, kind == 1 ? type : "Int", false));
        if (kind == 1)
        {
            _names.Add((sum, type, false));
        }

        _indentation++;
        for (var count = _random.Next(2); count > 0; count--)
        {
            Declare(RandomType());
        }

        if (kind == 0 || _random.Next(5) == 0)
        {
            AssignVariable();
        }

        if (kind != 0)
        {
            Line($"return {Expression(type, 2)};");
        }

        _indentation--;
        Line(kind > 1 ? "}).sum();" : "});");
        _names.RemoveRange(visible, _names.Count - visible);
        if (kind != 0)
        {
            _names.Add(($"n{identifier}", type, false));
        }
    }

    private void Declare(string type)
    {
        var name = $"n{_identifier++}";
        var mutable = _random.Next(2) == 0;
        Line($"{(mutable ? "var" : "let")} {name}: {type} = {Expression(type, 3)};");
        _names.Add((name, type, mutable));
    }

    private void AssignVariable()
    {
        var mutable = _names.Where(static name => name.Mutable).ToArray();
        if (mutable.Length == 0)
        {
            Declare("Double");
            return;
        }

        var (target, type, _) = mutable[_random.Next(mutable.Length)];
        Assign(target, type);
    }

    private void Assign(string target, string? type)
    {
        type ??= target[0] == 'q' ? "Int" : "Float";
        var operation = _random.Next(3) == 0 ? "=" : Pick(["+=", "-=", "*=", "+=", "-=", "+=", "-=", "/="]);
        Line($"{target} {operation} {Expression(type, 2)};");
    }

    /// <summary>Assigns the result of a call that can change where the assignment goes.</summary>
    private void WriteCallAssignment()
    {
        var target = Pick(["d[p.k & 1]", "v[r.k & 1]", "e[p.k]", "large.w[large.inner.k]", "large.m[p.k & 1][1]", "large.inner.x", "large.inner.y", "p.x", "d[i + 1]", "v[1]"]);
        string? call = null;
        while (call is null)
        {
            call = Call("Double");
        }

        var value = _random.Next(3) switch
        {
            0 => $"{call} * {Operand("Double")}",
            1 => $"{Pick(["x", "y", "2.0", "p.x"])} + {call} * 0.5",
            _ => $"({call} - {Operand("Double")}) * {Pick(["x", "0.5"])}"
        };
        Line($"{target} {Pick(["=", "=", "=", "+=", "*="])} {value};");
    }

    private void WriteIf(int depth)
    {
        Line($"if {Condition(2)} {{");
        _indentation++;
        WriteStatements(1 + _random.Next(3), depth + 1);
        if (_random.Next(4) == 0)
        {
            Line($"return {Expression("Double", 2)};");
        }

        _indentation--;
        if (_random.Next(2) == 0)
        {
            Line("} else {");
            _indentation++;
            WriteStatements(1 + _random.Next(3), depth + 1);
            _indentation--;
        }

        Line("}");
    }

    private void WriteLoop(int depth)
    {
        var name = $"n{_identifier++}";
        if (_random.Next(5) == 0)
        {
            // The body can assign another array to the variable, and the loop goes on with the first one.
            var (collection, type) = _random.Next(4) switch { 0 => ("v", "Double"), 1 => ("g", "Float"), 2 => ("q", "Int"), _ => (Pick(["d", "e"]), "Double") };
            Line($"for {name} in {collection} {{");
            WriteLoopBody(name, type, depth);
            return;
        }

        var start = _random.Next(3) == 0 ? $"n{_identifier++}" : null;
        if (start is not null)
        {
            Line($"let {start}: Int = {Expression("Int", 1)};");
            _names.Add((start, "Int", false));
        }

        // The end is close to the start, so the loop is short even when both are large.
        var first = start ?? Pick(["0", "1", "-2", "2147483645"]);
        var range = _random.Next(6) switch
        {
            0 => $"{first}..{first} + 3",
            1 => $"{first}..={first}",
            2 => $"{first}..{first} + 5 step 2",
            3 => $"{first} + 2..={first} step -1",
            4 => $"{first}..={first} + 4 step {Pick(["i", "j", "p.k", "2", "-1"])}",
            _ => "0..3"
        };
        Line($"for {name} in {range} {{");
        WriteLoopBody(name, "Int", depth);
    }

    private void WriteLoopBody(string name, string type, int depth)
    {
        _indentation++;
        _loops++;
        var visible = _names.Count;
        _names.Add((name, type, false));
        WriteStatements(1 + _random.Next(4), depth + 1);
        if (_random.Next(5) == 0)
        {
            Line($"if {Condition(1)} {{ {Pick(["break", "continue"])}; }}");
        }

        _names.RemoveRange(visible, _names.Count - visible);
        _loops--;
        _indentation--;
        Line("}");
    }

    private void WriteWhile(int depth)
    {
        var name = $"n{_identifier++}";
        Line($"var {name} = {Pick(["0", "1", "-1"])};");
        Line($"while {name} < 3 && ({Condition(1)}) {{");
        _indentation++;
        _loops++;
        var visible = _names.Count;

        // The body can read the counter, and only the last statement changes it.
        _names.Add((name, "Int", false));
        WriteStatements(1 + _random.Next(3), depth + 1);
        _names.RemoveRange(visible, _names.Count - visible);
        Line($"{name} += 1;");
        _loops--;
        _indentation--;
        Line("}");
        _names.Add((name, "Int", false));
    }

    private void WriteTry(int depth)
    {
        Line("try {");
        _indentation++;
        WriteStatements(1 + _random.Next(4), depth + 1);
        _indentation--;
        Line("} catch VelaRuntimeException error {");
        _indentation++;
        Line("print(error.message);");
        WriteStatements(1, depth + 1);
        _indentation--;
        Line("}");
    }

    private string Condition(int depth)
    {
        if (depth > 0 && _random.Next(3) == 0)
        {
            return $"{Condition(depth - 1)} {Pick(["&&", "||"])} {Condition(depth - 1)}";
        }

        if (_random.Next(4) == 0)
        {
            // Values that are never negative, which a comparison can test after it.
            string Square() => Pick(["x", "y", "p.x", "r.y", "d[0]"]) is var value ? $"{value} * {value}" : "";
            var size = _random.Next(3) switch { 0 => Square(), 1 => $"({Square()} + {Square()})", _ => $"math.abs({Expression("Double", 1)})" };
            var limit = Pick(["4.0", "1.0e308", "x", "p.y", "0.0", Expression("Double", 1)]);
            return _random.Next(3) == 0 ? $"({limit} {Pick(["<", "<=", ">", ">="])} {size})" : $"({size} {Pick(["<", "<=", ">", ">="])} {limit})";
        }

        var type = _random.Next(3) == 0 ? "Double" : RandomType();
        var comparison = $"{Expression(type, 1)} {Pick(["<", "<=", ">", ">=", "==", "!="])} {Expression(type, 1)}";
        return _random.Next(6) == 0 ? $"!({comparison})" : $"({comparison})";
    }

    private string Rounding(string value) => _random.Next(5) == 0
        ? $"math.{Pick(["round", "round_even"])}({value}, 2)"
        : $"math.{Pick(["round", "round_even", "floor", "ceil", "truncate"])}({value})";

    private string Index() => _random.Next(12) switch
    {
        0 => Expression("Int", 2),
        1 => "3",
        2 => Pick(["p.k", "p.k & 1", "r.k & 1", "large.inner.k", "large.inner.k & 1", "i + 1"]),
        < 6 => $"math.abs({Expression("Int", 1)} % 2)",
        _ => Pick(["0", "1"])
    };

    private string Expression(string type, int depth)
    {
        if (depth == 0 || _random.Next(5) == 0)
        {
            return Operand(type);
        }

        switch (_random.Next(10))
        {
            case 0:
                return Conversion(type, depth);
            case 1:
                return type == "Double" && _random.Next(2) == 0
                    ? (_random.Next(5) == 0 ? $"math.sqrt({Expression("Double", depth - 1)})" : $"math.sqrt(math.abs({Expression("Double", depth - 1)}))")
                    : $"math.{Pick(["min", "max"])}({Expression(type, depth - 1)}, {Expression(type, depth - 1)})";
            case 2 when type is "Double" or "Float" && _random.Next(2) == 0:
                return Rounding(Expression(type, depth - 1));
            case 2:
                return _random.Next(2) == 0 ? $"(-{Operand(type)})" : $"math.abs({Expression(type, depth - 1)})";
            case 3 when type is "Int" or "Long":
                return $"({Expression(type, depth - 1)} {Pick(["& 255", ">> 3", "& 7", "<< 2", "| 6", "^ 9"])})";
            case 4 when type == "Int":
                return $"(if {Condition(1)} {{ {Expression(type, depth - 1)} }} else {{ {Expression(type, depth - 1)} }})";
            default:
                return $"({Expression(type, depth - 1)} {Pick(["+", "-", "*", "+", "-", "*", "+", "-", "*", "+", "-", "*", "/", "%"])} {Expression(type, depth - 1)})";
        }
    }

    private string Conversion(string type, int depth) => type switch
    {
        "Int" => $"Int({Expression(Pick(["Long", "Double"]), depth - 1)})",
        "Long" => $"Long({Expression(Pick(["Int", "Double"]), depth - 1)})",
        "Double" => $"Double({Expression(Pick(["Int", "Long", "Float"]), depth - 1)})",
        _ => $"Float({Expression(Pick(["Int", "Double"]), depth - 1)})"
    };

    private string Operand(string type)
    {
        var candidates = _names.Where(name => name.Type == type).Select(static name => name.Name).ToArray();
        if (candidates.Length > 0 && _random.Next(10) < 6)
        {
            return candidates[_random.Next(candidates.Length)];
        }

        if (_random.Next(6) == 0 && Call(type) is { } call)
        {
            return call;
        }

        if (_random.Next(5) == 0 && ShortCall(type, _random.Next(ShortFunctions), () => _random.Next(4) == 0 ? Literal("Int") : SimpleIndex(), () => Pick(["x", "y", "p.x", "2.0", "(x * y)", "(-1.5)"]), Pick(["p", "r"])) is { } expanded)
        {
            return expanded;
        }

        return (type, _random.Next(3)) switch
        {
            ("Double", 0) => $"{Pick(["p", "r", "p", "r", "large.inner"])}.{Pick(["x", "y"])}",
            ("Double", 1) => $"{Pick(["d", "v", "e"])}[{SimpleIndex()}]",
            ("Float", 0) => $"g[{SimpleIndex()}]",
            ("Int", 0) => Pick(["p.k", "r.k", "d.length", "e.length", "Int(v.count)", "q[1]"]),
            ("Int", 1) => $"q[{SimpleIndex()}]",
            _ => Literal(type)
        };
    }

    /// <summary>Calls a function that can fail, and that can change what the rest of the expression reads.</summary>
    private string? Call(string type) => (type, _random.Next(5)) switch
    {
        ("Double", 4) => $"replace(large, {Pick(["p", "r"])}, {Pick(["x", "y", "0.5", "r.x", "large.inner.x"])})",
        ("Double", 0) => $"touch({Pick(["p", "r"])}, {Pick(["d", "e"])}, {Pick(["x", "y", "0.5", "r.x", "d[1]"])})",
        ("Double", 1) => $"half({Pick(["x", "y", "p.x", "r.y", "d[0]", "1.0e308"])})",
        ("Double", 2) => $"cell({SimpleIndex()}, {Pick(["0", "1", "i", "j", "p.k", "next(r)"])})",
        ("Double", _) => $"Double(next({Pick(["p", "r"])}))",
        ("Int", < 2) => $"next({Pick(["p", "r"])})",
        _ => null
    };

    private string SimpleIndex()
    {
        var candidates = _names.Where(static name => name.Type == "Int").Select(static name => name.Name).ToArray();
        return _random.Next(16) switch
        {
            0 => candidates[_random.Next(candidates.Length)],
            1 => $"{candidates[_random.Next(candidates.Length)]} * {candidates[_random.Next(candidates.Length)]} + {Pick(["0", "1", "2"])}",
            2 => "2",
            < 7 => $"({candidates[_random.Next(candidates.Length)]} & 1)",
            _ => Pick(["0", "1"])
        };
    }

    private string RandomType() => Pick(["Int", "Int", "Long", "Double", "Double", "Float"]);

    private string Literal(string type)
    {
        var literal = Value(type);
        return literal[0] == '-' ? $"({literal})" : literal;
    }

    private string Value(string type)
    {
        var isLimit = _random.Next(_rarity) == 0;
        return Pick(type switch
        {
            "Int" => isLimit ? IntLiterals : SmallInts,
            "Long" => isLimit ? LongLiterals : SmallLongs,
            "Float" => isLimit ? FloatLiterals : SmallFloats,
            _ => isLimit ? DoubleLiterals : SmallDoubles
        });
    }

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(string text) => _text.Append(' ', _indentation * 4).Append(CultureInfo.InvariantCulture, $"{text}").Append('\n');
}
