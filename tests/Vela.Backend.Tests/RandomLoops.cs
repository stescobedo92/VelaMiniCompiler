using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with random loops over arrays of whole numbers, whose iterations read elements of the ones
/// before them. Two parameters are often the same array, and many loops leave it or fail in the middle.
/// </summary>
internal sealed class RandomLoops(int seed)
{
    private const int Functions = 40;
    private const int Calls = 8;
    private static readonly string[] Ints = ["a", "b", "c"];
    private static readonly string[] Longs = ["u", "w"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<(string Name, bool IsLong, bool Mutable)> _names = [];
    private int _identifier;

    public static string Create(int seed) => new RandomLoops(seed).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.math as math;

            fn first(x: Int, y: Int) -> Int { return x; }
            fn near(x: Int, y: Int) -> Int { return x - y & 15; }

            fn show(a: Array<Int>, b: Array<Int>, c: Array<Int>, u: Array<Long>, w: Array<Long>) -> Void {
                var text = "  ";
                for x in a { text += $"{x} "; }
                text += "| ";
                for x in b { text += $"{x} "; }
                text += "| ";
                for x in c { text += $"{x} "; }
                text += "| ";
                for x in u { text += $"{x} "; }
                text += "| ";
                for x in w { text += $"{x} "; }
                print(text);
            }

            fn ints(count: Int, seed: Int, mask: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = (i * 7919 + seed * 104729) % 1000 & mask; }
                return result;
            }

