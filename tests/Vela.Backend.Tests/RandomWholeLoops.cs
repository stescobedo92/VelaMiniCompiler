using System.Globalization;
using System.Text;

namespace Vela.Backend.Tests;

/// <summary>
/// Writes valid Vela programs with the loops over whole numbers that the compiler does several steps at a time: the ones that
/// follow a table, as a checksum does, and the ones that add the results of an expression or of a function value. Many tables
/// are not the one of a checksum, and many numbers make an operation fail in the middle.
/// </summary>
internal sealed class RandomWholeLoops(int seed)
{
    private const int Functions = 36;

    private readonly Random _random = new(seed);
    private readonly StringBuilder _text = new();

    public static string Create(int seed) => new RandomWholeLoops(seed).Write();

    private string Write()
    {
        _text.Append("""
            fn table_of(polynomial: UInt, count: Int, change: Int) -> Array<UInt> {
                let table = Array<UInt>(count);
                for i in 0..count {
                    var c = UInt(i);
                    for _k in 0..8 { if (c & 1U) != 0U { c = (c >> 1) ^ polynomial; } else { c = c >> 1; } }
                    table[i] = c;
                }
                if change >= 0 { table[change] = table[change] ^ 77U; }
                return table;
            }

            fn longs_of(table: Array<UInt>, high: Long, add: Long) -> Array<Long> {
                let result = Array<Long>(table.length);
                for i in 0..table.length { result[i] = Long(table[i]) * high + add; }
                return result;
            }

            fn ints_of(table: Array<UInt>, add: Int) -> Array<Int> {
                let result = Array<Int>(table.length);
                for i in 0..table.length { result[i] = Int(table[i] >> 1) + add; }
                return result;
            }

            fn ints(count: Int, seed: Int, most: Int, less: Int, place: Int, special: Int) -> Array<Int> {
                let result = Array<Int>(count);
                for i in 0..count { result[i] = Int((Long(i) * 7919L + Long(seed) * 104729L) % Long(most)) - less; }
                if place < count { result[place] = special; }
                return result;
            }

            fn longs(count: Int, seed: Int, most: Long, less: Int, place: Int, special: Long) -> Array<Long> {
                let result = Array<Long>(count);
                for i in 0..count { result[i] = (Long(i) * 7919L + Long(seed) * 104729L) % most - Long(less); }
                if place < count { result[place] = special; }
                return result;
            }

            fn list_of(values: Array<Int>) -> List<Int> {
                let result = List<Int>();
                for value in values { result.append(value); }
                return result;
            }

            fn longs_list(values: Array<Long>) -> List<Long> {
                let result = List<Long>();
                for value in values { result.append(value); }
                return result;
            }

            fn uints_of(values: Array<Int>) -> Array<UInt> {
                let result = Array<UInt>(values.length);
                for i in 0..values.length { result[i] = UInt(values[i] & 2147483647); }
                return result;
            }


            """);
        for (var index = 0; index < Functions; index++)
        {
            if (index % 3 == 0)
            {
                WriteTableLoop(index);
            }
            else
            {
                WriteSum(index);
            }
        }

        Line(0, "fn main() -> Void {");
        for (var index = 0; index < Functions; index++)
        {
            Line(1, $"calls{index}();");
        }

        Line(0, "}");
        return _text.ToString();
    }

