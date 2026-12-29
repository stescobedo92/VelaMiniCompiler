using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with loops that choose what each element keeps, such as the least of two numbers. The collections
/// are often the same one, the indexes overlap, and some numbers make an operation fail in the middle of a loop.
/// </summary>
internal sealed class RandomChoices(int seed)
{
    /// <summary>The real numbers that a test changes for ones that a program can only receive from other code.</summary>
    public const string Missing = "98765.5";

    /// <inheritdoc cref="Missing"/>
    public const string Endless = "98766.5";

    private const int Functions = 40;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<string> _locals = [];
    private readonly List<string> _variables = [];
    private readonly List<string> _indexes = [];
    private readonly List<string> _operations = [];
    private string _type = string.Empty;
    private int _names;

    private bool IsReal => _type is "Double" or "Float";

    private string Suffix => _type switch { "Long" => "L", "Float" => "f", _ => string.Empty };

    public static string Create(int seed) => new RandomChoices(seed).Write();

    private string Write()
    {
        _text.Append("include vela.core.math as math;\n\n");
        foreach (var (type, suffix) in new[] { ("Int", string.Empty), ("Long", "L"), ("Double", ".0"), ("Float", ".0f") })
        {
            _text.Append(CultureInfo.InvariantCulture, $$"""
                fn array_{{type}}(count: Int, seed: Int, most: Int, place: Int, special: {{type}}) -> Array<{{type}}> {
                    let result = Array<{{type}}>(count);
                    for i in 0..count { result[i] = {{type}}(Int((Long(i) * 7919L + Long(seed) * 104729L) % Long(most))) - 40{{suffix}}; }
                    if place < count { result[place] = special; }
                    return result;
                }

                fn list_{{type}}(values: Array<{{type}}>) -> List<{{type}}> {
                    let result = List<{{type}}>();
                    for value in values { result.append(value); }
                    return result;
                }

                fn show_{{type}}(values: Array<{{type}}>) -> Void { for value in values { print(value); } }
                fn show_list_{{type}}(values: List<{{type}}>) -> Void { for value in values { print(value); } }


                """);
        }

        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"print(\"function {index}\"); calls{index}();");
        }

        Line(0, "}");
        return _text.ToString();
    }

    private void WriteFunction(int index)
    {
        _type = Pick(["Int", "Int", "Long", "Double", "Float"]);
        _names = 0;
        _indexes.Clear();
        _variables.Clear();
        _locals.Clear();
        _operations.Clear();
        var isList = _random.Next(3) == 0;
        var collection = isList ? $"List<{_type}>" : $"Array<{_type}>";
        Line(0, $"fn f{index}(a: {collection}, b: {collection}, c: {collection}, k: {_type}, m: {_type}, from: Int, to: Int, shift: Int, row: Int) -> Void {{");
        var isWhile = _random.Next(4) == 0;
        var isUp = _random.Next(3) != 0;
        if (isWhile)
        {
            Line(1, $"var i = {(isUp ? "from" : "to")};");
            Line(1, isUp ? Pick(["while i < to {", "while i <= to {", "while to > i {"]) : Pick(["while i > from {", "while i >= from {", "while from <= i {"]));
        }
        else
        {
            var isInclusive = _random.Next(4) == 0 ? "=" : string.Empty;
            Line(1, isUp ? $"for i in from..{isInclusive}to{Pick([string.Empty, string.Empty, " step 1"])} {{" : $"for i in to..{isInclusive}from step -1 {{");
        }

        _indexes.AddRange(["i", "i", "i", $"i + {_random.Next(1, 10)}", $"i - {_random.Next(1, 10)}", "i + shift", "i - shift", "i + row", $"{_random.Next(20)}", "row"]);
        if (_random.Next(4) == 0)
        {
            _indexes.Add("to - i");
        }

        if (_random.Next(4) == 0)
        {
            Line(2, "let at = i - shift;");
            _indexes.Add("at");
        }

        WriteStatements(2, _random.Next(1, 4), hasStore: true);
        if (isWhile)
        {
            Line(2, isUp ? "i += 1;" : "i -= 1;");
        }

        Line(1, "}");
        if (isWhile)
        {
            Line(1, "print(i);");
        }

        Line(0, "}");
        WriteCalls(index, isList);
    }

    private void WriteCalls(int index, bool isList)
    {
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < 7; call++)
        {
            var length = _random.Next(4) == 0 ? _random.Next(34) : _random.Next(34, 120);
            foreach (var name in new[] { "a", "b", "c" })
            {
                var special = _type switch
                {
                    "Int" => Pick(["2147483647", "-2147483648", "2147483600", "-2147483600", "3"]),
                    "Long" => Pick(["9223372036854775807L", "-9223372036854775807L - 1L", "9223372036854775800L", "3L"]),
                    "Double" => Pick([Missing, Endless, "1.7e308", "-1.7e308", "-0.0", "5e-324"]),
                    _ => Pick([Missing + "f", Endless + "f", "3.4e38f", "-3.4e38f", "-0.0f"])
                };
                var values = $"array_{_type}({length}, {_random.Next(50)}, {Pick(["1", "3", "90", "90", "2000"])}, {_random.Next(length * 3)}, {special})";
                Line(1, $"let {name}{call} = {(isList ? $"list_{_type}({values})" : values)};");
            }

            // Two parameters can be the same collection.
            var (first, second, third) = _random.Next(6) switch
            {
                0 or 1 => ("a", "a", "c"),
                2 => ("a", "b", "a"),
                3 => ("a", "a", "a"),
                _ => ("a", "b", "c")
            };
            var margin = _random.Next(12);
            var from = _random.Next(4) == 0 ? _random.Next(-1, 3) : margin;
            var to = Math.Max(from, length - (_random.Next(4) == 0 ? _random.Next(-1, 3) : margin + 1));
            var arguments = $"{first}{call}, {second}{call}, {third}{call}, {Number()}, {Number()}, {from}, {to}, {_random.Next(-9, 10)}, {_random.Next(-3, 40)}";
            Line(1, $"try {{ f{index}({arguments}); }} catch VelaRuntimeException error {{ print(error.message); }}");
            var show = isList ? $"show_list_{_type}" : $"show_{_type}";
            Line(1, $"{show}(a{call}); {show}(b{call}); {show}(c{call});");
        }

        Line(0, "}");
    }

    private void WriteStatements(int depth, int count, bool hasStore)
    {
        var (locals, variables) = (_locals.Count, _variables.Count);
        for (var statement = 0; statement < count; statement++)
        {
            if (hasStore && statement == count - 1)
            {
                WriteStore(depth);
                continue;
            }

            switch (_random.Next(6))
            {
                case 0 or 1:
                    var isMutable = _random.Next(3) == 0;
                    var name = $"x{_names++}";
                    Line(depth, $"{(isMutable ? "var" : "let")} {name} = {Value(2)};");
                    (isMutable ? _variables : _locals).Add(name);
                    break;
                case 2 when _variables.Count > 0:
                    Line(depth, $"{Pick([.. _variables])} {Pick(["=", "+=", "-="])} {Value(1)};");
                    break;
                case 3 when depth < 4:
                    WriteBranches(depth);
                    break;
                default:
                    WriteStore(depth);
                    break;
            }
        }

        _locals.RemoveRange(locals, _locals.Count - locals);
        _variables.RemoveRange(variables, _variables.Count - variables);
    }

    private void WriteBranches(int depth)
    {
        Line(depth, $"if {Condition(2)} {{");
        WriteStatements(depth + 1, _random.Next(1, 3), hasStore: false);
        if (_random.Next(2) == 0)
        {
            Line(depth, "} else {");
            WriteStatements(depth + 1, _random.Next(1, 3), hasStore: false);
        }

        Line(depth, "}");
    }

    private void WriteStore(int depth)
    {
        var target = $"{Pick(["b", "b", "b", "c", "a"])}[{Pick([.. _indexes.Take(_random.Next(3) == 0 ? _indexes.Count : 3)])}]";
        switch (_random.Next(5))
        {
            case 0 or 1:
                var value = Value(1);
                var operation = Pick(["<", "<=", ">", ">="]);
                Line(depth, $"if {(_random.Next(2) == 0 ? $"{value} {operation} {target}" : $"{target} {operation} {value}")} {{ {target} = {value}; }}");
                break;
            case 2:
                Line(depth, $"if {Condition(1)} {{ {target} = {Value(1)}; }}");
                break;
            case 3:
                Line(depth, $"{target} {Pick(["+=", "-="])} {Value(1)};");
                break;
            default:
                Line(depth, $"{target} = {Value(2)};");
                break;
        }
    }

    private string Condition(int depth) => _random.Next(depth == 0 ? 1 : 5) switch
    {
        1 => $"({Condition(depth - 1)} && {Condition(depth - 1)})",
        2 => $"({Condition(depth - 1)} || {Condition(depth - 1)})",
        3 => $"!({Condition(depth - 1)})",
        _ => $"{Value(1)} {Pick(["<", "<=", ">", ">=", "==", "!="])} {Value(1)}"
    };

    private string Value(int depth)
    {
        if (depth == 0 || _random.Next(3) == 0)
        {
            return _random.Next(8) switch
            {
                0 => Number(),
                1 => Pick(["k", "m"]),
                2 or 3 when _locals.Count + _variables.Count > 0 => Pick([.. _locals, .. _variables]),
                _ => $"{Pick(["a", "a", "b", "c"])}[{Pick([.. _indexes])}]"
            };
        }

        // Another part of the loop can have computed the same already, in other iterations.
        if (_operations.Count > 0 && _random.Next(4) == 0)
        {
            return Pick([.. _operations]);
        }

        var left = Value(depth - 1);
        var right = Value(depth - 1);
        var operation = Operation(left, right);
        if (!_locals.Concat(_variables).Any(name => operation.Contains(name, StringComparison.Ordinal)))
        {
            _operations.Add(operation);
        }

        return operation;
    }

    private string Operation(string left, string right) => _random.Next(12) switch
    {
        0 or 1 or 2 => $"({left} + {right})",
        3 or 4 => $"({left} - {right})",
        5 => IsReal ? $"({left} * {right})" : $"({left} & {right})",
        6 => IsReal ? $"({left} / {right})" : $"({left} {Pick(["|", "^"])} {right})",
        7 => $"math.min({left}, {right})",
        8 => $"math.max({left}, {right})",
        9 => $"math.abs({left})",
        10 => $"(-{left})",
        _ => $"(if {Condition(0)} {{ {left} }} else {{ {right} }})"
    };

    private string Number() => IsReal ? Pick(["1.5", "0.0", "-0.0", "-7.25", "20.0"]) + Suffix : Pick(["1", "0", "-3", "7", "2147483000", "-2147483000"]) + Suffix;

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(text).Append('\n');
}
