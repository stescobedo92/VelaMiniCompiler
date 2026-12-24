using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs that keep records of several sizes in every place that a value can have: lists, arrays that
/// are not full, maps, tuples, optional values, enums, structs, fields of classes and variables of function values.
/// </summary>
internal sealed class RandomRecords(int seed)
{
    private const int Functions = 25;
    private static readonly string[] Records = ["P", "Q", "R", "S", "W"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<Variable> _variables = [];
    private int _identifier;
    private bool _isValue;

    public static string Create(int seed) => new RandomRecords(seed).Write();

    private string Write()
    {
        // P, Q and R are small. S has another record inside, and W is too large to be a value.
        _text.Append("""
            record P { a: Int; b: Int; fn sum() -> Int { return (self.a + self.b) % 1009; } fn more(n: Int) -> P { return self with { a: (self.a + n) % 1009 }; } }
            record Q { a: Int; b: Double; name: Text; fn sum() -> Int { let read = fn(n: Int) -> Int { return n + self.a; }; return read(1) % 1009; } fn more(n: Int) -> Q { return Q((self.a + n) % 1009, self.b, self.name); } }
            record R { a: Int; exact: Bool; fn sum() -> Int { return if self.exact { self.a } else { 0 - self.a }; } fn more(n: Int) -> R { return R((self.a + n) % 1009, !self.exact); } }
            record S { a: Int; p: P; fn sum() -> Int { return (self.a + self.p.sum()) % 1009; } fn more(n: Int) -> S { return S(self.a, self.p.more(n)); } }
            record W { a: Int; b: Int; c: Int; p: P; q: Q; fn sum() -> Int { return (self.a + self.q.a + self.p.b) % 1009; } fn more(n: Int) -> W { return self with { a: (self.c + n) % 1009, c: self.b }; } }
            enum E { Empty, One(p: P), Two(q: Q, r: R) }
            struct T { var p: P; var s: S; var n: Int; }
            class C(p: P, q: Q) {
                var last: P = p;
                var other: Q = q;
                var maybe: S? = nil;
                var wide: W? = nil;
                fn put(value: P) -> Void { self.last = value; }
            }
            class Cell<V>(start: V) { var value: V = start; }
            fn same<V>(value: V) -> V { return value; }
            fn first<V>(values: List<V>, other: V) -> V { return if values.is_empty { other } else { values[0] }; }
            fn left<V>(value: (V, Int)) -> V { let (item, _) = value; return item; }
            fn blank<V>(size: Int) -> Array<V> { return Array<V>(size); }


            """.ReplaceLineEndings("\n"));
        for (var function = 0; function < Functions; function++)
        {
            WriteFunction(function);
        }

        _text.Append("fn main() -> Void {\n    for k in 0..6 {\n");
        for (var function = 0; function < Functions; function++)
        {
            var name = function.ToString(CultureInfo.InvariantCulture);
            _text.Append(CultureInfo.InvariantCulture, $"        try {{ print($\"{name}: {{f{name}(k, P(k, k * 7))}}\"); }} catch VelaRuntimeException error {{ print($\"{name}: {{error.message}}\"); }}\n");
        }

        return _text.Append("    }\n}\n").ToString();
    }

    private void WriteFunction(int number)
    {
        _variables.Clear();
        _identifier = 0;
        _text.Append(CultureInfo.InvariantCulture, $"fn f{number}(k: Int, p: P) -> Text {{\n    var total = 0;\n    let c = C(P(k, 1), Q(k, 0.5, \"c\"));\n    let counts = HashMap<P, Int>();\n    let sums = HashMap<Int, Long>();\n");
        _variables.Add(new Variable("p", "P", false));
        _variables.Add(new Variable("c", "C", false));
        WriteStatements(1, _random.Next(6, 14));
        _text.Append(CultureInfo.InvariantCulture, $"    return $\"{{total}} {{{Value("P", 1)}}} {{{Value(Pick(Records), 1)}}} {{c.last}} {{c.other}}\";\n}}\n\n");
    }

    private void WriteStatements(int level, int count)
    {
        var known = _variables.Count;
        for (var statement = 0; statement < count; statement++)
        {
            WriteStatement(level);
        }

        _variables.RemoveRange(known, _variables.Count - known);
    }

    private void WriteStatement(int level)
    {
        var margin = new string(' ', 4 * level);
        var record = Pick(Records);
        switch (_random.Next(level > 3 ? 15 : 22))
        {
            case 0 or 1:
                Declare(margin, "let", record, Value(record, 2));
                break;
            case 2 or 3:
                Declare(margin, "var", record, Value(record, 2));
                break;
            case 4 when Known(record, isMutable: true) is { } variable:
                Line(margin, $"{variable} = {Value(record, 2)};");
                break;
            case 5:
                Declare(margin, "let", $"List<{record}>", _random.Next(2) == 0 ? $"[{Value(record, 1)}, {Value(record, 1)}, {Value(record, 1)}]" : $"List<{record}>()");
                break;
            case 6:
                Declare(margin, "let", $"Array<{record}>", _random.Next(3) == 0 ? $"blank<{record}>(3)" : $"Array<{record}>({Pick(["2", "3", "4"])})");
                break;
            case 7 when Known($"List<{record}>") is { } list:
                Line(margin, Pick([$"{list}.append({Value(record, 1)});", $"{list}[{Index()}] = {Value(record, 1)};", $"{list}.reverse();", $"if {list}.contains({Value(record, 1)}) {{ total += 3; }}"]));
                break;
            case 8 when Known($"Array<{record}>") is { } array:
                Line(margin, Pick([$"{array}[{Index()}] = {Value(record, 1)};", $"for i in 0..{array}.length {{ {array}[i] = {Value(record, 1)}; }}", $"{array}.fill({Value(record, 1)});", $"if {array}.contains({Value(record, 1)}) {{ total += 5; }}"]));
                break;
            case 9:
                Line(margin, Pick([$"c.last = {Value("P", 1)};", $"c.put({Value("P", 1)});", $"c.other = {Value("Q", 1)};", $"c.maybe = some<S>({Value("S", 1)});", $"c.wide = {(_random.Next(3) == 0 ? "nil" : $"some<W>({Value("W", 1)})")};"]));
                break;
            case 10:
                var type = Pick(["T", $"({record}, Int)", $"{record}?", "E", $"Cell<{record}>", $"HashMap<{record}, S>", $"Array<({record}, Int)>", "Array<T>", $"Array<{record}?>", "Array<E>"]);
                Declare(margin, type is "T" ? "var" : "let", type, New(type));
                break;
            case 11 when Known("T", isMutable: true) is { } place:
                Line(margin, Pick([$"{place}.p = {Value("P", 1)};", $"{place}.s = {Value("S", 1)};", $"{place}.n += 1;"]));
                break;
            case 12 when _random.Next(2) == 0:
                Line(margin, $"total = (total + {Number(2)}) % 100003;");
                break;
            case 12:
                WriteMapSum(margin, Known("P")!);
                break;
            case 13 when Known($"HashMap<{record}, S>") is { } map:
                Line(margin, $"{map}[{Value(record, 1)}] = {Value("S", 1)};");
                break;
            case 14 when _variables.Find(static variable => variable.Type.StartsWith("Array<", StringComparison.Ordinal) && variable.Type.Length > 8) is { } items:
                Line(margin, $"{items.Name}[{Index()}] = {New(items.Type[6..^1])};");
                break;
            case 15 or 16:
                WriteBlock(margin, level, $"if {Condition(record)}", null);
                break;
            case 17 when Known($"List<{record}>") is { } list:
                var element = new Variable(NextName(), record, false);
                WriteBlock(margin, level, $"for {element.Name} in {(_random.Next(2) == 0 ? list : list + ".copy()")}", element);
                break;
            case 17 when Known($"Array<{record}>") is { } array:
                var item = new Variable(NextName(), record, false);
                WriteBlock(margin, level, $"for {item.Name} in {array}", item);
                break;
            case 18:
                WriteBlock(margin, level, $"for i{level.ToString(CultureInfo.InvariantCulture)} in 0..{Pick(["1", "2", "3"])}", null);
                break;
            case 19:
                WriteFunctionValue(margin, level, record);
                break;
            case 20:
                WriteBlock(margin, level, "try", null);
                Line(margin, $"catch VelaRuntimeException error {{ total += text_size(error.message); }}".Replace("text_size(error.message)", "7", StringComparison.Ordinal));
                break;
            case 21 when Known("E") is { } choice:
                var (one, two, three) = (NextName(), NextName(), NextName());
                Line(margin, $"match {choice} {{ case One({one}) {{ total += {one}.sum(); }} case Two({two}, {three}) {{ total += {two}.sum() + {three}.sum(); }} case Empty {{ total += 1; }} }}");
                break;
            default:
                Line(margin, $"total = (total * 3 + {Value(record, 2)}.sum()) % 100003;");
                break;
        }
    }

    // Keys that the map does not have, sums that overflow and amounts that fail.
    private void WriteMapSum(string margin, string key)
    {
        var amount = Pick(["1", "k", "2147483647", "k * 1000000000", "7 / k", "k - 3"]);
        Line(margin, Pick([
            $"counts[{key}] = counts.get_or({key}, {Pick(["0", "5", "2147483647"])}) + {amount};",
            $"counts[{key}] += {Pick(["1", "k", "2147483647", "7 / k"])};",
            $"counts[{key}] = counts[{key}] + {amount};",
            $"counts[{key}] = {amount};",
            $"sums[k] = sums.get_or(k, 0) + {amount};",
            $"sums[k] = sums.get_or(k, 9223372036854775807L) + Long({amount});",
            $"sums[k] += {Pick(["1", "k", "9223372036854775807L"])};"]));
        Line(margin, $"total = (total * 3 + counts.count + counts.get_or({key}, 11) % 1009 + Int(sums.get_or(k, 5L) % 1009L)) % 100003;");
    }

    private void WriteFunctionValue(string margin, int level, string record)
    {
        var name = NextName();
        var parameter = new Variable(NextName(), record, false);
        var wasValue = _isValue;
        _isValue = true;
        Line(margin, $"let {name} = fn({parameter.Name}: {record}) -> {record} {{");
        var known = _variables.Count;
        _variables.Add(parameter);
        WriteStatements(level + 1, _random.Next(1, 4));
        Line(margin + "    ", $"return {Value(record, 1)};");
        _variables.RemoveRange(known, _variables.Count - known);
        Line(margin, "};");
        _isValue = wasValue;
        Line(margin, $"total = (total + {name}({Value(record, 1)}).sum()) % 100003;");
        if (Known($"List<{record}>") is { } list && _random.Next(2) == 0)
        {
            Line(margin, $"for changed in {list}.map({name}) {{ total = (total * 5 + changed.sum()) % 100003; }}");
        }
    }

    private void WriteBlock(string margin, int level, string header, Variable? variable)
    {
        Line(margin, header + " {");
        var known = _variables.Count;
        if (variable is not null)
        {
            _variables.Add(variable);
        }

        WriteStatements(level + 1, _random.Next(1, 4));
        _variables.RemoveRange(known, _variables.Count - known);
        Line(margin, "}");
    }

    private void Declare(string margin, string keyword, string type, string value)
    {
        var name = NextName();
        Line(margin, $"{keyword} {name}{(_random.Next(3) == 0 ? ": " + type : string.Empty)} = {value};");
        _variables.Add(new Variable(name, type, keyword == "var"));
    }

    private string New(string type) => type switch
    {
        "T" => $"T({Value("P", 1)}, {Value("S", 1)}, k)",
        "E" => Pick(["E.Empty", $"E.One({Value("P", 1)})", $"E.Two({Value("Q", 1)}, {Value("R", 1)})"]),
        ['(', var record, ..] => $"({Value(record.ToString(), 1)}, {Number(1)})",
        [.. var record, '?'] => _random.Next(3) == 0 ? $"none<{record}>()" : $"some<{record}>({Value(record, 1)})",
        ['C', 'e', 'l', 'l', '<', var record, '>'] => $"Cell<{record}>({Value(record.ToString(), 1)})",
        ['A', ..] => $"{type}(3)",
        _ => type + "()"
    };

    /// <summary>Returns an expression that gives a record.</summary>
    private string Value(string record, int depth) => _random.Next(depth > 0 ? 15 : 5) switch
    {
        1 or 2 or 3 when Known(record) is { } variable => variable,
        4 when record == "P" => Pick(["c.last", "p"]),
        4 when record == "Q" => "c.other",
        5 => $"{Value(record, depth - 1)}.more({Number(0)})",
        6 => $"same({Value(record, depth - 1)})",
        7 when Known($"List<{record}>") is { } list => $"{list}[{Index()}]",
        8 when Known($"Array<{record}>") is { } array => $"{array}[{Index()}]",
        9 => $"(if {Condition(record)} {{ {Value(record, depth - 1)} }} else {{ {Value(record, depth - 1)} }})",
        10 when Known($"({record}, Int)") is { } tuple => $"left({tuple})",
        10 when Known($"Array<({record}, Int)>") is { } tuples => $"left({tuples}[{Index()}])",
        11 when Known($"{record}?") is { } maybe => Pick([$"{maybe}.value", $"{maybe}.value_or({Value(record, depth - 1)})"]),
        11 when Known($"Array<{record}?>") is { } maybes => $"{maybes}[{Index()}].value_or({Value(record, depth - 1)})",
        12 when Known($"Cell<{record}>") is { } cell => $"{cell}.value",
        12 when record == "S" => Pick(["c.maybe.value", $"c.maybe.value_or({Value("S", depth - 1)})"]),
        12 when record == "W" => $"c.wide.value_or({Value("W", depth - 1)})",
        13 when record is "P" or "S" && Known("T", isMutable: true) is { } place => $"{place}.{(record == "P" ? "p" : "s")}",
        13 when record == "P" && Known("Array<T>") is { } places => $"{places}[{Index()}].p",
        14 when Known($"List<{record}>") is { } list => $"first({list}, {Value(record, depth - 1)})",
        _ => record switch
        {
            "P" => $"P({Number(0)}, {Number(0)})",
            "Q" => $"Q({Number(0)}, {Pick(["0.0", "1.5", "-2.25"])}, \"{Pick(["", "n", "long"])}\")",
            "R" => $"R({Number(0)}, {Pick(["true", "false"])})",
            "S" => $"S({Number(0)}, {Value("P", depth - 1)})",
            _ => $"W({Number(0)}, 2, {Number(0)}, {Value("P", depth - 1)}, {Value("Q", depth - 1)})"
        }
    };

    private string Number(int depth)
    {
        var record = Pick(Records);
        return _random.Next(depth > 0 ? 8 : 4) switch
        {
            0 => "k",
            1 or 2 => _random.Next(4).ToString(CultureInfo.InvariantCulture),
            3 => Known(record) is { } variable ? $"{variable}.a" : "0",
            4 => $"{Value(record, depth - 1)}.sum()",
            5 => $"{Value("S", depth - 1)}.p.b",
            6 when Known($"List<{record}>") is { } list => $"{list}.count",
            _ => $"{Value("P", depth - 1)}.b"
        };
    }

    private string Condition(string record) => Pick([$"{Value(record, 0)} == {Value(record, 0)}", $"{Value(record, 0)} != {Value(record, 0)}", $"{Number(0)} < {Number(0)}"]);

    private string Index() => Pick(["0", "1", "1", "2", "k % 3"]);

    private string NextName() => "v" + (_identifier++).ToString(CultureInfo.InvariantCulture);

    private string? Known(string type, bool isMutable = false)
    {
        var found = _variables.Where(variable => variable.Type == type && (variable.IsMutable || !isMutable)).ToArray();
        return found.Length == 0 ? null : Pick(found).Name;
    }

    private T Pick<T>(IReadOnlyList<T> values) => values[_random.Next(values.Count)];

    private void Line(string margin, string text) => _text.Append(margin).Append(text).Append('\n');

    private sealed record Variable(string Name, string Type, bool IsMutable);
}
