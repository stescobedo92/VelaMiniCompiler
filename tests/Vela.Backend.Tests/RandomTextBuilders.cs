using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs that create text builders in every block and leave the blocks in every way: with a result, with
/// <c>break</c>, with <c>continue</c>, with a failure or at the end. The functions call each other while they have a text builder.
/// </summary>
internal sealed class RandomTextBuilders(int seed)
{
    private const int Functions = 24;

    // A function only calls the ones of the level before, so the programs end soon.
    private const int Level = 8;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private readonly List<string> _builders = [];
    private int _function;
    private int _identifier;
    private int _outer;
    private bool _isInLambda;

    public static string Create(int seed) => new RandomTextBuilders(seed).Write();

    private string Write()
    {
        _text.Append("include vela.core.text;\nfn fail(value: Text, i: Int) -> Text { return $\"{value}{12 / i}\"; }\nfn short(value: Text) -> Text { return if text.length(value) > 40 { text.slice(value, 0, 40) } else { value }; }\nfn add(line: TextBuilder, value: Text) -> Void { line.append(value); }\n");
        for (_function = 0; _function < Functions; _function++)
        {
            _identifier = 0;
            _builders.Clear();
            _text.Append(CultureInfo.InvariantCulture, $"fn f{_function}(n: Int, p: Text) -> Text {{ var steps = 0; let out = List<Text>();\n");
            _ = WriteStatements(0, _random.Next(3, 9), isInLoop: false, returns: true);
            _text.Append("}\n");
        }

        _text.Append("fn main() -> Void { for n in -1..5 {\n");
        for (var function = 0; function < Functions; function++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"try {{ print(\"{function} \" + f{function}(n, \"p\")); }} catch VelaRuntimeException error {{ print($\"{function} {{error.message}}\"); }}\n");
        }