    /// <summary>Writes a loop that follows a table, or almost.</summary>
    private void WriteTableLoop(int index)
    {
        var state = Pick(["UInt", "UInt", "Long", "Int"]);
        var item = state == "UInt" ? Pick(["UInt", "Int"]) : state == "Long" ? Pick(["Long", "Int"]) : "Int";
        var isList = item != "UInt" && _random.Next(2) == 0;
        var collection = isList ? "List" : "Array";
        var suffix = state == "UInt" ? "U" : state == "Long" ? "L" : string.Empty;
        var isElement = _random.Next(3) == 0;
        Line(0, $"fn f{index}(table: Array<{state}>, data: {collection}<{item}>, from: Int, to: Int, start: {state}, mask: {state}, moved: Int) -> {state} {{");
        Line(1, "var c = start;");
        Line(1, isElement ? "for value in data {" : $"for i in from..{Pick(["to", "to", "to", "=to"])} {{");
        var read = isElement ? "value" : Pick(["data[i]", "data[i]", "data[i]", "data[i + 1]", "data[to - i]"]);
        var number = item == state ? read : $"{state}({read})";
        if (_random.Next(4) == 0)
        {
            Line(2, $"let next = {number};");
            number = "next";
        }

        var mixed = Either("c", _random.Next(12) == 0 ? $"({number} + 1{suffix})" : number, "^");
        var place = $"({mixed}) & {Pick(["255" + suffix, "255" + suffix, "255" + suffix, "mask", "127" + suffix])}";
        if (state != "Int" || _random.Next(2) == 0)
        {
            place = $"Int({place})";
        }

        if (_random.Next(4) == 0)
        {
            Line(2, $"let place = {place};");
            place = "place";
        }

        Line(2, $"c = {Either($"(c >> {Pick(["8", "8", "8", "8", "moved", "7"])})", $"table[{place}]", Pick(["^", "^", "^", "^", "^", "^", "^", "|"]))};");
        Line(1, "}");
        Line(1, "return c;");
        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        for (var call = 0; call < 6; call++)
        {
            var count = Pick(["12", "16", "40", "200", "300", call == 0 ? "9000" : "77", call == 0 ? "8192" : "78", call == 0 ? "20011" : "19"]);
            var length = int.Parse(count, CultureInfo.InvariantCulture);
            var entries = $"table_of({Pick(["3988292384U", "2197175160U", "1U"])}, {Pick(["256", "256", "256", "256", "255", "300"])}, {Pick(["-1", "-1", "-1", "0", "77", "255"])})";
            var table = state switch
            {
                "UInt" => entries,
                "Long" => $"longs_of({entries}, {Pick(["1L", "2147483648L"])}, {Pick(["0L", "0L", "0L", "-5L"])})",
                _ => $"ints_of({entries}, {Pick(["0", "0", "0", "-5"])})"
            };
            var special = Pick(["3", "255", "256", "-1", "-2147483648", "2147483647"]);
            var values = item == "Long"
                ? $"longs({count}, {_random.Next(50)}, {Pick(["256L", "900000000000L"])}, 0, {_random.Next(length * 3)}, {special}L)"
                : $"ints({count}, {_random.Next(50)}, {Pick(["256", "256", "2000000000"])}, 0, {_random.Next(length * 3)}, {special})";
            values = item == "UInt" ? $"uints_of({values})" : isList ? (item == "Long" ? $"longs_list({values})" : $"list_of({values})") : values;
            var from = _random.Next(4) == 0 ? _random.Next(-1, 9) : 0;
            var to = length - (_random.Next(3) == 0 ? _random.Next(-1, 9) : 0);
            Attempt($"print(f{index}({table}, {values}, {from}, {to}, {Pick(["0", "1", "305419896", "2147483647", state == "UInt" ? "9" : "-1"])}{suffix}, {Pick(["255", "255", "255", "254"])}{suffix}, {Pick(["8", "8", "8", "9"])}));");
        }

        Line(0, "}");
    }

