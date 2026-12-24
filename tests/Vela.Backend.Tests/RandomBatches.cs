using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with loops that change the real numbers of objects. Many of them reach infinity after some
/// iterations, and some lists have the same object twice.
/// </summary>
internal sealed class RandomBatches(int seed)
{
    private const int Functions = 40;

    private static readonly string[] Fields = ["x", "y", "z", "u", "v", "w"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();
    private int _identifier;

    public static string Create(int seed) => new RandomBatches(seed).Write();

    private string Write()
    {
        var types = Fields.Select((field, index) => $"    {(index == 5 ? string.Empty : "var ")}{field}: Double = s * {Number()} + {Number()};\n{(index == 2 && _random.Next(3) == 0 ? "    var k: Long = 3L;\n" : string.Empty)}");
        _text.Append(CultureInfo.InvariantCulture, $$"""
            include vela.core.math as math;
            class Item(s: Double) {
            {{string.Concat(types)}}
                var n: Int = 3;
                var other: Option<Item> = nil;
            }
            class Fixed(s: Double) { var x: Double = s; var y: Double = s + 1.0; }
            fn square(value: Double) -> Double { return value * value; }
            fn items(count: Int, scale: Double, repeated: Bool) -> List<Item> {
                let result = List<Item>();
                for i in 0..count { result.append(Item(Double(i) * scale)); }
                if repeated && count > 2 { result.append(result[1]); result.append(result[0]); }
                return result;
            }
            fn show(items: List<Item>) -> Void {
                for item in items { print($"{item.x} {item.y} {item.z} {item.u} {item.v}"); }
            }

            """);
        for (var index = 0; index < Functions; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"fn f{index}(a: List<Item>, b: List<Fixed>, m: Array<Double>, n: Int, steps: {Pick(["Int", "Int", "Long"])}, h: Double) -> Void {{\n");
            _text.Append(CultureInfo.InvariantCulture, $"    for s in {Pick(["0", "0", "0", "-3", "1"])}..steps {{\n");
            Block("        ", 0, [], ["h"], ["n"]);
            _text.Append("    }\n}\n");
        }

        _text.Append("fn main() -> Void {\n    let b = List<Fixed>();\n    for i in 0..6 { b.append(Fixed(Double(i) * 0.5)); }\n    let m = Array<Double>(5);\n    for i in 0..5 { m[i] = Double(i) - 1.5; }\n    var failures = 0;\n");
        for (var index = 0; index < Functions; index++)
        {
            for (var call = 0; call < 3; call++)
            {
                var count = _random.Next(0, 7);
                _text.Append(CultureInfo.InvariantCulture, $$"""
                        if true {
                            let a = items({{count}}, {{Number()}}, {{Pick(["true", "false"])}});
                            try { f{{index}}(a, b, m, {{count + Math.Max(0, _random.Next(-4, 2))}}, {{Pick(["40", "33", "200", "31", "129", "64"])}}, {{Number()}}); } catch VelaRuntimeException error { failures += 1; print(error.message); }
                            show(a);
                        }

                    """);
            }
        }

        _text.Append("    print(failures);\n}\n");
        return _text.ToString();
    }

    private void Block(string margin, int depth, List<string> objects, List<string> numbers, List<string> integers)
    {
        objects = [.. objects];
        numbers = [.. numbers];
        integers = [.. integers];
        var count = _random.Next(2, 6);
        for (var index = 0; index < count; index++)
        {
            Statement(margin, depth, objects, numbers, integers);
        }

        if (depth == 0)
        {
            Loop(margin, depth, objects, numbers, integers);
        }
    }

    private void Statement(string margin, int depth, List<string> objects, List<string> numbers, List<string> integers)
    {
        switch (_random.Next(12))
        {
            case 0 or 1 when depth < 3:
                Loop(margin, depth, objects, numbers, integers);
                break;
            case 2:
                Fetch(margin, objects, integers);
                break;
            case 3 or 4 or 5 when objects.Count > 0:
                Distances(margin, objects, numbers);
                break;
            case 6:
                var number = Name("d");
                _text.Append(CultureInfo.InvariantCulture, $"{margin}let {number} = {Value(objects, numbers, 2)};\n");
                numbers.Add(number);
                break;
            case 7 when integers.Count > 0:
                var converted = Name("c");
                _text.Append(CultureInfo.InvariantCulture, $"{margin}let {converted} = Double({Pick(integers)});\n");
                numbers.Add(converted);
                break;
            case 8 when objects.Count > 0:
                _text.Append(CultureInfo.InvariantCulture, $"{margin}{Pick(objects)}.{Pick(Fields[..5])} = {Value(objects, numbers, 2)};\n");
                break;
            default:
                if (objects.Count == 0)
                {
                    Fetch(margin, objects, integers);
                }

                Changes(margin, objects, numbers);
                break;
        }
    }

