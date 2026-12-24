using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes the bodies of random loops that change arrays, lists and objects, some of which belong to all the iterations.
/// When the compiler accepts one of them for several cores, the order of its iterations cannot matter.
/// </summary>
internal sealed class RandomIterations(int seed)
{
    public const int Size = 12;

    private const string Parameters = "a: Array<Int>, b: Array<Int>, m: Array<Array<Int>>, l: List<Int>, s: Array<List<Int>>, o: Box, t: Array<Box>, h: Array<Holder>, p: Array<Pair>";
    private const string Arguments = "w.a, w.b, w.m, w.l, w.s, w.o, w.t, w.h, w.p";

    private const string Declarations = """
        include vela.core.parallel as parallel;
        include vela.core.text as text_tools;

        class Box(start: Int) {
            var count: Int = start;
            var items: List<Int> = List<Int>();
            fn put(value: Int) -> Void { self.count = value; self.items.append(value); }
            fn get() -> Int { return self.count; }
            fn list() -> List<Int> { return self.items; }
            fn link(items: List<Int>) -> Void { self.items = items; }
        }
        record Holder { items: List<Int>; id: Int; }
        struct Pair { var row: Array<Int>; var id: Int; fn set(value: Int) -> Void { self.id = value; } fn write(value: Int) -> Void { let mine = self.row; mine[0] = value; } }
        enum Shape { Row(cells: Array<Int>), Items(list: List<Int>) }

        class World() {
            var a: Array<Int> = numbers(1);
            var b: Array<Int> = numbers(2);
            m: Array<Array<Int>> = parallel.map(0..12, fn(i: Int) -> Array<Int> { return numbers(i); });
            var l: List<Int> = items(3);
            s: Array<List<Int>> = parallel.map(0..12, fn(i: Int) -> List<Int> { return items(i); });
            o: Box = Box(5);
            t: Array<Box> = parallel.map(0..12, fn(i: Int) -> Box { return Box(i); });
            h: Array<Holder> = parallel.map(0..12, fn(i: Int) -> Holder { return Holder(items(i + 4), i); });
            p: Array<Pair> = parallel.map(0..12, fn(i: Int) -> Pair { return Pair(numbers(i + 7), i); });
        }

        fn numbers(seed: Int) -> Array<Int> { let row = Array<Int>(12); for x in 0..12 { row[x] = (x * 7 + seed * 5) % 23; } return row; }
        fn items(seed: Int) -> List<Int> { let list = List<Int>(); for x in 0..12 { list.append((x * 5 + seed * 3) % 19); } return list; }
        fn show(row: Array<Int>) -> Text { var text = "["; for x in row { text += $"{x} "; } return text + "]"; }
        fn show_list(list: List<Int>) -> Text { var text = "("; for x in list { text += $"{x} "; } return text + ")"; }
        fn describe(w: World) -> Text {
            var text = show(w.a) + show(w.b) + show_list(w.l) + $"{w.o.count}" + show_list(w.o.items);
            for i in 0..12 { text += show(w.m[i]) + show_list(w.s[i]) + $"{w.t[i].count}" + show_list(w.t[i].items) + $"{w.h[i].id}" + show_list(w.h[i].items) + $"{w.p[i].id}" + show(w.p[i].row); }
            return text;
        }
        fn world(kind: Int) -> World {
            let w = World();
            if kind == 1 { w.b = w.a; }
            if kind == 2 { w.l = w.s[3]; }
            if kind == 3 { w.o.items = w.l; }
            if kind == 4 { w.m[5] = w.a; }
            if kind == 5 { w.m[2] = w.m[7]; w.t[1] = w.t[2]; }
            return w;
        }

        fn fill(row: Array<Int>, value: Int) -> Void { for x in 0..row.length { row[x] = (row[x] + value) & 1023; } }
        fn total(row: Array<Int>) -> Int { var sum = 0; for x in row { sum = (sum * 3 + x) & 1023; } return sum; }
        fn sum_of(list: List<Int>) -> Int { var sum = 0; for x in list { sum = (sum * 3 + x) & 1023; } return sum; }
        fn same(row: Array<Int>) -> Array<Int> { return row; }
        fn choose(first: Array<Int>, second: Array<Int>, value: Int) -> Array<Int> { return if value % 2 == 0 { first } else { second }; }
        fn add(list: List<Int>, value: Int) -> Void { list.append(value); }
        fn move_to(to: Array<Int>, from: Array<Int>, place: Int) -> Void { to[place] = from[(place + 1) % 12]; }
        fn put_row(rows: Array<Array<Int>>, place: Int, row: Array<Int>) -> Void { rows[place] = row; }
        fn link(box: Box, list: List<Int>) -> Void { box.items = list; }
        fn wrap(list: List<Int>) -> Box { let box = Box(1); box.items = list; return box; }
        fn run(work: Fn<(Int), Void>, value: Int) -> Void { work(value); }
        fn first_of(rows: Array<Array<Int>>, place: Int) -> Array<Int> { return rows[place]; }


        """;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<(string Name, char Type, bool Mutable)> _names = [];
    private int _identifier;
    private int _depth;

