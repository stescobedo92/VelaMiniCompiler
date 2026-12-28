using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with loops whose sums, differences and products of Int and Long often fail in the middle. Each
/// program prints everything that a loop has written until then, so an operation that runs too early or too late shows.
/// </summary>
internal sealed class RandomCheckedLoops(int seed)
{
    private const int Functions = 40;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private int _names;

    public static string Create(int seed) => new RandomCheckedLoops(seed).Write();

    private string Write()
    {
        _text.Append("""
            class State(first: Int, second: Long) { var steps: Int = first; var total: Long = second; }

            fn note(state: State, value: Int) -> Int {
                state.steps += value;
                return state.steps * 3;
            }

            fn array_of<T>(values: List<T>, empty: T) -> Array<T> {
                let result = Array<T>(values.count);
                for i in 0..values.count { result[i] = values[i]; }
                return result;
            }


            """);
        var calls = new List<string>();
        for (var index = 0; index < Functions; index++)
        {
            var isArray = _random.Next(2) == 0;
            var collection = isArray ? "Array" : "List";
            Line(0, $"fn f{index}(state: State, ints: {collection}<Int>, longs: {collection}<Long>, a: Int, b: Long, n: Int) -> Long {{");
            Line(1, "var x = a;");
            Line(1, "var y = b;");
            WriteLoop(1, 0);
            Line(1, "return y;");
            Line(0, "}");
            for (var call = 0; call < 6; call++)
            {
                var a = Pick(["0", "1", "-3", "77", "46341", "-46341", "2147483600", "-2147483600"]);
                var b = Pick(["0L", "1L", "-9L", "3037000500L", "-3037000500L", "9223372036854775000L", "-9223372036854775000L"]);
                calls.Add($"call{index}_{call}();");
                Line(0, $"fn call{index}_{call}() -> Void {{");
                Line(1, "let state = State(1, 1L);");
                Line(1, isArray ? $"let ints = array_of([1, -2, {a}, 5, 6, 40000, 8], 0);" : $"let ints = [1, -2, {a}, 5, 6, 40000, 8];");
                Line(1, isArray ? $"let longs = array_of([1L, 7L, {b}, -4L, 5L, 4294967296L, 3L], 0L);" : $"let longs = [1L, 7L, {b}, -4L, 5L, 4294967296L, 3L];");
                Line(1, $"try {{ print(f{index}(state, ints, longs, {a}, {b}, {_random.Next(1, 8)})); }} catch VelaRuntimeException error {{ print(error.message); }}");
                Line(1, "print($\"{state.steps} {state.total}\");");
                Line(1, "for value in ints { print(value); }");
                Line(1, "for value in longs { print(value); }");
                Line(0, "}");
            }
        }

        Line(0, "fn main() -> Void {");
        foreach (var call in calls)
        {
            Line(1, call);
        }

        Line(0, "}");
        return _text.ToString();
    }

    private void WriteLoop(int depth, int nesting)
    {
        var name = $"i{_names++}";
        if (_random.Next(3) == 0)
        {
            Line(depth, $"var {name} = 0;");
            Line(depth, $"while {name} < n {{");
            WriteStatements(depth + 1, nesting, name);
            Line(depth + 1, $"{name} += 1;");
        }
        else
        {
            Line(depth, $"for {name} in 0..n {{");
            WriteStatements(depth + 1, nesting, name);
        }

        Line(depth, "}");
    }

    private void WriteStatements(int depth, int nesting, string name)
    {
        for (var count = _random.Next(2, 5); count > 0; count--)
        {
            switch (_random.Next(nesting < 2 ? 15 : 10))
            {
                case 0 or 1:
                    Line(depth, $"x {Pick(["=", "+=", "-=", "*="])} {Value("Int", name, 2)};");
                    break;
                case 2 or 3:
                    Line(depth, $"y {Pick(["=", "+=", "-=", "*="])} {Value("Long", name, 2)};");
                    break;
                case 4:
                    Line(depth, $"ints[{name}] {Pick(["=", "+=", "-=", "*="])} {Value("Int", name, 2)};");
                    break;
                case 5:
                    Line(depth, $"longs[{name}] {Pick(["=", "+=", "-=", "*="])} {Value("Long", name, 2)};");
                    break;
                case 6:
                    Line(depth, $"state.total {Pick(["=", "+=", "-="])} {Value("Long", name, 1)};");
                    break;
                case 7:
                    Line(depth, $"if {Value("Int", name, 1)} > {Value("Int", name, 0)} {{ {Pick(["break;", "return y - 1L;", "state.steps += 1;", "x = 1;"])} }}");
                    break;
                case 8:
                    Line(depth, $"x = note(state, {Value("Int", name, 1)}) - {Value("Int", name, 1)};");
                    break;
                case 9:
                    Line(depth, $"let g{_names} = fn(value: Int) -> Int {{ return value * {Value("Int", name, 0)} + a; }};");
                    Line(depth, $"x = g{_names++}({Value("Int", name, 1)});");
                    break;
                case 10:
                    Line(depth, "try {");
                    WriteStatements(depth + 1, nesting + 1, name);
                    Line(depth, "} catch VelaRuntimeException error {");
                    Line(depth + 1, "print(error.message);");
                    Line(depth + 1, $"x = {Value("Int", name, 1)};");
                    Line(depth, Pick(["}", $"}} finally {{ y = y - {Value("Long", name, 1)}; }}"]));
                    break;
                case 11:
                    Line(depth, $"if {name} != 3 {{");
                    Line(depth + 1, $"defer note(state, {Value("Int", name, 1)});");
                    WriteStatements(depth + 1, nesting + 1, name);
                    Line(depth, "}");
                    break;
                default:
                    WriteLoop(depth, nesting + 1);
                    break;
            }
        }
    }

    private string Value(string type, string name, int depth)
    {
        if (depth == 0 || _random.Next(4) == 0)
        {
            return type == "Int"
                ? Pick(["x", "a", name, $"ints[{name}]", "state.steps", "3", "-7", "40", "65535"])
                : Pick(["y", "b", $"longs[{name}]", "state.total", $"Long({name})", "Long(x)", "3L", "-10L", "1000003L"]);
        }

        var operation = Pick(["+", "+", "-", "-", "*", "*", "%"]);
        return $"({Value(type, name, depth - 1)} {operation} {(operation == "%" ? type == "Int" ? "1009" : "1000000007L" : Value(type, name, depth - 1))})";
    }

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(text).Append('\n');
}
