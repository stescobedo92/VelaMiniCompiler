using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs whose expressions contain assignments to variables, fields and elements. Each function
/// prints everything that it can change, also when an index or a division fails.
/// </summary>
internal sealed class RandomAssignments(int seed)
{
    private const int Functions = 25;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<string> _indexes = [];
    private int _identifier;

    public static string Create(int seed) => new RandomAssignments(seed).Write();

    private string Write()
    {
        _text.Append("""
            class Box(start: Int) { public var value: Int = start; }
            struct Pair { var id: Int; var size: Double; }
            fn join(x: Int, y: Int) -> Int { return x * 3 + y; }
            fn limit(x: Double) -> Double { if x > 1000.0 { return 1.0; } if x < -1000.0 { return -1.0; } return x; }

            """);
        for (var index = 0; index < Functions; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $$"""
                fn f{{index}}(n: Int) -> Void {
                    var a = 1; var b = n; var c = 4; var u = 1.5; var v = 0.5; var p = true; var q = false;
                    var l = [1, 2, 3, 4, 5, 6, 7, 8]; let i = Array<Int>(8); let d = Array<Double>(8); let f = Array<Bool>(8);
                    var g = [[1, 2, 3], [4, 5, 6]]; let o = Box(2); var s = Pair(1, 2.0);
                    try {

                """);
            Block(3, 5);
            _text.Append("""
                    } catch VelaRuntimeException error { print(error.message); }
                    print($"{a} {b} {c} {u} {v} {p} {q} {o.value} {s.id} {s.size} {g[1][2]}");
                    for x in 0..8 { print($"{l[x]} {i[x]} {d[x]} {f[x]}"); }
                }

                """);
        }

        _text.Append("fn main() -> Void {\n");
        for (var index = 0; index < Functions; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"    f{index}(3); f{index}(-7);\n");
        }

        return _text.Append("}\n").ToString();
    }

    private void Block(int depth, int statements)
    {
        for (var count = _random.Next(1, statements + 1); count > 0; count--)
        {
            Statement(depth);
        }
    }

    private void Statement(int depth)
    {
        switch (depth == 0 ? _random.Next(5) : _random.Next(9))
        {
            case 0 or 1:
                Line(Grouped($"{IntPlace(1)} = {Small(3)}"));
                break;
            case 2:
                Line(Grouped($"{DoublePlace(1)} = {Limited(3)}"));
                break;
            case 3 when _random.Next(2) == 0:
                // The value changes the variable that has already chosen the element.
                Line($"c = ({Int(1)}) & 7; d[c] = (d[c = {Pick("0", "3", "7")}] + {Double(2)}) * 0.001;");
                break;
            case 3:
                Line($"{Pick("a", "b")} += {Small(2)};");
                break;
            case 4:
                Line($"{Pick("p", "q")} = {Bool(3)};");
                break;
            case 5 or 6:
                Line($"if {Bool(3)} {{");
                Block(depth - 1, 2);
                Line("} else {");
                Block(depth - 1, 2);
                Line("}");
                break;
            case 7:
                var index = $"x{_identifier++}";
                Line($"for {index} in 0..8 {{");
                _indexes.Add(index);
                Block(depth - 1, 3);
                _ = _indexes.Remove(index);
                Line("}");
                break;
            default:
                var count = $"w{_identifier++}";
                var isBelow = $"({count} = {count} + 1) < 9";
                Line($"var {count} = 0;");
                Line($"while {(_random.Next(2) == 0 ? $"{isBelow} && {Bool(2)}" : $"{Bool(2)} && {isBelow}")} {{");
                Block(depth - 1, 2);
                Line("}");
                break;
        }
    }

    private string Grouped(string assignment) => _random.Next(3) == 0 ? $"({assignment});" : $"{assignment};";

    private string IntPlace(int depth) => Pick("a", "b", "c", "a", "b", "c", "o.value", "s.id", "g[1][2]", $"l[{Index(depth)}]", $"i[{Index(depth)}]");

    private string DoublePlace(int depth) => Pick("u", "v", "u", "v", "s.size", $"d[{Index(depth)}]");

    // Few indexes are wrong, so that most functions reach their end.
    private string Index(int depth) => _random.Next(20) switch
    {
        < 8 => Pick("0", "3", "7"),
        < 12 when _indexes.Count > 0 => _indexes[_random.Next(_indexes.Count)],
        < 18 => $"({Int(depth - 1)}) & 7",
        18 => $"{Pick("a", "b", "c")} = {Pick("0", "2", "5")}",
        _ => $"({Int(depth - 1)}) & 15"
    };

    private string Int(int depth) => (depth <= 0 ? 0 : _random.Next(20)) switch
    {
        < 4 => Pick("a", "b", "c", "n", "o.value", "7", "2"),
        < 9 => $"({IntPlace(depth - 1)} = {Small(depth - 1)})",
        < 13 => $"({Int(depth - 1)} {Pick("+", "-", "|", "&", "^")} {Int(depth - 1)})",
        13 => $"({Int(depth - 1)} {Pick("%", "*")} {Pick("3", "5")})",
        14 => $"({Int(depth - 1)} / {Int(depth - 1)})",
        15 => $"(if {Bool(depth - 1)} {{ {Assigned(depth - 1)} }} else {{ {Assigned(depth - 1)} }})",
        16 => $"(match {Assigned(depth - 1)} {{ case 3 => {Int(depth - 1)}, default => {Assigned(depth - 1)} }})",
        17 => $"join({Assigned(depth - 1)}, {Assigned(depth - 1)})",
        18 => $"(-{Int(depth - 1)})",
        _ => $"{Pick("l", "i")}[{Index(depth - 1)}]"
    };

    private string Small(int depth) => $"({Int(depth)}) % 1009";

    private string Assigned(int depth) => _random.Next(2) == 0 ? $"{Pick("a", "b", "c")} = {Small(depth)}" : Int(depth);

    private string Double(int depth) => (depth <= 0 ? 0 : _random.Next(10)) switch
    {
        < 2 => Pick("u", "v", "1.5", "0.25"),
        < 5 => $"({DoublePlace(depth - 1)} = {Limited(depth - 1)})",
        < 8 => $"({Double(depth - 1)} {Pick("+", "-", "*")} {Double(depth - 1)})",
        8 => $"Double({Small(depth - 1)})",
        _ => $"d[{Index(depth - 1)}]"
    };

    private string Limited(int depth) => _random.Next(3) == 0 ? $"{Double(depth)} * 0.001" : $"limit({Double(depth)})";

    private string Bool(int depth) => (depth <= 0 ? 0 : _random.Next(10)) switch
    {
        0 => Pick("p", "q", "a > b", "u < v"),
        < 4 => $"({Bool(depth - 1)} {Pick("&&", "||", "&&", "||", "^")} {Bool(depth - 1)})",
        < 6 => $"({Pick("p", "q", $"f[{Index(depth - 1)}]")} = {Bool(depth - 1)})",
        6 => $"!({Bool(depth - 1)})",
        7 => $"({Double(depth - 1)} {Pick("<", ">", "<=")} {Double(depth - 1)})",
        _ => $"({Int(depth - 1)} {Pick("<", ">", "==", "!=")} {Int(depth - 1)})"
    };

    private string Pick(params ReadOnlySpan<string> choices) => choices[_random.Next(choices.Length)];

    private void Line(string text) => _text.Append("        ").Append(text).Append('\n');
}