    // Most loops use only their own elements, or almost none of them would be right.
    private int _care;

    /// <summary>Returns a program with a parallel loop for each body.</summary>
    public static string Program(IReadOnlyList<string> bodies) => Write(bodies, ["p"], string.Empty);

    /// <summary>Returns a program that runs each body forwards, backwards and on several cores, and prints those with different results.</summary>
    public static string Comparison(IReadOnlyList<string> bodies)
    {
        var calls = new StringBuilder();
        for (var index = 0; index < bodies.Count; index++)
        {
            _ = calls.Append(CultureInfo.InvariantCulture, $$"""
                fn check{{index}}(kind: Int) -> Int {
                    var parallel_result = "";
                    let w = world(kind);
                    try { p{{index}}({{Arguments}}); parallel_result = describe(w); } catch VelaRuntimeException error { parallel_result = error.message; }
                    if text_tools.contains(parallel_result, "are the same ") { return 1; }

                    // Another iteration fails first in another order, but one of them always does.
                    if text_tools.length(parallel_result) < 300 { parallel_result = "failed"; }
                    let forwards = f{{index}}_result(kind);
                    if forwards != r{{index}}_result(kind) { print($"{{index}} {kind} depends on the order"); }
                    if forwards != parallel_result { print($"{{index}} {kind} is different on several cores: {parallel_result}"); }
                    return 0;
                }
                fn f{{index}}_result(kind: Int) -> Text { let w = world(kind); try { f{{index}}({{Arguments}}); return describe(w); } catch VelaRuntimeException error { return "failed"; } }
                fn r{{index}}_result(kind: Int) -> Text { let w = world(kind); try { r{{index}}({{Arguments}}); return describe(w); } catch VelaRuntimeException error { return "failed"; } }

                """);
        }

        _ = calls.AppendLine("fn main() -> Void { var stopped = 0;");
        for (var index = 0; index < bodies.Count; index++)
        {
            _ = calls.AppendLine(CultureInfo.InvariantCulture, $"for kind in 0..6 {{ stopped += check{index}(kind); }}");
        }

        return Write(bodies, ["p", "f", "r"], calls.AppendLine("print($\"stopped {stopped}\"); }").ToString());
    }

    /// <summary>Returns the name of the function that a position of the program belongs to.</summary>
    public static int BodyAt(string program, int position)
    {
        var start = program.LastIndexOf("\nfn p", position, StringComparison.Ordinal) + 5;
        return int.Parse(program.AsSpan(start, program.IndexOf('(', start) - start), CultureInfo.InvariantCulture);
    }

    private static string Write(IReadOnlyList<string> bodies, string[] kinds, string end)
    {
        var program = new StringBuilder(Declarations);
        for (var index = 0; index < bodies.Count; index++)
        {
            foreach (var kind in kinds)
            {
                var (before, body) = (bodies[index][..bodies[index].IndexOf('#', StringComparison.Ordinal)], bodies[index][(bodies[index].IndexOf('#', StringComparison.Ordinal) + 1)..]);
                _ = program.AppendLine(CultureInfo.InvariantCulture, $"\nfn {kind}{index}({Parameters}) -> Void {{").Append(before).AppendLine(kind switch
                {
                    "p" => $"parallel.for_each(0..12, fn(i: Int) -> Void {{\n{body}}});",
                    "f" => $"for i in 0..12 {{\n{body}}}",
                    _ => $"for back in 0..12 {{ let i = 11 - back;\n{body}}}"
                }).AppendLine("}");
            }
        }

        return program.AppendLine().Append(end.Length == 0 ? "fn main() -> Void { }\n" : end).ToString();
    }

