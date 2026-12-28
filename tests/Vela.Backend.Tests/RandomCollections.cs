using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with the collections that generated code does not keep as objects: lists inside a list, and
/// lists and arrays that each iteration of a loop creates again. Some of them are used in a way that needs the object, many
/// indexes are wrong, and some loops change the list that they read.
/// </summary>
internal sealed class RandomCollections(int seed)
{
    private const int Functions = 24;
    private const int MaximumDepth = 4;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();

    // What the statement that is being written can use.
    private readonly List<string> _numbers = [];
    private readonly List<string> _rows = [];
    private readonly List<string> _lists = [];
    private readonly List<string> _arrays = [];
    private int _names;
    private int _statements;
    private bool _escapes;

    public static string Create(int seed) => new RandomCollections(seed).Write();

    private string Write()
    {
        _text.Append("""
            fn add_all(values: List<Int>) -> Int {
                var total = 0;
                for value in values { total = (total * 3 + value) % 100003; }
                return total;
            }

            fn add_rows(lists: List<List<Int>>) -> Int {
                var total = lists.count;
                for row in lists { total = (total * 7 + add_all(row)) % 100003; }
                return total;
            }

            fn last_of(values: Array<Int>) -> Int { return values[values.length - 1]; }


            """);
        for (var index = 0; index < Functions; index++)
        {
            WriteFunction(index);
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"for n in [0, 1, 3, 8] {{ try {{ f{index}(n); }} catch VelaRuntimeException error {{ print(error.message); }} }}");
        }