            fn longs(count: Int, seed: Int) -> Array<Long> {
                let result = Array<Long>(count);
                for i in 0..count { result[i] = Long((i * 31 + seed * 17) % 9); }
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

    private void WriteCall(int index, int call)
    {
        var name = $"{index}_{call}";
        var size = _random.Next(8) == 0 ? _random.Next(4) : 5 + _random.Next(6);
        var mask = _random.Next(4) == 0 ? 1023 : 7;
        Line(1, $"let a{name} = ints({size}, {call}, {mask});");
        Line(1, $"let b{name} = {(_random.Next(4) == 0 ? $"a{name}" : $"ints({Size()}, {call + 1}, {mask})")};");
        Line(1, $"let c{name} = {(_random.Next(4) == 0 ? $"{Pick(["a", "b"])}{name}" : $"ints({Size()}, {call + 2}, {mask})")};");
        Line(1, $"let u{name} = longs({Size()}, {call});");
        Line(1, $"let w{name} = {(_random.Next(4) == 0 ? $"u{name}" : $"longs({Size()}, {call + 1})")};");
        if (_random.Next(3) == 0 && size > 2)
        {
            Line(1, $"a{name}[{_random.Next(size)}] = {Pick(["2147483647", "-2147483647", "2147483000"])};");
        }

        var from = Pick(["-1", "0", "1", "1", "2", "2", "2", "2", "2", "2", "2", "2147483646"]);
        var to = from == "2147483646" ? "2147483647" : (size + _random.Next(-3, _random.Next(4) == 0 ? 2 : 0)).ToString(CultureInfo.InvariantCulture);
        Line(1, "try {");
        Line(2, $"print($\"l{name} {{l{index}(a{name}, b{name}, c{name}, u{name}, w{name}, {from}, {to}, {(_random.Next(6) == 0 ? _random.Next(-1, 8) : 1 + _random.Next(3))})}}\");");
        Line(1, "} catch VelaRuntimeException error {");
        Line(2, "print(error.message);");
        Line(1, "}");
        Line(1, $"show(a{name}, b{name}, c{name}, u{name}, w{name});");

        int Size() => Math.Max(0, size + (_random.Next(6) == 0 ? _random.Next(-1, 2) : 0));
    }

    private void WriteFunction(int index)
    {
        _names.Clear();
        _names.AddRange([("k", false, false), ("total", false, true), ("big", true, true)]);
        Line(0, $"fn l{index}(a: Array<Int>, b: Array<Int>, c: Array<Int>, u: Array<Long>, w: Array<Long>, from: Int, to: Int, k: Int) -> Text {{");
        var isFunctionValue = _random.Next(3) == 0;
        if (isFunctionValue)
        {
            Line(1, "let work = fn(from: Int, to: Int) -> Text {");
        }

        Line(1, "var total = 1;");
        Line(1, "var big = 1L;");
        var isGuarded = _random.Next(4) == 0;
        if (isGuarded)
        {
            Line(1, "try {");
        }

        Line(1, _random.Next(8) == 0 ? "for j in 1..a.length {" : $"for j in from..{Pick(["", "="])}to {{");
        WriteBlock(2, 1 + _random.Next(6), 0);
        Line(1, "}");
        if (isGuarded)
        {
            Line(1, "} catch VelaRuntimeException error {");
            Line(2, "return $\"{total} {big} {error.message}\";");
            Line(1, "}");
        }

        Line(1, "return $\"{total} {big}\";");
        if (isFunctionValue)
        {
            Line(1, "};");
            Line(1, "return work(from, to);");
        }

        Line(0, "}");
        Line(0, string.Empty);
    }

    private void WriteBlock(int level, int count, int depth)
    {
        var known = _names.Count;
        for (var index = 0; index < count; index++)
        {
            WriteStatement(level, depth);
        }

        _names.RemoveRange(known, _names.Count - known);
    }

    private void WriteStatement(int level, int depth)
    {
        switch (_random.Next(depth < 2 ? 16 : 11))
        {
            case 0 or 1 or 2:
                var isLong = _random.Next(4) == 0;
                var isMutable = _random.Next(3) > 0;
                var name = $"n{_identifier++}";
                Line(level, $"{(isMutable ? "var" : "let")} {name} = {Value(isLong)};");
                _names.Add((name, isLong, isMutable));
                break;
            case 3 or 4:
                var (target, targetIsLong, _) = Mutable();
                Line(level, $"{target} {Pick(["=", "=", "+=", "-="])} {Expression(targetIsLong, 2)};");
                break;
            case 5 or 6 or 7 or 8:
                var writesLong = _random.Next(4) == 0;
                Line(level, $"{Element(writesLong, 1)} {Pick(["=", "=", "+="])} {Value(writesLong)};");
                break;
            case 9 or 10:
                // The compiler writes these choices without a jump.
                var (best, bestIsLong, _) = Mutable();
                var value = Expression(bestIsLong, 1);
                var (left, right) = _random.Next(2) == 0 ? (best, value) : (value, best);
                Line(level, $"if {left} {Pick(["<", "<=", ">", ">="])} {right} {{ {best} = {(_random.Next(8) == 0 ? Expression(bestIsLong, 1) : value)}; }}");
                break;
            case 11 or 12 or 13:
                Line(level, $"if {Condition()} {{");
                WriteBlock(level + 1, 1 + _random.Next(3), depth + 1);
                if (_random.Next(2) == 0)
                {
                    Line(level, _random.Next(3) == 0 ? $"}} else if {Condition()} {{" : "} else {");
                    WriteBlock(level + 1, 1 + _random.Next(3), depth + 1);
                }

                Line(level, "}");
                break;
            case 14:
                Line(level, $"if {Condition()} {{");
                WriteBlock(level + 1, _random.Next(2), depth + 1);
                Line(level + 1, Pick(["break;", "return $\"out {total}\";", "return $\"at {j} {a[j]}\";", "break;", "continue;"]));
                Line(level, "}");
                break;
            default:
                Line(level, $"total = math.{Pick(["min", "max"])}(total, {Expression(false, 1)});");
                break;
        }
    }

    private string Value(bool isLong) => _random.Next(5) == 0
        ? $"if {Condition()} {{ {Expression(isLong, 1)} }} else {{ {Expression(isLong, 1)} }}"
        : Expression(isLong, 2);

    private (string Name, bool IsLong, bool Mutable) Mutable()
    {
        var mutable = _names.Where(static name => name.Mutable).ToArray();
        return mutable[_random.Next(mutable.Length)];
    }

    private string Condition()
    {
        var isLong = _random.Next(5) == 0;
        var simple = $"{Expression(isLong, 1)} {Pick(["<", "<=", ">", ">=", "==", "!="])} {Expression(isLong, 1)}";
        return _random.Next(3) == 0 ? $"{simple} {Pick(["&&", "||"])} {Expression(false, 1)} > {Expression(false, 1)}" : simple;
    }

    // Most reads are of a few arrays and near the current element, so that most loops keep some of them.
    private string Element(bool isLong, int depth) => $"{Pick(isLong ? Longs : Ints)}[{Index(depth)}]";

    private string Index(int depth) => _random.Next(24) switch
    {
        < 7 => "j",
        < 13 => "j - 1",
        < 15 => "j - 2",
        < 17 => "j + 1",
        17 => "1 + j",
        18 => "k",
        19 => "k - 1",
        20 => "(j - 1)",
        21 => "k + 1",
        22 when depth > 0 => $"{Element(false, 0)} & 3",
        _ => "j / 2"
    };

    private string Expression(bool isLong, int depth)
    {
        if (depth == 0 || _random.Next(3) == 0)
        {
            return Operand(isLong);
        }

        if (isLong)
        {
            return _random.Next(6) == 0
                ? $"Long({Expression(false, depth - 1)})"
                : $"({Expression(true, depth - 1)} {Pick(["+", "+", "-", "& 7L +"])} {Expression(true, depth - 1)})";
        }

        return _random.Next(12) switch
        {
            < 6 => $"({Expression(false, depth - 1)} {Pick(["+", "+", "+", "-", "-", "*", "&", "^"])} {Expression(false, depth - 1)})",
            < 9 => $"math.{Pick(["min", "max"])}({Expression(false, depth - 1)}, {Expression(false, depth - 1)})",
            9 => $"{Pick(["first", "near"])}({Expression(false, depth - 1)}, {Expression(false, depth - 1)})",
            10 => $"Int({Expression(true, depth - 1)} & 255L)",
            _ => $"({Expression(false, depth - 1)} {Pick(["/", "%"])} {Pick(["3", "7", "5", "4", Operand(false)])})"
        };
    }

    private string Operand(bool isLong)
    {
        var names = _names.Where(name => name.IsLong == isLong).ToArray();
        return _random.Next(10) switch
        {
            < 6 => Element(isLong, 1),
            < 8 when names.Length > 0 => names[_random.Next(names.Length)].Name,
            8 when !isLong => "j",
            _ => isLong ? Pick(["1L", "2L", "5L"]) : Pick(["1", "1", "2", "3", "0", "-1"])
        };
    }

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int level, string text) => _text.Append(' ', level * 4).Append(CultureInfo.InvariantCulture, $"{text}").Append('\n');
}
