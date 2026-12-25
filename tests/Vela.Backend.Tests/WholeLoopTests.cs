using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Loops over whole numbers that do several steps at a time: the ones that follow a table and the ones that add.</summary>
public sealed class WholeLoopTests
{
    private const string Tables = """
        fn table_of(count: Int) -> Array<UInt> {
            let table = Array<UInt>(count);
            for i in 0..count {
                var c = UInt(i);
                for _k in 0..8 { if (c & 1U) != 0U { c = (c >> 1) ^ 3988292384U; } else { c = c >> 1; } }
                table[i] = c;
            }
            return table;
        }
        fn data_of(count: Int) -> Array<UInt> {
            let data = Array<UInt>(count);
            for i in 0..count { data[i] = UInt((i * 31 + 7) % 256); }
            return data;
        }
        fn list_of(count: Int, place: Int, special: Int) -> List<Int> {
            let list = List<Int>();
            for i in 0..count { if i == place { list.append(special); } else { list.append((i * 31 + 7) % 256); } }
            return list;
        }

        """;

    [Fact]
    public void AChecksumIsTheOneOfItsStandard()
    {
        const string Source = Tables + """
            fn crc(table: Array<UInt>, data: List<Int>) -> UInt {
                var crc = 4294967295U;
                for value in data { crc = (crc >> 8) ^ table[Int((crc ^ UInt(value)) & 255U)]; }
                return crc ^ 4294967295U;
            }
            fn main() -> Void {
                let data = List<Int>();
                for _i in 0..2 { for digit in 49..58 { data.append(digit); } }
                print(crc(table_of(256), data));
                for _i in 0..998 { for digit in 49..58 { data.append(digit); } }
                print(crc(table_of(256), data));
            }
            """;
        Assert.Contains("VelaTables.TryFollow", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);

        // The CRC-32 of "123456789" twice, and a thousand times.
        Assert.Equal($"{Crc32(2)}\n{Crc32(1000)}\n", GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n"));
    }

    private static uint Crc32(int times)
    {
        var crc = uint.MaxValue;
        foreach (var value in Enumerable.Repeat("123456789", times).SelectMany(static digits => digits))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    [Theory]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i]) & 255U)];", true)]
    [InlineData("crc = table[Int(255U & (data[i] ^ crc))] ^ (crc >> 8);", true)]
    [InlineData("let place = Int((crc ^ data[i]) & 255U); crc = (crc >> 8) ^ table[place];", true)]
    [InlineData("let next = data[i]; let mixed = crc ^ next; let rest = crc >> 8; crc = rest ^ table[Int(mixed & mask)];", true)]
    [InlineData("crc = (crc >> moved) ^ table[Int((crc ^ data[i]) & mask)];", true)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i + 1]) & 255U)];", true)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ UInt(list[i])) & 255U)];", true)]
    [InlineData("crc = (crc >> 8) ^ table[Int(crc & 255U)] ^ data[i];", false)]
    [InlineData("crc = (crc >> 7) ^ table[Int((crc ^ data[i]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i]) & 127U)];", false)]
    [InlineData("crc = (crc >> 8) | table[Int((crc ^ data[i]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i]) & 255U)]; data[i] = 1U;", false)]
    [InlineData("let next = data[i]; let _other = data[i + 9]; crc = (crc >> 8) ^ table[Int((crc ^ next) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[list[i]]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((data[i] ^ data[i]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[to - 1 - i]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i / 2]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i * 2]) & 255U)];", false)]
    [InlineData("crc = (crc >> 8) ^ table[Int((crc ^ data[i + Int(crc & 1U)]) & 255U)];", false)]
    public void ALoopThatFollowsATableDoesNotTestEachIndex(string statements, bool expected)
    {
        var source = Tables + $$"""
            fn work(table: Array<UInt>, data: Array<UInt>, list: List<Int>, from: Int, to: Int, mask: UInt, moved: Int) -> UInt {
                var crc = 4294967295U;
                for i in from..to { {{statements}} }
                return crc;
            }
            fn attempt(entries: Int, count: Int, special: Int, from: Int, to: Int, mask: UInt, moved: Int) -> Void {
                try { print(work(table_of(entries), data_of(count), list_of(count, 20, special), from, to, mask, moved)); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                for count in [0, 15, 16, 17, 40, 8200, 8209] {
                    attempt(256, count, 5, 0, count, 255U, 8);
                    attempt(256, count, 5, 0, count - 1, 255U, 8);
                }
                attempt(256, 40, -1, 0, 40, 255U, 8);
                attempt(256, 40, 5, -1, 40, 255U, 8);
                attempt(256, 40, 5, 0, 41, 255U, 8);
                attempt(256, 40, 5, 30, 20, 255U, 8);
                attempt(255, 40, 5, 0, 40, 255U, 8);
                attempt(300, 9000, 5, 0, 9000, 255U, 8);
                attempt(256, 40, 5, 0, 40, 254U, 8);
                attempt(256, 40, 5, 0, 40, 255U, 9);
                attempt(256, 40, 5, 0, 40, 4095U, 8);
                attempt(256, 40, 5, 0, 40, 255U, 40);
            }
            """;
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaTables.TryFollow", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("i", true)]
    [InlineData("i + state", false)]
    [InlineData("state + i", false)]
    [InlineData("i + state - state", false)]
    public void AnElementThatDependsOnTheStepsBeforeIsNotReadFirst(string index, bool expected)
    {
        var source = $$"""
            fn work(table: Array<Int>, data: Array<Int>, count: Int) -> Int {
                var state = 1;
                for i in 0..count { state = (state >> 8) ^ table[(state ^ data[{{index}}]) & 255]; }
                return state;
            }
            fn main() -> Void {
                let table = Array<Int>(256);
                let data = Array<Int>(120);
                for i in 0..256 { table[i] = i * 7 % 16; }
                for i in 0..120 { data[i] = i * i % 251; }
                for count in 0..121 { try { print(work(table, data, count)); } catch VelaRuntimeException error { print(error.message); } }
            }
            """;
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaTables.TryFollow", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    private static string Sum(string statement, string type, string loop, string values) => $$"""
        fn work(values: {{values}}<{{type}}>, start: {{type}}, m: {{type}}, from: Int, to: Int) -> {{type}} {
            var total = start;
            {{loop}} { {{statement}}; }
            return total;
        }
        fn attempt(count: Int, most: Long, place: Int, special: Long, start: {{type}}, m: {{type}}, from: Int, to: Int) -> Void {
            let values = {{(values == "Array" ? $"Array<{type}>(count)" : $"List<{type}>()")}};
            for i in 0..count {
                var next = Long(i) * 7919L % most;
                if i == place { next = special; }
                {{(values == "Array" ? "values[i] = " + type + "(next);" : "values.append(" + type + "(next));")}}
            }
            try { print(work(values, start, m, from, to)); } catch VelaRuntimeException error { print(error.message); }
        }
        fn main() -> Void {
            for count in [0, 1, 63, 64, 65, 127, 128, 200] { attempt(count, 1000L, 999, 0L, {{type}}(5), {{type}}(12), 0, count); }
            for special in [-1L, 255L, 256L, 65536L, 1000003L, 2147483647L, -2147483648L] {
                for place in [0, 63, 64, 130, 199] { attempt(200, 100L, place, special, {{type}}(0), {{type}}(3), 0, 200); }
            }
            attempt(200, 2147483647L, 999, 0L, {{type}}(0), {{type}}(1), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(-8), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(2147483000), {{type}}(1), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(-2147483648L), {{type}}(1), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(-2147483648L), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(2147483647), 0, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(1), 5, 201);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(1), -1, 200);
            attempt(200, 1000L, 999, 0L, {{type}}(0), {{type}}(1), 90, 80);
            {{(type == "Long" ? """
            for special in [2147483648L, 4294967296L, 9223372036854775807L, -9223372036854775807L] { attempt(200, 100L, 70, special, 0L, 3L, 0, 200); }
            attempt(200, 1000L, 999, 0L, 9223372036854775000L, 1L, 0, 200);
            attempt(200, 1000L, 999, 0L, -9223372036854775000L, 1L, 0, 200);
            attempt(200, 1000L, 999, 0L, 0L, 9000000000000000000L, 0, 200);
            attempt(200, 1000L, 999, 0L, 0L, 4294967298L, 0, 200);
            """ : string.Empty)}}
        }
        """;

    [Theory]
    [InlineData("total += values[i]", true)]
    [InlineData("total = total + values[i] * 3", true)]
    [InlineData("total += values[i] % 7 + 12", true)]
    [InlineData("total = values[i] % 7 + total", false)]
    [InlineData("total += (values[i] / 3 ^ 5) & 1023", true)]
    [InlineData("total += values[i] * values[i]", true)]
    [InlineData("total += values[i] - 50", true)]
    [InlineData("total += -values[i] | 1", false)]
    [InlineData("total += 1000 / values[i]", false)]
    [InlineData("total += values[i] % m", false)]
    [InlineData("total += ((values[i] + m) & m) % 7", false)]
    [InlineData("total -= values[i]", false)]
    [InlineData("total += values[i] + total", false)]
    [InlineData("total += values[i] + i", false)]
    [InlineData("total *= values[i]", false)]
    [InlineData("total += values[i] << 2", false)]
    public void ASumDoesTwoNumbersAtATime(string statement, bool expected)
    {
        foreach (var type in new[] { "Int", "Long" })
        {
            foreach (var values in new[] { "Array", "List" })
            {
                // An Int literal does not mix with a Long in the operations with bits.
                var typed = type == "Long" ? System.Text.RegularExpressions.Regex.Replace(statement, @"\b\d+\b", static number => number.Value + "L") : statement;
                typed = typed.Replace("<< 2L", "<< 2", StringComparison.Ordinal).Replace("+ i", type == "Long" ? "+ Long(i)" : "+ i", StringComparison.Ordinal);
                var source = Sum(typed, type, "for i in from..to", values);
                Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaWholes.Add(", StringComparison.Ordinal));
                _ = GeneratedProgram.RunBothWays(source);
                if (!typed.Contains("(i)", StringComparison.Ordinal) && !typed.Contains("+ i", StringComparison.Ordinal))
                {
                    source = Sum(typed.Replace("values[i]", "value", StringComparison.Ordinal), type, "for value in values", values);
                    Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("VelaWholes.Add(", StringComparison.Ordinal));
                    _ = GeneratedProgram.RunBothWays(source);
                }
            }
        }
    }

    [Theory]
    [InlineData("values[i] * values[i]")]
    [InlineData("(values[i] - 2147483647L) * (values[i] * 2L - 1L)")]
    [InlineData("values[i] * 4294967295L * 2L")]
    public void ASumThatGoesAroundTheLimitsOfALongFails(string added)
    {
        // Four of these results are almost 2^64, which looks like a small number when nobody notices the overflow.
        var source = $$"""
            fn work(values: Array<Long>) -> Long {
                var total = 0L;
                for i in 0..values.length { total += {{added}}; }
                return total;
            }
            fn attempt(count: Int, special: Long) -> Void {
                let values = Array<Long>(128);
                for i in 0..count { values[i * 9 % 128] = special; }
                try { print(work(values)); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                for count in 0..20 { for special in [2147483647L, 1073741824L, 65535L, 32768L, 1L] { attempt(count, special); } }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("x % 7L + add", true)]
    [InlineData("(x * 3L - add) / 1L", false)]
    [InlineData("x * add", true)]
    [InlineData("-x", true)]
    [InlineData("add", true)]
    [InlineData("x / add", false)]
    [InlineData("x % 7L + base", false)]
    public void AFunctionValueComputesTwoResults(string value, bool expected)
    {
        var source = $$"""
            fn apply(values: Array<Long>, work: Fn<(Long), Long>) -> Long {
                var total = 0L;
                for value in values { total += work(value); }
                return total;
            }
            fn attempt(values: Array<Long>, add: Long, step: Long) -> Void {
                var base = add;
                base += step;
                try { print(apply(values, fn(x: Long) -> Long { return {{value}}; })); } catch VelaRuntimeException error { print(error.message); }
            }
            fn main() -> Void {
                for special in [7L, -7L, 5000000000L, 9223372036854775807L] {
                    let values = Array<Long>(300);
                    for i in 0..300 { values[i] = Long(i * 1237 + 5); }
                    values[170] = special;
                    for add in [0L, 12L, -12L, 2147483648L, 9000000000000000000L] { attempt(values, add, 1L); }
                }
            }
            """;
        Assert.Equal(expected, GeneratedProgram.Generate(source, optimize: true).Contains("InvokeBoth", StringComparison.Ordinal));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomWholeLoops.Create(seed));
}