    /// <summary>Writes a loop that adds whole numbers.</summary>
    private void WriteSum(int index)
    {
        var item = Pick(["Int", "Long"]);
        var total = item == "Long" ? "Long" : Pick(["Int", "Int", "Long"]);
        var collection = Pick(["Array", "List"]);
        var kind = _random.Next(3);
        var isElement = _random.Next(2) == 0;
        var read = isElement ? "value" : Pick(["values[i]", "values[i]", "values[i]", "values[i + 1]"]);
        var work = kind == 0 ? $", work: Fn<({item}), {total}>" : string.Empty;
        Line(0, $"fn f{index}(values: {collection}<{item}>, start: {total}, m: Int, w: Long, from: Int, to: Int{work}) -> {total} {{");
        Line(1, "var total = start;");
        Line(1, isElement ? "for value in values {" : "for i in from..to {");
        var added = kind == 0 ? $"work({read})" : Value(item, total, read, 3);
        Line(2, Pick([$"total += {added};", $"total += {added};", $"total = total + {added};", $"total = {added} + total;", $"total -= {added};"]));
        if (_random.Next(12) == 0)
        {
            Line(2, "if total == start { print(total); }");
        }

        Line(1, "}");
        Line(1, "return total;");
        Line(0, "}");
        Line(0, $"fn calls{index}() -> Void {{");
        Line(1, $"let m = {Pick(["3", "17", "-9", "2147483647"])};");
        Line(1, $"let w = {Pick(["12L", "-5L", "4000000000L", "9000000000000000000L"])};");
        for (var call = 0; call < 6; call++)
        {
            var length = _random.Next(3) == 0 ? _random.Next(70) : _random.Next(64, 400);
            var special = item == "Long"
                ? Pick(["5", "-1", "2147483648", "4294967296", "9223372036854775807", "-9223372036854775807"])
                : Pick(["5", "-1", "46341", "2147483647", "-2147483648", "65536"]);
            var most = Pick(["100", "1000", "30000", "2000000000", item == "Long" ? "4000000000000000000" : "2147483647"]);
            var less = Pick(["0", "0", "50", "1000", "1000000000"]);
            var values = item == "Long"
                ? $"longs({length}, {_random.Next(50)}, {most}L, {less}, {_random.Next(length * 2 + 1)}, {special}L)"
                : $"ints({length}, {_random.Next(50)}, {most}, {less}, {_random.Next(length * 2 + 1)}, {special})";
            values = collection == "List" ? (item == "Long" ? $"longs_list({values})" : $"list_of({values})") : values;
            var start = total == "Long" ? Pick(["0L", "7L", "9223372036854775000L", "-9223372036854775000L", "4611686018427387000L"]) : Pick(["0", "-7", "2147480000", "-2147483648", "1073741000", "-1073741000"]);
            var from = _random.Next(4) == 0 ? _random.Next(-1, 9) : 0;
            var to = length - (_random.Next(3) == 0 ? _random.Next(-1, 9) : 0);
            var function = kind == 0 ? $", fn(x: {item}) -> {total} {{ return {Value(item, total, "x", 3)}; }}" : string.Empty;
            Attempt($"print(f{index}({values}, {start}, m, w, {from}, {to}{function}));");
        }

        Line(0, "}");
    }

    /// <summary>Returns an expression with the type of a sum.</summary>
    /// <param name="read">What reads the element.</param>
    private string Value(string item, string total, string read, int depth)
    {
        if (item == total)
        {
            return Operation(read, total, depth);
        }

        // An Int that a Long adds can be converted at any point.
        return _random.Next(2) == 0 ? $"Long({Operation(read, "Int", depth)})" : Operation($"Long({read})", "Long", depth);
    }

    private string Operation(string read, string type, int depth)
    {
        var suffix = type == "Long" ? "L" : string.Empty;
        if (depth == 0 || _random.Next(5) == 0)
        {
            // The least Int is not a Long, also when it is written with an L.
            return _random.Next(5) switch
            {
                0 => Pick([$"1{suffix}", $"2{suffix}", $"7{suffix}", $"10{suffix}", $"255{suffix}", $"1000003{suffix}", type == "Long" ? "Long(-2147483648)" : "-2147483648"]),
                1 => type == "Long" ? "w" : "m",
                _ => read
            };
        }

        var left = Operation(read, type, depth - 1);
        return _random.Next(13) switch
        {
            0 or 1 or 2 => $"({left} + {Operation(read, type, depth - 1)})",
            3 or 4 => $"({left} - {Operation(read, type, depth - 1)})",
            5 => $"({left} * {Operation(read, type, depth - 1)})",
            6 => $"({left} * {Pick(["2", "3", "-5", "100"])}{suffix})",
            7 or 8 => $"({left} % {Pick(["1", "2", "3", "7", "64", "1000", "2147483647", "-7", "m0"]).Replace("m0", "9", StringComparison.Ordinal)}{suffix})",
            9 => $"({left} / {Pick(["1", "2", "3", "7", "64", "1000", "2147483647", "0"])}{suffix})",
            10 => $"({left} & {Pick(["15", "255", "1023", "-2"])}{suffix})",
            11 => $"({left} {Pick(["|", "^"])} {Pick(["15", "255", "1023"])}{suffix})",
            _ => $"(-{left})"
        };
    }

    private string Either(string left, string right, string operation) => _random.Next(2) == 0 ? $"{left} {operation} {right}" : $"{right} {operation} {left}";

    private void Attempt(string statement) => Line(1, $"try {{ {statement} }} catch VelaRuntimeException error {{ print(error.message); }}");

    private string Pick(string[] options) => options[_random.Next(options.Length)];

    private void Line(int depth, string text) => _text.Append(' ', depth * 4).Append(text).Append('\n');
}
