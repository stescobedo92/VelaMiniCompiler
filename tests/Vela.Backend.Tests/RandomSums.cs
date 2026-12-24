using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with sums in loops. Many start next to the limit of their type, so that some overflow and
/// others end one number before it.
/// </summary>
internal sealed class RandomSums(int seed)
{
    private const int Functions = 60;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private int _identifier;

    public static string Create(int seed) => new RandomSums(seed).Write();

    private string Write()
    {
        _text.Append("""
            fn ints(count: Int) -> List<Int> {
                let result = List<Int>();
                for i in 0..count { result.append(i * 7919 % 23 - 9); }
                return result;
            }
            fn longs(count: Int) -> Array<Long> {
                let result = Array<Long>(count);
                for i in 0..count { result[i] = Long(i * 31 % 17 - 5); }
                return result;
            }
            fn apply(values: Array<Long>, start: Long, work: Fn<(Long), Long>) -> Long {
                var total = 0L;
                for value in values { total += work(value); }
                var other = start;
                for value in values { other -= work(value); }
                return total + other % 1000L;
            }

            """);
        for (var index = 0; index < Functions; index++)
        {
            var type = _random.Next(2) == 0 ? "Int" : "Long";
            _text.Append(CultureInfo.InvariantCulture, $"fn f{index}(a: List<Int>, b: Array<Long>, n: Int) -> Void {{\n    var s = {Start(type)};\n    var t = {Start(type)};\n");
            var loops = _random.Next(1, 4);
            for (var loop = 0; loop < loops; loop++)
            {
                Loop(type, "    ", 0);
                if (_random.Next(4) == 0)
                {
                    _text.Append(CultureInfo.InvariantCulture, $"    s = {Start(type)};\n");
                }
            }

            _text.Append("    print($\"{s} {t}\");\n    print(s + t % 5);\n}\n");
        }

        _text.Append("fn main() -> Void {\n    for n in 0..5 {\n        let a = ints(n * 3);\n        let b = longs(n * 2);\n");
        for (var index = 0; index < Functions; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"        try {{ f{index}(a, b, n); }} catch VelaRuntimeException error {{ print(error.message); }}\n");
        }

        for (var index = 0; index < 12; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"        let k{index} = Long(n) * {Pick(["1L", "2147483647L", "900000000000000L"])};\n");
            _text.Append(CultureInfo.InvariantCulture, $"        try {{ print(apply(b, {Start("Long")}, fn(x: Long) -> Long {{ {Body(index)} }})); }} catch VelaRuntimeException error {{ print(error.message); }}\n");
        }

        return _text.Append("    }\n}\n").ToString();
    }

    private void Loop(string type, string margin, int depth)
    {
        var name = "x" + (_identifier++).ToString(CultureInfo.InvariantCulture);
        var number = $"{name}";
        var end = "}\n";
        switch (_random.Next(7))
        {
            case 0:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}for {name} in a {{\n");
                break;
            case 1:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}for {name} in b {{\n");
                number = type == "Int" ? $"Int({name})" : name;
                break;
            case 2:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}for {name} in {Pick(["0..n", "0..3", "1..=4", "0..9 step 2", "7..0 step -3", "n..n * 2", "0..a.count"])} {{\n");
                break;
            case 3:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}for {name} in 0..n {{\n{margin}    if {name} == 3 {{ {Pick(["break", "continue"])}; }}\n");
                break;
            case 4 when type == "Int":
                // The loop often has no iterations, and then the variable keeps a value that its body never sees.
                _text.Append(CultureInfo.InvariantCulture, $"{margin}if s > -20 {{ for {name} in s..{Pick(["5", "9", "n"])} {{\n");
                end = "} }\n";
                break;
            case 5:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}for {name}l in Long(n) - 2L..Long(n) {{\n{margin}    let {name} = Int({name}l);\n");
                break;
            default:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}var {name} = 0;\n{margin}while {name} < n {{\n{margin}    {name} += 1;\n");
                break;
        }

        var inside = margin + "    ";
        var statements = _random.Next(1, 3);
        for (var index = 0; index < statements; index++)
        {
            if (depth < 2 && _random.Next(3) == 0)
            {
                Loop(type, inside, depth + 1);
            }
            else
            {
                var total = Pick(["s", "s", "t"]);
                var change = Change(type, number);
                var sum = _random.Next(4) == 0 ? $"{total} = {total} {Pick(["+", "-"])} {change};" : $"{total} {Pick(["+=", "+=", "-="])} {change};";
                _text.Append(inside).Append(_random.Next(5) == 0 ? $"if {name} > 1 {{ {sum} }}" : sum).Append('\n');
            }
        }

        _text.Append(margin).Append(end);
    }

    private string Change(string type, string number) => type == "Int"
        ? _random.Next(7) switch { 0 => "1", 1 => "3", 2 => number, 3 => $"({number} % 4)", 4 => $"({number} & 7)", 5 => "n", _ => $"{number} * 2" }
        : _random.Next(7) switch { 0 => "1L", 1 => "2147483647L", 2 => $"Long({number})", 3 => $"Long({number}) % 4L", 4 => "Long(n)", 5 => $"Long({number}) * 1000000007L", _ => $"Long({number} % 5)" };

    private string Start(string type) => type == "Int"
        ? Pick(["0", "0", "5", "-3", "2147483647", "2147483640", "2147483600", "-2147483640", "n", "2147483647 - n * 3"])
        : Pick(["0L", "0L", "-7L", "9223372036854775807L", "9223372036854775800L", "4611686018427387904L", "4611686014132420609L", "-9223372036854775800L", "-4611686018427387904L", "9223372028264841217L", "Long(n)"]);

    private string Body(int index) => Pick([
        $"return x % 7L + k{index};", "return x % 7L;", "return x * 1000L;", "if x > 3L { return 2147483647L; } return -2147483648L;",
        "if x > 3L { return 4611686018427387904L; } return 1L;", $"return k{index};", "let y = x % 9L; return y * y - 4L;", "return 9223372036854775807L / (x * x + 1L);"]);

    private string Pick(string[] options) => options[_random.Next(options.Length)];
}