        Line(0, "}");
        return _text.ToString();
    }

    private void WriteFunction(int index)
    {
        _numbers.Clear();
        _rows.Clear();
        _lists.Clear();
        _arrays.Clear();
        _names = 0;
        _statements = 0;

        // Most functions have to keep their lists for themselves, or nothing would test the other way to have them.
        _escapes = _random.Next(5) == 0;
        Line(0, $"fn f{index}(n: Int) -> Void {{");
        Line(1, "var total = n;");
        Line(1, $"let lists = List<List<Int>>({Pick([string.Empty, string.Empty, "n", "2", "n - 1"])});");
        if (_escapes)
        {
            Line(1, "var kept = List<Int>();");
        }

        _numbers.AddRange(["n", "total"]);
        Line(1, $"for i in 0..n + {_random.Next(4)} {{ lists.append({NewList("i")}); }}");
        Line(1, "for i in 0..lists.count * 2 { lists[i * 5 % lists.count].append(i * 7 % 11); }");
        WriteBlock(1, 5 + _random.Next(5));
        Line(1, "print($\"{total} {lists.count}\");");
        Line(1, "for row in lists { for value in row { total = (total * 3 + value) % 100003; } total += row.count; }");
        Line(1, "print(total);");
        Line(0, "}");
        Line(0, string.Empty);
    }

    private void WriteBlock(int depth, int count)
    {
        var (numbers, rows, lists, arrays) = (_numbers.Count, _rows.Count, _lists.Count, _arrays.Count);
        for (var index = 0; index < count; index++)
        {
            WriteStatement(depth);
        }

        _numbers.RemoveRange(numbers, _numbers.Count - numbers);
        _rows.RemoveRange(rows, _rows.Count - rows);
        _lists.RemoveRange(lists, _lists.Count - lists);
        _arrays.RemoveRange(arrays, _arrays.Count - arrays);
    }

    private void WriteStatement(int depth)
    {
        if (++_statements > 60)
        {
            return;
        }

        var canNest = depth < MaximumDepth;
        switch (_random.Next(canNest ? 22 : 13))
        {
            case 0 or 1:
                Line(depth, $"if lists.count < 40 {{ lists.append({NewList(Number())}); }}");
                break;
            case 2 or 3 or 4:
                Line(depth, $"{Row()}.append({Number()});");
                break;
            case 5:
                Line(depth, $"{Row()}.{Pick(["clear()", "append(1)"])};");
                break;
            case 6:
                Line(depth, $"match {Row()}.pop() {{ case Some(value) {{ total += value; }} case None {{ total -= 1; }} }}");
                break;
            case 7:
                Line(depth, $"total = (total + {Pick([$"{Row()}.count", $"lists.count * {_random.Next(9)}", Number()])}) % 100003;");
                break;
            case 8:
                var copied = NewName("copied");
                Line(depth, $"let {copied} = {Row()}.copy();");
                Line(depth, $"{copied}.append({Number()});");
                Line(depth, $"total += {copied}.count;");
                _lists.Add(copied);
                break;
            case 9:
                Line(depth, Pick(["print(total);", $"if {Row()}.is_empty {{ total += 5; }}", $"lists.reserve({Pick(["4", "50", Number() + " % 60"])});"]));
                break;
            case 10:
                WriteList(depth);
                break;
            case 11:
                WriteArray(depth);
                break;
            case 12:
                if (_escapes)
                {
                    WriteEscape(depth);
                }

                break;
            case 13 or 14:
                var element = NewName("e");
                Line(depth, $"for {element} in {Row()} {{");
                _numbers.Add(element);
                Line(depth + 1, $"total = (total * 3 + {element}) % 100003;");
                WriteBlock(depth + 1, _random.Next(3));
                _ = _numbers.Remove(element);
                Line(depth, "}");
                break;
            case 15 or 16:
                var row = NewName("row");
                if (_random.Next(2) == 0)
                {
                    Line(depth, $"for {row} in lists {{");
                }
                else
                {
                    Line(depth, "if n >= 0 {");
                    Line(depth + 1, $"let {row} = lists[{Index()}];");
                }

                _rows.Add(row);
                WriteBlock(depth + 1, 1 + _random.Next(4));
                _ = _rows.Remove(row);
                Line(depth, "}");
                break;
            case 17:
                Line(depth, $"if {Number()} % {2 + _random.Next(3)} == {_random.Next(2)} {{");
                WriteBlock(depth + 1, 1 + _random.Next(3));
                Line(depth, "} else {");
                WriteBlock(depth + 1, _random.Next(3));
                Line(depth, "}");
                break;
            case 18:
                Line(depth, "try {");
                WriteBlock(depth + 1, 1 + _random.Next(3));
                Line(depth, "} catch VelaRuntimeException error { print(error.message); }");
                break;
            default:
                var loop = NewName("i");
                Line(depth, $"for {loop} in 0..{2 + _random.Next(4)} {{");
                _numbers.Add(loop);
                WriteBlock(depth + 1, 1 + _random.Next(4));
                _ = _numbers.Remove(loop);
                Line(depth, "}");
                break;
        }
    }

    private void WriteList(int depth)
    {
        var name = NewName("list");
        var isEmpty = _random.Next(3) != 0;
        Line(depth, $"var {name} = {(isEmpty ? $"List<Int>({Pick([string.Empty, "4", "total % 9", Number()])})" : $"List<Int>({_random.Next(20)})")};");
        Line(depth, $"for i in 0..{_random.Next(7)} {{ {name}.append(i * {Number()} % 13); }}");
        _lists.Add(name);
        Line(depth, Pick([$"total += {name}.count;", $"{name}.sort();", $"for value in {name} {{ total = (total + value * 5) % 100003; }}",
            $"if {name}.count > 2 {{ total += {name}[2] * 3; {name}[1] = total % 7; }}", $"{name}.clear();", $"print({name}.count);"]));
    }

    private void WriteArray(int depth)
    {
        var name = NewName("array");
        Line(depth, $"let {name} = Array<Int>({Pick(["5", "5", "9", "n", "total % 6", "lists.count"])});");
        Line(depth, $"for i in 0..{name}.length {{ {name}[i] += i * 3 + {name}[(i * 7 + 1) % {name}.length]; }}");
        _arrays.Add(name);
        Line(depth, Pick([$"for value in {name} {{ total = (total * 5 + value) % 100003; }}", $"{name}[{Number()}] = 4;", $"total += {name}.length;"]));
    }

    /// <summary>Writes a statement that needs the object of a collection.</summary>
    private void WriteEscape(int depth)
    {
        var options = new List<string>
        {
            $"total += add_all(lists[{Index()}]);", "total += add_rows(lists);", $"total += lists[{Index()}][0];", $"lists[{Index()}][0] = {Number()};",
            $"lists[{Index()}] = List<Int>();", $"lists[{Index()}] = [1, 2];", $"kept = lists[{Index()}];", $"lists.append(lists[{Index()}]);", "total += (fn() -> Int { return lists.count; })();",
            "match lists.pop() { case Some(value) { total += value.count; } case None { total += 1; } }", "kept.append(3); total += kept.count;", "lists.append(kept);",
        };
        if (_rows.Count > 0)
        {
            options.AddRange([$"kept = {Pick(_rows)};", $"total += add_all({Pick(_rows)});", $"total += {Pick(_rows)}[0];", $"lists.append({Pick(_rows)});"]);
        }

        if (_lists.Count > 0)
        {
            options.AddRange([$"kept = {Pick(_lists)};", $"total += add_all({Pick(_lists)});", $"lists.append({Pick(_lists)});", $"let work{_names} = {Pick(_lists)}; work{_names++}.append(8);"]);
        }

        if (_arrays.Count > 0)
        {
            options.AddRange([$"total += last_of({Pick(_arrays)});", $"let work{_names} = {Pick(_arrays)}; work{_names++}[0] = 8;"]);
        }

        Line(depth, Pick(options));
    }

    private string NewList(string number) => Pick(["List<Int>()", "List<Int>()", "List<Int>()", $"List<Int>({_random.Next(5)})", $"[{number}, 2, 3]", "[1]"]);

    private string Row() => _rows.Count > 0 && _random.Next(3) != 0 ? Pick(_rows) : $"lists[{Index()}]";

    // An index that can be negative or too large is rare, because the function ends there.
    private string Index() => _random.Next(12) == 0 ? Number() : _random.Next(3) == 0 ? "0" : $"((({Number()}) % lists.count) + lists.count) % lists.count";

    private string Number() => _random.Next(4) == 0 ? _random.Next(12).ToString(System.Globalization.CultureInfo.InvariantCulture) : Pick(_numbers);

    private string NewName(string prefix) => $"{prefix}{_names++}";

    private string Pick(List<string> options) => options[_random.Next(options.Count)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(text).Append('\n');
}