        return _text.Append("} }\n").ToString();
    }

    /// <returns>Whether nothing can come after the statements.</returns>
    private bool WriteStatements(int level, int count, bool isInLoop, bool returns)
    {
        var (around, visible) = (_outer, _builders.Count);
        var isOpen = true;
        for (var index = 0; index < count && isOpen; index++)
        {
            _outer = visible;
            isOpen = !WriteStatement(level, isInLoop, isLast: index == count - 1 && level > 0);
        }

        if (returns && isOpen)
        {
            _text.Append(_random.Next(5) == 0 ? Value() + ";\n" : "return " + Result() + ";\n");
        }

        _builders.RemoveRange(visible, _builders.Count - visible);
        _outer = around;
        return !isOpen;
    }

    /// <returns>Whether nothing can come after the statement.</returns>
    private bool WriteStatement(int level, bool isInLoop, bool isLast)
    {
        var choice = _random.Next(level > 3 ? 12 : 27);
        switch (choice)
        {
            case < 3:
                // The name of a variable of a block around hides it.
                var name = _outer > 0 && _random.Next(5) == 0 ? _builders[_random.Next(_outer)] : "b" + (_identifier++).ToString(CultureInfo.InvariantCulture);
                if (_builders.LastIndexOf(name) >= _outer)
                {
                    return false;
                }

                _text.Append(CultureInfo.InvariantCulture, $"{(_random.Next(2) == 0 ? "let" : "var")} {name} = text.builder(); {name}.append(\"{_identifier}\");\n");
                _builders.Add(name);
                return false;
            case < 7 when _builders.Count > 0:
                _text.Append(CultureInfo.InvariantCulture, $"{Builder()}.append({(_random.Next(8) == 0 ? "text.repeat(p, 900 * n + 900)" : $"short({Value()})")});\n");
                return false;
            case 7 when _builders.Count > 0:
                _text.Append(CultureInfo.InvariantCulture, $"steps += {Builder()}.length; {Builder()}.append_int(steps);\n");
                return false;
            case 8 when _builders.Count > 0 && _random.Next(3) == 0:
                _text.Append(CultureInfo.InvariantCulture, $"add({Builder()}, short({Value()}));\n");
                return false;
            case 9 when isLast && isInLoop:
                _text.Append(_random.Next(2) == 0 ? "break;\n" : "continue;\n");
                return true;
            case 10 when isLast && _random.Next(2) == 0:
                _text.Append(CultureInfo.InvariantCulture, $"return {Result()};\n");
                return true;
            case < 12:
                _text.Append(CultureInfo.InvariantCulture, $"out.append({Value()});\n");
                return false;
            case < 15:
                _text.Append(CultureInfo.InvariantCulture, $"if (n + steps) % {_random.Next(2, 5)} == 0 {{\n");
                var isClosed = WriteStatements(level + 1, _random.Next(1, 4), isInLoop, returns: false);
                if (_random.Next(2) == 0)
                {
                    _text.Append("} else {\n");
                    isClosed &= WriteStatements(level + 1, _random.Next(1, 4), isInLoop, returns: false);
                }
                else
                {
                    isClosed = false;
                }

                _text.Append("}\n");
                return isClosed;
            case < 18:
                var loop = "i" + (_identifier++).ToString(CultureInfo.InvariantCulture);
                _text.Append(CultureInfo.InvariantCulture, $"for {loop} in 0..{(_random.Next(3) == 0 ? "n" : "3")} {{\nsteps += 1; if steps > 30 {{ return {Result()}; }}\n");
                _ = WriteStatements(level + 1, _random.Next(1, 5), isInLoop: true, returns: false);
                _text.Append("}\n");
                return false;
            case < 21:
                _text.Append("try {\n");
                isClosed = WriteStatements(level + 1, _random.Next(1, 4), isInLoop, returns: false);
                if (!isClosed && _random.Next(2) == 0)
                {
                    // After the failure of a result, the handler and the rest of the function still have the text builders.
                    isClosed = _random.Next(2) == 0;
                    var failure = $"fail({Value()}, n - {_random.Next(3)})";
                    _text.Append(isClosed ? $"return {failure};\n" : $"out.append({failure});\n");
                }

                var hasHandler = _random.Next(4) > 0;
                if (hasHandler)
                {
                    _text.Append("} catch VelaRuntimeException error {\nout.append(error.message);\n");
                    isClosed &= WriteStatements(level + 1, _random.Next(1, 3), isInLoop, returns: false);
                }

                if (!hasHandler || _random.Next(3) == 0)
                {
                    _text.Append(CultureInfo.InvariantCulture, $"}} finally {{\nout.append({Value()});\n");
                }

                _text.Append("}\n");
                return isClosed;
            case < 23:
                _text.Append(CultureInfo.InvariantCulture, $"for l{_identifier++} in text.lines({Value()}) {{\nsteps += 1; if steps > 30 {{ return {Result()}; }}\n");
                _ = WriteStatements(level + 1, _random.Next(1, 4), isInLoop: true, returns: false);
                _text.Append("}\n");
                return false;
            case 23:
                _text.Append(CultureInfo.InvariantCulture, $"if {(_random.Next(2) == 0 ? "n > 1 || " : string.Empty)}{Value()} == \"p\" {{\n");
                _ = WriteStatements(level + 1, _random.Next(1, 4), isInLoop, returns: false);
                _text.Append("}\n");
                return false;
            case < 26:
                _text.Append("match n {\n");
                isClosed = true;
                foreach (var pattern in new[] { "case 1", "case 2", "default" })
                {
                    _text.Append(CultureInfo.InvariantCulture, $"{pattern} {{\n");
                    isClosed &= WriteStatements(level + 1, _random.Next(1, 4), isInLoop, returns: false);
                    _text.Append("}\n");
                }

                _text.Append("}\n");
                return isClosed;
            default:
                if (_isInLambda)
                {
                    return false;
                }

                var work = "w" + (_identifier++).ToString(CultureInfo.InvariantCulture);
                var around = _random.Next(3) == 0 ? [] : _builders.ToArray();
                _isInLambda = true;
                _builders.RemoveRange(0, around.Length);
                _text.Append(CultureInfo.InvariantCulture, $"let {work} = fn(p: Text) -> Text {{\nvar steps = text.length(p) % 7;\n");
                _ = WriteStatements(level + 1, _random.Next(1, 4), isInLoop: false, returns: true);
                _builders.InsertRange(0, around);
                _isInLambda = false;
                _text.Append(CultureInfo.InvariantCulture, $"}};\nout.append({work}({Value()}));\n");
                return false;
        }
    }

    private string Builder() => _builders[_random.Next(_builders.Count)];

    private string Value() => _random.Next(8) switch
    {
        < 4 when _builders.Count > 0 => Builder() + ".to_text()",
        4 when _function >= Level => $"short(f{(_function / Level * Level) - 1 - _random.Next(Level)}(n - 1, p))",
        5 when _builders.Count > 0 => $"text.trim({Builder()}.to_text())",
        6 => _random.Next(3) == 0 ? $"(if n > 1 {{ {Value()} }} else {{ {Value()} }})" : "$\"<{n}{steps}>\"",
        _ => "p"
    };

    private string Result() => _random.Next(9) switch
    {
        0 => "text.join(out, \"|\")",
        1 => $"fail({Value()}, n)",
        2 => $"{Value()} + {Value()}",
        3 => _builders.Count > 0 ? $"$\"{{{Builder()}.to_text()}}{{n}}\"" : "$\"{p}{n}\"",
        4 => $"if n > 1 {{ {Value()} }} else {{ {Value()} }}",
        _ => Value()
    };
}
