using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs that divide texts, keep the parts in variables and use them in every place that needs a
/// text: other functions, lists, function values, <c>defer</c> and results. They also create texts from values. Many of them
/// fail in the middle.
/// </summary>
internal sealed class RandomTexts(int seed)
{
    private const int Functions = 30;
    private static readonly string[] Separators = [",", ";", " ", ", ", "ab", "\\n"];
    private static readonly string[] Words = ["", "a", "ab", ",", " ", "12", "-7", "x;y", "\\r\\n", "#"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<Variable> _variables = [];
    private int _identifier;
    private int _loops;
    private bool _isValue;

    private enum Kind
    {
        Text,
        List,
        Number
    }

    public static string Create(int seed) => new RandomTexts(seed).Write();

    private string Write()
    {
        _text.Append("""
            include vela.core.text;

            record Entry { name: Text; size: Int; }

            class Log() {
                var notes: Text = "";
                fn add(value: Text) -> Void { self.notes += "<" + value + ">"; }
            }

            fn size(value: Text) -> Int { return text.length(value); }
            fn same(value: Text) -> Text { return value; }
            fn short(value: Text) -> Text { return if text.length(value) > 80 { text.slice(value, 0, 80) } else { value }; }
            fn joined(values: List<Text>) -> Text { return text.join(values, "/"); }


            """.ReplaceLineEndings("\n"));
        for (var function = 0; function < Functions; function++)
        {
            WriteFunction(function);
        }

        _text.Append("fn main() -> Void {\n    let samples = [\"\", \"a\", \"1,2;3 ab4\", \" lead ,, trail \", \"one\\ntwo\\r\\nthree\\n\", \"12;name;-7\\n5;;x\", \"#ab#ab,ab\", \"\\n\\n\", \"a b c d e f g h i j k l m n o p q r s t u v w x y z\"];\n    for sample in samples {\n");
        for (var function = 0; function < Functions; function++)
        {
            var name = function.ToString(CultureInfo.InvariantCulture);
            _text.Append(CultureInfo.InvariantCulture, $"        try {{ let log = Log(); let result = f{name}(sample, \"b,\" + sample, log); print($\"{name}: {{result}} {{log.notes}}\"); }} catch VelaRuntimeException error {{ print($\"{name}: {{error.message}}\"); }}\n");
        }

        return _text.Append("    }\n}\n").ToString();
    }

    private void WriteFunction(int number)
    {
        _variables.Clear();
        _identifier = 0;
        _loops = 0;
        _variables.Add(new Variable("p", Kind.Text, false));
        _variables.Add(new Variable("q", Kind.Text, false));
        _text.Append(CultureInfo.InvariantCulture, $"fn f{number}(p: Text, q: Text, log: Log) -> Text {{\n    var total = 0;\n    var steps = 0;\n    let out = List<Text>();\n    let builder = text.builder();\n    let entries = List<Entry>();\n");
        WriteStatements(1, _random.Next(4, 10));
        _text.Append("    for entry in entries { builder.append(entry.name); builder.append_int(entry.size); }\n    return $\"{total} \" + text.join(out, \"|\") + \"~\" + builder.to_text();\n}\n\n");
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
        switch (_random.Next(level > 4 ? 13 : 24))
        {
            case 0 or 1 or 2:
                Declare(margin, "let", Kind.Text, Part(2));
                break;
            case 3:
                Declare(margin, "var", Kind.Text, _random.Next(2) == 0 ? Part(2) : $"short({Text(1)})");
                break;
            case 4:
                Declare(margin, "let", Kind.List, Parts());
                break;
            case 5:
                Declare(margin, "let", Kind.Number, Number(2));
                break;
            case 6 or 7 when _variables.Any(static variable => variable is { Kind: Kind.Text, IsMutable: true }):
                Line(margin, $"{Pick(_variables.Where(static variable => variable is { Kind: Kind.Text, IsMutable: true })).Name} {(_random.Next(6) == 0 ? "+=" : "=")} {(_random.Next(3) == 0 ? $"short({Text(1)})" : Part(2))};");
                break;
            case 8:
                Line(margin, $"out.append(short({Text(2)}));");
                break;
            case 9:
                Line(margin, $"builder.{(_random.Next(3) == 0 ? "append_line" : "append")}({Text(2)});");
                break;
            case 10:
                Line(margin, $"entries.append(Entry({Text(1)}, {Number(1)}));");
                break;
            case 11:
                Line(margin, _isValue || _random.Next(3) > 0 ? $"log.add({Text(1)});" : $"defer log.add({Text(1)});");
                break;
            case 6 or 7 or 12:
                Line(margin, $"total = (total + {Number(2)}) % 10007;");
                break;
            case 13 or 14:
                WriteBlock(margin, level, $"if {Condition(2)}", null);
                if (_random.Next(2) == 0)
                {
                    WriteBlock(margin, level, "else", null);
                }

                break;
            case 15 or 16 or 17:
                var part = Name(Kind.Text, isMutable: false);
                WriteBlock(margin, level, $"for {part.Name} in {(_random.Next(3) == 0 && Known(Kind.List) is { } list ? list : Parts())}", part, isLoop: true);
                break;
            case 18:
                WriteBlock(margin, level, $"for {Name(Kind.Number, false).Name} in 0..{_random.Next(1, 4)}", null, isLoop: true);
                break;
            case 19:
                WriteBlock(margin, level, $"while steps < {_random.Next(5, 40)} && {Condition(1)}", null, isLoop: true);
                break;
            case 20:
                WriteFunctionValue(margin, level);
                break;
            case 21:
                WriteBlock(margin, level, "try", null);
                var error = Name(Kind.Text, false).Name + "e";
                Line(margin, $"catch VelaRuntimeException {error} {{ log.add({error}.message); }}");
                break;
            case 22:
                var number = Name(Kind.Number, false);
                WriteBlock(margin, level, $"match text.try_parse_int({Text(1)}) {{ case Some({number.Name})", number);
                Line(margin, $"case None {{ total += {_random.Next(9)}; }} }}");
                break;
            default:
                WriteSwitch(margin, level);
                break;
        }
    }

    private void WriteSwitch(string margin, int level)
    {
        Line(margin, $"switch {Text(1)} {{");
        foreach (var word in Words.OrderBy(_ => _random.Next()).Take(2))
        {
            WriteBlock(margin + "    ", level + 1, $"case \"{word}\"", null);
        }

        WriteBlock(margin + "    ", level + 1, "default", null);
        Line(margin, "}");
    }

    private void WriteFunctionValue(string margin, int level)
    {
        var name = "work" + (_identifier++).ToString(CultureInfo.InvariantCulture);
        var parameter = Name(Kind.Text, false);
        var (wasValue, loops) = (_isValue, _loops);
        var known = _variables.Count;

        // A function value cannot change the variables around it, except the ones that it declares.
        var outside = _variables.ToArray();
        for (var index = 0; index < known; index++)
        {
            _variables[index] = _variables[index] with { IsMutable = false };
        }

        _variables.Add(parameter);
        (_isValue, _loops) = (true, 0);
        Line(margin, $"let {name} = fn({parameter.Name}: Text) -> Text {{");
        WriteStatements(level + 1, _random.Next(1, 4));
        Line(margin + "    ", $"return {Text(2)};");
        Line(margin, "};");
        (_isValue, _loops) = (wasValue, loops);
        _variables.Clear();
        _variables.AddRange(outside);
        Line(margin, $"out.append({name}({Text(1)}));");
    }

    private void WriteBlock(string margin, int level, string header, Variable? variable, bool isLoop = false)
    {
        Line(margin, header + " {");
        var known = _variables.Count;
        if (variable is not null)
        {
            _variables.Add(variable);
        }

        if (isLoop)
        {
            _loops++;
            Line(margin + "    ", "steps += 1;");
            Line(margin + "    ", "if steps > 60 { break; }");
        }

        WriteStatements(level + 1, _random.Next(1, 5));
        if (_random.Next(8) == 0)
        {
            var isReturn = _loops == 0 || _random.Next(3) == 0;
            Line(margin + "    ", isReturn ? $"if {Condition(1)} {{ return {Text(1)}; }}" : $"if {Condition(1)} {{ {(_random.Next(2) == 0 ? "break" : "continue")}; }}");
        }

        if (isLoop)
        {
            _loops--;
        }

        _variables.RemoveRange(known, _variables.Count - known);
        Line(margin, "}");
    }

    private void Declare(string margin, string keyword, Kind kind, string value)
    {
        var variable = Name(kind, keyword == "var");
        var type = _random.Next(5) > 0 ? string.Empty : kind switch { Kind.Text => ": Text", Kind.List => ": List<Text>", _ => ": Int" };
        Line(margin, $"{keyword} {variable.Name}{type} = {value};");
        _variables.Add(variable);
    }

    /// <summary>Chooses a name, often one that a block before this one has used.</summary>
    private Variable Name(Kind kind, bool isMutable)
    {
        var name = kind switch { Kind.Text => "t", Kind.List => "l", _ => "n" } + _random.Next(6).ToString(CultureInfo.InvariantCulture);
        return new Variable(_random.Next(3) == 0 && _variables.All(variable => variable.Name != name) ? name : name[..1] + (10 + _identifier++).ToString(CultureInfo.InvariantCulture), kind, isMutable);
    }

    private string Text(int depth) => _random.Next(depth > 0 ? 14 : 5) switch
    {
        0 => $"\"{Pick(Words)}\"",
        1 or 2 or 3 or 4 => Known(Kind.Text) ?? "p",
        5 or 6 or 7 => Part(depth),
        8 => $"{Text(depth - 1)} + {Text(depth - 1)}",
        9 => $"(if {Condition(depth - 1)} {{ {Text(depth - 1)} }} else {{ {Text(depth - 1)} }})",
        10 => $"text.{Pick(["to_upper_invariant", "same", "size"])}({Text(depth - 1)})".Replace("text.same", "same", StringComparison.Ordinal).Replace("text.size(", "same(", StringComparison.Ordinal),
        11 => Known(Kind.List) is { } list ? $"{(_random.Next(2) == 0 ? "joined(" : "text.join(")}{list}{(_text[^1] == '\0' ? "" : ")")}".Replace("text.join(" + list + ")", $"text.join({list}, \"-\")", StringComparison.Ordinal) : "q",
        12 => Interpolated(),
        _ => $"text.replace({Text(depth - 1)}, \"a\", {Text(depth - 1)})"
    };

    /// <summary>Returns a text with values, which can have nothing between them.</summary>
    private string Interpolated()
    {
        var text = new StringBuilder("$\"");
        for (var count = _random.Next(1, 5); count > 0; count--)
        {
            text.Append(Pick(["", "", "", ":", ", ", "<", "{{", "\\n"]));
            text.Append('{').Append(_random.Next(8) switch
            {
                0 => $"{Number(0)} < {Number(0)}",
                1 => $"{(_random.Next(2) == 0 ? "Long" : "Double")}({Number(0)})",
                2 => $"text.try_parse_int({Text(0)})",
                3 or 4 or 5 => Number(0),
                _ => Known(Kind.Text) ?? "p"
            }).Append('}');
        }

        return text.Append(Pick(["", "", ".", "}}"])).Append('"').ToString();
    }

    /// <summary>Returns an expression that gives a part of a text.</summary>
    private string Part(int depth)
    {
        var source = depth > 1 && _random.Next(3) == 0 ? Part(depth - 1) : _random.Next(5) == 0 ? Text(0) : Known(Kind.Text) ?? "q";
        return _random.Next(9) switch
        {
            0 or 1 => $"text.trim({source})",
            2 => $"text.trim_start({source})",
            3 => $"text.trim_end({source})",
            4 => $"text.slice({source}, {_random.Next(-1, 3)}, {_random.Next(0, 3)})",
            5 => $"text.slice({source}, 0, text.length({source}) / 2)",
            6 or 7 when Known(Kind.List) is { } list => $"{list}[{(_random.Next(3) == 0 ? Number(0) : _random.Next(3).ToString(CultureInfo.InvariantCulture))}]",
            8 => $"text.split({source}, \"{Pick(Separators)}\")[{_random.Next(2)}]",
            _ => $"(text.trim({source}))"
        };
    }

    private string Parts() => _random.Next(4) == 0
        ? $"text.lines({Text(1)})"
        : $"text.split({Text(1)}, {(_random.Next(12) == 0 ? Text(0) : $"\"{Pick(Separators)}\"")})";

    private string Number(int depth) => _random.Next(depth > 0 ? 11 : 4) switch
    {
        0 => _random.Next(4).ToString(CultureInfo.InvariantCulture),
        1 => Known(Kind.Number) ?? "total",
        2 => $"text.length({Text(0)})",
        3 => Known(Kind.List) is { } list ? $"{list}.count" : "steps",
        4 => $"text.length({Text(depth - 1)})",
        5 => $"text.try_parse_int({Text(depth - 1)}).value_or({_random.Next(9)})",
        6 => $"text.index_of({Text(depth - 1)}, {Text(depth - 1)}).value_or(-1)",
        7 => $"text.last_index_of({Text(depth - 1)}, {Text(depth - 1)}).value_or(-2)",
        8 => $"text.code_at({Text(depth - 1)}, {_random.Next(3)})",
        9 => $"size({Text(depth - 1)})",
        _ => $"text.split({Text(depth - 1)}, \"{Pick(Separators)}\").count"
    };

    private string Condition(int depth) => _random.Next(depth > 0 ? 8 : 4) switch
    {
        0 => $"{Text(0)} == {Text(0)}",
        1 => $"text.contains({Text(0)}, {Text(0)})",
        2 => $"{Number(0)} < {Number(0)}",
        3 => $"text.starts_with({Text(0)}, {Text(0)})",
        4 => $"{Text(depth - 1)} != {Text(depth - 1)}",
        5 => $"text.ends_with({Text(depth - 1)}, {Text(depth - 1)})",
        6 => $"({Condition(depth - 1)} {(_random.Next(2) == 0 ? "&&" : "||")} {Condition(depth - 1)})",
        _ => Known(Kind.List) is { } list ? $"!{list}.is_empty" : $"!({Condition(depth - 1)})"
    };

    private string? Known(Kind kind)
    {
        var found = _variables.Where(variable => variable.Kind == kind).ToArray();
        return found.Length == 0 ? null : _random.Next(2) == 0 ? found[^1].Name : Pick(found).Name;
    }

    private T Pick<T>(IEnumerable<T> values)
    {
        var all = values.ToArray();
        return all[_random.Next(all.Length)];
    }

    private void Line(string margin, string text) => _text.Append(margin).Append(text).Append('\n');

    private sealed record Variable(string Name, Kind Kind, bool IsMutable);
}