    private void Loop(string margin, int depth, List<string> objects, List<string> numbers, List<string> integers)
    {
        if (_random.Next(3) == 0)
        {
            var item = Name("p");
            _text.Append(CultureInfo.InvariantCulture, $"{margin}for {item} in a {{\n");
            Block(margin + "    ", depth + 1, [.. objects, item], numbers, integers);
        }
        else
        {
            var index = Name("i");
            var start = integers.Count > 1 && _random.Next(2) == 0 ? integers[^1] + " + 1" : "0";
            _text.Append(CultureInfo.InvariantCulture, $"{margin}for {index} in {start}..{Pick(["n", "n", "a.count", "3"])} {{\n");
            Block(margin + "    ", depth + 1, objects, numbers, [.. integers, index]);
        }

        _text.Append(margin).Append("}\n");
    }

    private void Fetch(string margin, List<string> objects, List<string> integers)
    {
        var item = Name("q");
        _text.Append(CultureInfo.InvariantCulture, $"{margin}let {item} = a[{(integers.Count > 1 ? integers[^1] : Pick(["0", "1", "0", "n"]))}];\n");
        objects.Add(item);
    }

    // The same operations for fields that follow each other.
    private void Distances(string margin, List<string> objects, List<string> numbers)
    {
        var (one, two, operation, suffix) = (Pick(objects), Pick(objects), Pick(["-", "-", "+", "*"]), _identifier++);
        var factor = _random.Next(3) == 0 ? " * " + Pick(numbers) : string.Empty;
        foreach (var field in Fields.Skip(_random.Next(2)).Take(3))
        {
            _text.Append(CultureInfo.InvariantCulture, $"{margin}let d{field}{suffix} = {one}.{field} {operation} {two}.{field}{factor};\n");
        }

        if (_random.Next(3) > 0)
        {
            _text.Append(CultureInfo.InvariantCulture, $"{margin}let r{suffix} = dy{suffix} * dy{suffix} + dz{suffix} * dz{suffix} + {Number()};\n");
            _text.Append(CultureInfo.InvariantCulture, $"{margin}let g{suffix} = {Number()} / ({Pick(["", "math.sqrt", "math.abs", "square"])}(r{suffix}){Pick(["", " * r" + suffix])});\n");
            numbers.Add("r" + suffix);
            numbers.Add("g" + suffix);
        }

        if (_random.Next(4) > 0)
        {
            var target = Pick(objects);
            var (assignment, last) = (Pick(["+=", "-=", "+=", "-=", "*=", "/=", "="]), Pick(numbers));
            foreach (var (field, distance) in new[] { ("u", "y"), ("v", "z") })
            {
                _text.Append(CultureInfo.InvariantCulture, $"{margin}{target}.{field} {assignment} d{distance}{suffix} * {two}.w * {last};\n");
            }
        }

        numbers.Add("dy" + suffix);
        numbers.Add("dz" + suffix);
    }

    private void Changes(string margin, List<string> objects, List<string> numbers)
    {
        var (target, source, assignment, factor) = (Pick(objects), Pick(objects), Pick(["+=", "-=", "*=", "/=", "="]), Pick(numbers));
        var (first, from) = (_random.Next(0, 4), _random.Next(0, 4));
        for (var index = 0; index < 2; index++)
        {
            _text.Append(CultureInfo.InvariantCulture, $"{margin}{target}.{Fields[first + index]} {assignment} {factor} * {(_random.Next(8) == 0 ? "-" : string.Empty)}{source}.{Fields[from + index]};\n");
        }
    }

    private string Value(List<string> objects, List<string> numbers, int depth)
    {
        if (depth > 0 && _random.Next(4) > 0)
        {
            return _random.Next(8) switch
            {
                0 => $"math.sqrt({Value(objects, numbers, depth - 1)})",
                1 => $"math.min({Value(objects, numbers, depth - 1)}, {Value(objects, numbers, 0)})",
                2 => $"square({Value(objects, numbers, depth - 1)})",
                _ => $"({Value(objects, numbers, depth - 1)} {Pick(["+", "-", "*", "/"])} {Value(objects, numbers, depth - 1)})"
            };
        }

        return _random.Next(7) switch
        {
            0 => Number(),
            1 => $"m[{_random.Next(0, 5)}]",
            2 => $"b[{_random.Next(0, 6)}].{Pick(["x", "y"])}",
            3 or 4 when objects.Count > 0 => $"{Pick(objects)}.{Pick(Fields)}",
            _ => Pick(numbers)
        };
    }

    private string Number() => Pick(["1.0", "0.5", "0.001", "0.0", "2.0", "1.5", "-1.0", "0.25", "1.01", "-0.75", "1.0e150", "1.0e-200", "1.0e307", "3.0"]);

    private string Name(string prefix) => prefix + (_identifier++).ToString(CultureInfo.InvariantCulture);

    private string Pick(IReadOnlyList<string> values) => values[_random.Next(values.Count)];
}