    /// <summary>Returns the statements before a loop and, after a <c>#</c>, the ones of its body.</summary>
    public string Body()
    {
        _ = _text.Clear();
        _names.Clear();
        _identifier = 0;
        _depth = 0;
        _care = _random.Next(4) switch { 0 => 2, 1 => 6, _ => 40 };
        for (var count = _random.Next(3); count > 0; count--)
        {
            // There is no iteration before the loop.
            var (start, identifier) = (_text.Length, _identifier);
            Declare(isInLoop: false);
            var line = Regex.Replace(_text.ToString(start, _text.Length - start), @"\bi\b", Pick("3", "0", "8"));
            _ = _text.Remove(start, _text.Length - start);
            if (Regex.IsMatch(line, @"\bp\[|\bh\[|\]\.|wrap|items|list\("))
            {
                // Something that is inside an element cannot have another name, and the program does not look for it.
                _names.RemoveAt(_names.Count - 1);
                _identifier = identifier;
                continue;
            }

            _ = _text.Append(line);
        }

        // An iteration cannot change them, and it can use them.
        for (var index = 0; index < _names.Count; index++)
        {
            _names[index] = _names[index] with { Mutable = _names[index].Mutable && _random.Next(_care) == 0 };
        }

        _ = _text.Append('#');
        Statements(1 + _random.Next(6));
        return _text.ToString();
    }

    private void Statements(int count)
    {
        var known = _names.Count;
        _depth++;
        for (; count > 0; count--)
        {
            Statement();
        }

        _depth--;
        _names.RemoveRange(known, _names.Count - known);
    }

    private void Statement()
    {
        switch (_random.Next(_depth < 3 ? 25 : 19))
        {
            case < 6:
                Declare(isInLoop: true);
                break;
            case < 9:
                Line($"{Row(true)}[{Place()}] {Pick("=", "=", "+=")} {Number()} & 255;");
                break;
            case 9:
                Line(Pick($"{Items(true)}.append({Number()});", $"add({Items(true)}, {Number()});", $"{Items(true)}.sort();", $"{Items(true)}[{Place()}] = {Number()};"));
                break;
            case 10:
                Line(Pick($"{BoxOf(true)}.put({Number()});", $"{BoxOf(true)}.count = {Number()};", $"{BoxOf(true)}.items = {Items(false)};", $"link({BoxOf(true)}, {Items(false)});", $"{BoxOf(true)}.link({Items(false)});"));
                break;
            case 11:
                Line(Pick($"fill({Row(true)}, {Number()});", $"move_to({Row(true)}, {Row(false)}, {Place()});", $"{Row(true)}.fill({Number()});", $"parallel.sort({Row(true)});"));
                break;
            case 12:
                Line(Pick($"m[{OwnPlace()}] = {Row(false)};", $"put_row(m, {OwnPlace()}, {Row(false)});", $"s[{OwnPlace()}] = {Items(false)};", $"t[{OwnPlace()}] = {BoxOf(false)};", $"h[{OwnPlace()}] = Holder({Items(false)}, {Number()});"));
                break;
            case 13:
                Line(Pick($"p[{OwnPlace()}].id = {Number()};", $"p[{OwnPlace()}].row = {Row(false)};", $"p[{OwnPlace()}].set({Number()});", $"p[{OwnPlace()}].write({Number()});", $"p[{OwnPlace()}] = Pair({Row(false)}, i);"));
                break;
            case < 19:
                var mutable = _names.FindAll(static name => name.Mutable);
                if (mutable.Count > 0)
                {
                    var target = mutable[_random.Next(mutable.Count)];
                    Line($"{target.Name} = {Value(target.Type, isChanged: false)};");
                }

                break;
            case 19 or 20:
                Line($"if {Number()} > {Number()} {{");
                Statements(1 + _random.Next(2));
                if (_random.Next(2) == 0)
                {
                    Line("} else {");
                    Statements(1 + _random.Next(2));
                }

                Line("}");
                break;
            case 21 or 22:
                var place = Name('i', isMutable: false);
                Line($"for {place} in 0..{Pick("2", "3", "12")} {{");
                Statements(1 + _random.Next(3));
                Line("}");
                _names.RemoveAt(_names.Count - 1);
                break;
            case 23:
                var argument = Number();
                var parameter = Name('i', isMutable: false);
                var isDirect = _random.Next(2) == 0;
                Line(isDirect ? $"run(fn({parameter}: Int) -> Void {{" : $"let work{parameter} = fn({parameter}: Int) -> Void {{");
                Statements(1 + _random.Next(2));
                Line(isDirect ? $"}}, {argument});" : $"}}; work{parameter}({argument});");
                _names.RemoveAt(_names.Count - 1);
                break;
            default:
                var (cells, list) = ($"n{_identifier++}", $"n{_identifier++}");
                Line($"let shape{cells} = if {Number()} > 9 {{ Shape.Row({Row(false)}) }} else {{ Shape.Items({Items(false)}) }}; match shape{cells} {{ case Row({cells}) {{");
                _names.Add((cells, 'r', false));
                Statements(1);
                _names.RemoveAt(_names.Count - 1);
                Line($"}} case Items({list}) {{");
                _names.Add((list, 'l', false));
                Statements(1);
                _names.RemoveAt(_names.Count - 1);
                Line("} }");
                break;
        }
    }

