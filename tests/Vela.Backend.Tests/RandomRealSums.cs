using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with loops that add real numbers, some of them with the results of methods. Many of them reach
/// infinity, divide by zero or read an element that does not exist after some iterations. Other loops change an object between
/// the calls to its methods.
/// </summary>
internal sealed class RandomRealSums(int seed)
{
    private const int Functions = 60;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private int _identifier;

    public static string Create(int seed) => new RandomRealSums(seed).Write();

    private string Write()
    {
        _text.Append("include vela.core.math as math;\ninterface Shape { fn area(k: Double) -> Double; fn edge(k: Double, j: Double) -> Double; }\n");
        foreach (var name in new[] { "One", "Two", "Three" })
        {
            // Only sometimes does every class compute the edge without changing the object.
            var changes = seed % 2 == 0 && name == "Two" ? "self.a = self.a * 1.01; " : string.Empty;
            _text.Append(CultureInfo.InvariantCulture, $$"""
                class {{name}}(size: Double) implements Shape {
                    var a: Double = size;
                    b: Double = size * {{Number()}};
                    m: List<Double> = [size, 1.0, {{Number()}}];
                    fn area(k: Double) -> Double { return {{Value(["self.a", "self.b", "size", "k", "self.m[1]", "self.m[2]"], 3)}}; }
                    fn edge(k: Double, j: Double) -> Double { {{changes}}return {{Value(["self.a", "self.b", "k", "j", "self.m[0]"], 2)}}; }
                }

                """);
        }

        _text.Append("""
            fn square(value: Double) -> Double { return value * value; }
            fn shapes(count: Int, scale: Double) -> List<Shape> {
                let result = List<Shape>();
                for i in 0..count {
                    let size = Double(i % 11) * scale;
                    if i % 3 == 0 { result.append(One(size)); } else if i % 3 == 1 { result.append(Two(size)); } else { result.append(Three(size)); }
                }
                return result;
            }
            fn numbers(count: Int, scale: Double) -> List<Double> { let result = List<Double>(); for i in 0..count { result.append(Double(i % 13 - 3) * scale); } return result; }

            """);
        for (var index = 0; index < Functions; index++)
        {
            Function(index);
        }

        _text.Append("fn main() -> Void {\n");
        for (var index = 0; index < Functions; index++)
        {
            for (var call = 0; call < 4; call++)
            {
                _text.Append(CultureInfo.InvariantCulture, $"    f{index}(shapes({Size()}, {Number()}), numbers({Size()}, {Number()}), One({Number()}), {Number()});\n");
            }
        }

        _text.Append("}\n");
        return _text.ToString();
    }

    private void Function(int index)
    {
        _text.Append(CultureInfo.InvariantCulture, $"fn f{index}(shapes: List<Shape>, numbers: List<Double>, o: One, k: Double) -> Void {{\n    var s = {Number()};\n    var t = {Number()};\n    var u = {Number()};\n    try {{\n");
        var loops = _random.Next(1, 3);
        for (var loop = 0; loop < loops; loop++)
        {
            if (_random.Next(3) == 0)
            {
                ChangingLoop();
                continue;
            }

            var isShape = _random.Next(2) == 0;
            var item = Name(isShape ? "p" : "x");
            _text.Append(CultureInfo.InvariantCulture, $"        for {item} in {(isShape ? "shapes" : "numbers")} {{\n");
            List<string> values = isShape ? ["k", $"{item}.area(k)", $"{item}.area(k)", $"{item}.edge(k, 2.0)", $"{item}.area({Number()})"] : ["k", item, item, item, "numbers[20]", "shapes[1].area(k)", "o.area(k)"];
            var statements = _random.Next(1, 4);
            for (var statement = 0; statement < statements; statement++)
            {
                if (_random.Next(3) == 0)
                {
                    var name = Name("d");
                    _text.Append(CultureInfo.InvariantCulture, $"            let {name} = {Value(values, 2)};\n");
                    values.Add(name);
                    values.Add(name);
                }
                else
                {
                    var target = Pick(["s", "t", "u"]);
                    var value = Value([.. values, "s", "t", "u"], _random.Next(3));
                    _text.Append(CultureInfo.InvariantCulture, $"            {target} {Pick(["+=", "+=", "+=", "-=", "=", "*="])} {value};\n");
                }
            }

            _text.Append("        }\n");
        }

        _text.Append("    } catch VelaRuntimeException error { print(error.message); }\n    print($\"{s} {t} {u} {o.a}\");\n    var a = 0.0;\n    for p in shapes { try { a = p.area(1.0); print(a); } catch VelaRuntimeException error { print(error.message); break; } }\n}\n");
    }

    /// <summary>Writes a loop with calls to the methods of an object and changes to the object between them.</summary>
    private void ChangingLoop()
    {
        var (index, inner) = (Name("i"), Name("w"));
        List<string> values = ["k", "s", "t", "o.a", "o.area(k)", "o.edge(k, 0.5)", $"Double({index})"];
        _text.Append(CultureInfo.InvariantCulture, $"        for {index} in 0..{Size()} {{\n            var {inner} = {Number()};\n");
        var statements = _random.Next(2, 5);
        for (var statement = 0; statement < statements; statement++)
        {
            var count = Name("n");
            var text = _random.Next(4) switch
            {
                0 => $"o.a = {Value(values, 2)};",
                1 => $"var {count} = 0; while {count} < 9 && {inner} < {Value(values, 1)} {{ {inner} = {inner} * 2.0 + {Value(values, 1)}; {count} += 1; }}",
                _ => $"{Pick(["s", "t", inner])} {Pick(["+=", "-=", "="])} {Value([.. values, inner], 2)};"
            };
            _text.Append(CultureInfo.InvariantCulture, $"            {text}\n");
        }

        _text.Append("        }\n");
    }

    private string Value(List<string> values, int depth) => depth == 0 || _random.Next(5) == 0
        ? _random.Next(6) == 0 ? Number() : Pick(values)
        : _random.Next(10) switch
        {
            0 => $"math.sqrt({Value(values, depth - 1)})",
            1 => $"math.min({Value(values, depth - 1)}, {Value(values, depth - 1)})",
            2 => $"math.abs({Value(values, depth - 1)})",
            3 => $"square({Value(values, 0)})",
            _ => $"({Value(values, depth - 1)} {Pick(["+", "-", "*", "*", "/", "%"])} {Value(values, depth - 1)})"
        };

    private string Size() => Pick(["0", "2", "11", "12", "13", "24", "40", "300", "600"]);

    private string Number() => Pick(["1.0", "0.5", "0.001", "0.0", "2.0", "1.5", "-1.0", "0.25", "1.01", "-0.75", "1.0e150", "1.0e-200", "1.0e305", "3.0"]);

    private string Name(string prefix) => prefix + (_identifier++).ToString(CultureInfo.InvariantCulture);

    private string Pick(List<string> values) => values[_random.Next(values.Count)];
}