    private void Declare(bool isInLoop)
    {
        var type = isInLoop ? Pick("i", "i", "r", "r", "r", "l", "b", "q", "g", "c")[0] : Pick("i", "r", "l", "b")[0];
        if (type == 'g')
        {
            var (first, second) = (Row(false), Items(false));
            Line($"let ({Name('r', isMutable: false)}, {Name('l', isMutable: false)}) = ({first}, {second});");
            return;
        }

        if (type == 'c')
        {
            var row = Row(false);
            var rows = $"rows{_identifier}";
            Line($"let {rows} = List<Array<Int>>(); {rows}.append({row});");
            Line($"let {Name('r', isMutable: false)} = {rows}[0];");
            return;
        }

        var isMutable = _random.Next(3) == 0;
        var value = Value(type, isChanged: false);
        Line($"{(isMutable ? "var" : "let")} {Name(type, isMutable)} = {value};");
    }

    private string Value(char type, bool isChanged) => type switch
    {
        'i' => Number(),
        'r' => Row(isChanged),
        'l' => Items(isChanged),
        'b' => BoxOf(isChanged),
        _ => $"p[{OwnPlace()}]"
    };

    private string Number() => _random.Next(17) switch
    {
        < 3 => "i",
        < 6 when Local('i') is { } name => name,
        6 => $"({Number()} + {Number()}) % 97",
        7 or 8 => $"{Row(false)}[{Place()}]",
        9 => $"total({Row(false)})",
        10 => $"sum_of({Items(false)})",
        11 => $"{BoxOf(false)}.get()",
        12 => $"{BoxOf(false)}.count",
        13 => $"{Items(false)}.count",
        14 => $"h[{Place()}].id",
        15 => $"p[{Place()}].id",
        _ => _random.Next(9).ToString(CultureInfo.InvariantCulture)
    };

    // A place that is right for any array of the program.
    private string Place() => _random.Next(9) switch
    {
        < 5 => OwnPlace(),
        5 => $"({Pick("i", "i", Local('i') ?? "i")} % 12 + 12) % 12",
        6 => "(i + 1) % 12",
        _ => _random.Next(12).ToString(CultureInfo.InvariantCulture)
    };

    private string OwnPlace() => _random.Next(_care) == 0 ? Pick("0", "3", "i / 2", "(i + 1) % 12", "i ^ 1") : Pick("i", "i", "i", "11 - i");

    private string Row(bool isChanged) => _random.Next(isChanged ? 13 : 17) switch
    {
        < 4 when Local('r') is { } name => name,
        < 6 => $"m[{OwnPlace()}]",
        6 => $"p[{OwnPlace()}].row",
        7 => $"first_of(m, {OwnPlace()})",
        8 => $"same({Row(isChanged)})",
        9 when Local('q') is { } pair => $"{pair}.row",
        10 => $"choose({Row(isChanged)}, {Row(isChanged)}, i)",
        11 => $"{Row(false)}.copy()",
        _ when isChanged && _random.Next(_care) > 0 => "Array<Int>(12)",
        12 => $"(if i > 5 {{ {Row(isChanged)} }} else {{ {Row(isChanged)} }})",
        _ => Pick("a", "b", "a", "b", "numbers(i)")
    };

    private string Items(bool isChanged) => _random.Next(isChanged ? 10 : 12) switch
    {
        < 3 when Local('l') is { } name => name,
        < 5 => $"s[{OwnPlace()}]",
        5 => $"h[{OwnPlace()}].items",
        6 => $"{BoxOf(isChanged)}.items",
        7 => $"{BoxOf(isChanged)}.list()",
        8 => $"{Items(false)}.copy()",
        _ when isChanged && _random.Next(_care) > 0 => "items(i)",
        _ => Pick("l", "l", "items(2)")
    };

    private string BoxOf(bool isChanged) => _random.Next(isChanged ? 8 : 10) switch
    {
        < 3 when Local('b') is { } name => name,
        < 5 => $"t[{OwnPlace()}]",
        5 => $"wrap({Items(isChanged)})",
        6 => $"Box({Number()})",
        _ when isChanged && _random.Next(_care) > 0 => "Box(i)",
        _ => "o"
    };

    private string? Local(char type)
    {
        var names = _names.FindAll(name => name.Type == type);
        return names.Count == 0 ? null : names[_random.Next(names.Count)].Name;
    }

    private string Name(char type, bool isMutable)
    {
        var name = $"n{_identifier++}";
        _names.Add((name, type, isMutable));
        return name;
    }

    private string Pick(params string[] values) => values[_random.Next(values.Length)];

    private void Line(string text) => _text.AppendLine(text);
}
