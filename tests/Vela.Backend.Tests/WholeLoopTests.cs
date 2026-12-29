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
            for count in [0, 1, 15, 16, 17, 19, 20, 63, 64, 65, 67, 68, 127, 128, 200] { attempt(count, 1000L, 999, 0L, {{type}}(5), {{type}}(12), 0, count); }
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
    [InlineData("total += -values[i] / 3", false)]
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
    [InlineData("Int", "value", "0", "Int addition")]
    [InlineData("Int", "value * 3", "0", "Int multiplication")]
    [InlineData("Int", "value % 7 + 1", "2147483600", "Int addition")]
    [InlineData("Int", "4 - value", "2147483640", "Int addition")]
    [InlineData("Int", "value - 4", "-2147483640", "Int addition")]
    [InlineData("Int", "value - 4", "1073741800", "Int subtraction")]
    [InlineData("Long", "value", "9223372036854775800L", "Long addition")]
    [InlineData("Long", "4L - value", "9223372036854775800L", "Long addition")]
    [InlineData("Long", "value * value", "0L", "Long multiplication")]
    public void AShortRowFailsInTheSameElementAsBefore(string type, string added, string start, string operation)
    {
        // Each row has a special number in one of its places.
        var most = type == "Int" ? "2147483647" : "9223372036854775807L";
        var source = $$"""
            fn work(row: List<{{type}}>, start: {{type}}) -> {{type}} { var total = start; for value in row { total += {{added}}; } return total; }
            fn indexed(rows: List<List<{{type}}>>, start: {{type}}) -> {{type}} {
                var total = start;
                for r in 0..rows.count { for i in 0..rows[r].count { total += {{added.Replace("value", "rows[r][i]", StringComparison.Ordinal)}}; } }
                return total;
            }
            fn main() -> Void {
                for count in [12, 15, 16, 18, 24, 35, 63, 70, 100] {
                    for place in 0..count + 1 {
                        for special in [{{most}}, -{{most}} - {{type}}(1), {{type}}(-1), {{type}}(500000)] {
                            let list = List<{{type}}>();
                            for i in 0..count { list.append(if i == place { special } else { {{type}}(i % 9) }); }
                            let rows = List<List<{{type}}>>();
                            rows.append(list);
                            rows.append(list);
                            try { print(work(list, {{start}})); } catch VelaRuntimeException error { print(error.message); }
                            try { print(indexed(rows, {{start}})); } catch VelaRuntimeException error { print(error.message); }
                        }
                    }
                }
            }
            """;
        Assert.Equal(3, GeneratedProgram.Generate(source, optimize: true).Split("VelaWholes.Add(").Length);
        Assert.Contains(operation, GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Int", "Long", "Long(value)", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Long", "Long(value) * 60L", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Long", "Long(value) * Long(value)", -(1L << 27), (1L << 27) - 1, 16)]
    [InlineData("Int", "Long", "Long(value) * Long(value) * Long(value)", -(1L << 15), (1L << 15) - 1, 32)]
    [InlineData("Int", "Long", "Long(value * value)", -(1L << 15), (1L << 15) - 1, 16)]
    [InlineData("Int", "Long", "Long(value ^ 5)", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Int", "value", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Int", "-value", -(1L << 30), (1L << 30) - 1, 16)]
    [InlineData("Int", "Int", "value * 3", -(1L << 29), (1L << 29) - 1, 16)]
    [InlineData("Int", "Int", "value * value", -(1L << 15), (1L << 15) - 1, 16)]
    [InlineData("Int", "Int", "value * value * value", -1024, 1023, 16)]
    [InlineData("Int", "Int", "value * 2 - 1000000000", -(1L << 29), (1L << 29) - 1, 16)]
    [InlineData("Int", "Int", "value - 2000000000", -(1L << 27), int.MaxValue - (1L << 27), 32)]
    [InlineData("Int", "Int", "value & 255", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Int", "value ^ 5", int.MinValue, int.MaxValue, 16)]
    [InlineData("Int", "Int", "Int(Long(value) * Long(value) % 1000L)", -(1L << 15), (1L << 15) - 1, 32)]
    [InlineData("Int", "Int", "Int((Long(value) * 31L + 7L) * 31L & 1023L)", -(1L << 26), (1L << 26) - 1, 32)]
    [InlineData("Int", "Int", "Int((Long(value) * 1000L + 7L) * 31L & 134217727L)", -(1L << 21), (1L << 21) - 1, 32)]
    [InlineData("Int", "Int", "value * value % 1000", -(1L << 15), (1L << 15) - 1, 16)]
    [InlineData("Int", "Int", "1000 - value * value", -(1L << 15), (1L << 15) - 1, 16)]
    [InlineData("Int", "Int", "(value ^ 5) / 3", 0, int.MaxValue, 32)]
    [InlineData("Int", "Int", "value % 7 + 1", 0, int.MaxValue, 32)]
    [InlineData("Int", "Int", "value % 7 - value", 0, int.MaxValue, 32)]
    [InlineData("Long", "Long", "value", -(1L << 55), (1L << 55) - 1, 16)]
    [InlineData("Long", "Long", "value & 255L", long.MinValue, long.MaxValue, 16)]
    [InlineData("Long", "Long", "value ^ 255L", -(1L << 55), (1L << 55) - 1, 16)]
    [InlineData("Long", "Long", "-value | 1L", -(1L << 54), (1L << 54) - 1, 16)]
    [InlineData("Long", "Long", "value * 60L", int.MinValue, int.MaxValue, 32)]
    [InlineData("Long", "Long", "value * value", -(1L << 27), (1L << 27) - 1, 32)]
    [InlineData("Long", "Long", "value / 3L", 0, int.MaxValue, 32)]
    public void AFunctionAllowsAsManyNumbersAsItCan(string element, string total, string added, long least, long greatest, int count)
    {
        var source = $$"""
            fn work(values: Array<{{element}}>) -> {{total}} { var total = {{(total == "Long" ? "0L" : "0")}}; for value in values { total += {{added}}; } return total; }
            fn main() -> Void { print(work(Array<{{element}}>(20))); }
            """;
        var code = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains($"LeastArgument => {least}L;", code, StringComparison.Ordinal);
        Assert.Contains($"GreatestArgument => {greatest}L;", code, StringComparison.Ordinal);
        Assert.Contains($"LeastCount => {count};", code, StringComparison.Ordinal);
    }

    /// <summary>The least Int is an Int also when it is written with an L, so these operations can leave an Int.</summary>
    [Theory]
    [InlineData("total += (value - -2147483648L) & 255;", "Int subtraction")]
    [InlineData("total += ((0 - value) + (0 - -2147483648L)) & 255;", "Int subtraction")]
    [InlineData("total += (value & 1) - ((-(-2147483648L)) & 3);", "Int negation")]
    [InlineData("total += (value & 1) + ((value - 2147483600) & 3);", "Int subtraction")]
    [InlineData("total += (value * value & 1) + (((value & 2147483647) + 1) & 3);", "Int addition")]
    [InlineData("total += (((value & 1431655765) | (value & 715827882)) + 1) & 3;", "Int addition")]
    [InlineData("total += (((value & 1431655765) ^ (value & 715827882)) + 1) & 3;", "Int addition")]
    public void AnOperationThatLeavesAnIntFails(string statement, string operation)
    {
        var source = $$"""
            fn work(values: Array<Int>) -> Int { var total = 0; for value in values { {{statement}} } return total; }
            fn main() -> Void {
                for count in [1, 16, 60, 64, 200] {
                    for first in [0, -1, -500] {
                        for last in [first, 2147483647] {
                            let values = Array<Int>(count);
                            for i in 0..count { values[i] = first + i; }
                            values[count - 1] = last;
                            try { print(work(values)); } catch VelaRuntimeException error { print(error.message); }
                        }
                    }
                }
            }
            """;
        Assert.Contains(operation, GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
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

    /// <summary>A variable of the body can hide one that an earlier line has already used.</summary>
    [Theory]
    [InlineData("for v in data { let place = Int((crc ^ UInt(v)) & mask); let mask = 255U; crc = (crc >> bits) ^ table[place]; }")]
    [InlineData("for i in 0..data.count { let place = Int((crc ^ UInt(data[i])) & mask); let mask = 255U; crc = (crc >> bits) ^ table[place]; }")]
    [InlineData("for v in data { let rest = crc >> few; let few = 8; crc = rest ^ table[Int((crc ^ UInt(v)) & 255U)]; }")]
    [InlineData("for i in 0..data.count { let rest = crc >> few; let few = 8; crc = rest ^ table[Int((crc ^ UInt(data[i])) & 255U)]; }")]
    [InlineData("for v in data { let place = Int((crc ^ UInt(other)) & 255U); let other = v; crc = (crc >> 8) ^ table[place]; }")]
    [InlineData("for full in bytes { crc = (crc >> 8) ^ table[Int((crc ^ full) & full)]; }")]
    [InlineData("for bits in small { crc = (crc >> bits) ^ table[Int((crc ^ UInt(bits)) & 255U)]; }")]
    public void AVariableThatHidesAnotherOneIsNotItsValue(string loop)
    {
        var source = Tables + $$"""
            fn main() -> Void {
                let table = table_of(256);
                let data = list_of(64, -1, 0);
                let mask = 127U;
                let bits = 8;
                let few = 3;
                let other = 9;
                let full = 255U;
                let bytes = data_of(64);
                let small = List<Int>();
                for _i in 0..64 { small.append(3); }
                var crc = 5U;
                {{loop}}
                print(crc);
                print(mask);
                print(bits + few + other + Int(full));
            }
            """;
        Assert.DoesNotContain("VelaTables.TryFollow", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    /// <summary>The loops over real numbers must also tell the variables with the same name from each other.</summary>
    [Theory]
    [InlineData("let y = a[i] * k; let k = 8; let z = y + k; c[i] = z - a[i];")]
    [InlineData("let y = a[j] * 2.0; let j = i; c[i] = y - a[j];")]
    [InlineData("let k = a[i] * k; c[i] = k - 1.0;")]
    public void AVariableThatHidesAnotherOneIsNotItsValueInALoopOfDoubles(string body)
    {
        var source = $$"""
            fn main() -> Void {
                let a = Array<Double>(103);
                let c = Array<Double>(103);
                for i in 0..103 { a[i] = Double(i) + 0.25; }
                let k = 3.0;
                let j = 3;
                for i in 0..103 { {{body}} }
                var total = 0.0;
                for i in 0..103 { total += c[i]; }
                print(total);
                print(c[7] + k + Double(j));
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    /// <summary>The collection of a loop is from outside it, even when it has a name that the loop hides.</summary>
    [Theory]
    [InlineData("for k in rows[k] { crc = (crc >> 8) ^ table[(crc ^ k) & 255]; }", "")]
    [InlineData("for k in 0..5 { for k in rows[k] { crc = (crc >> 8) ^ table[(crc ^ k) & 255]; } }", "")]
    [InlineData("for k in rows[k] { crc += k % 7; }", "")]
    [InlineData("var total = 2; for v in rows[total % 5] { total += v; } crc += total;", "")]
    [InlineData("var total = 2; for v in rows[total] { total += v % 7; } crc += total;", "")]
    [InlineData("for v in rows[k + 6] { crc = (crc >> 8) ^ table[(crc ^ v) & 255]; }", "Index 9 is outside the valid range [0, 4] for length 5.")]
    [InlineData("for v in rows[k - 4] { crc = (crc >> 8) ^ table[(crc ^ v) & 255]; }", "Index -1 is outside the valid range [0, 4] for length 5.")]
    [InlineData("for v in rows[k + 6] { crc += v % 7; }", "Index 9 is outside the valid range [0, 4] for length 5.")]
    [InlineData("for row in rows { for v in row { crc += v % 7; } for v in row { crc = (crc >> 8) ^ table[(crc ^ v) & 255]; } }", "")]
    public void ALoopOverARowReadsThatRow(string loop, string failure)
    {
        var source = $$"""
            fn table_of() -> Array<Int> {
                let table = Array<Int>(256);
                for i in 0..256 { table[i] = i * 7919; }
                return table;
            }
            fn main() -> Void {
                let table = table_of();
                let arrays = List<Array<Int>>();
                let lists = List<List<Int>>();
                for r in 0..5 {
                    let row = Array<Int>(90);
                    lists.append(List<Int>());
                    for i in 0..90 { row[i] = (i * 31 + r * 7) % 256; lists[r].append(row[i]); }
                    arrays.append(row);
                }
                let k = 3;
                var crc = 7;
                try { {{loop.Replace("rows", "arrays", StringComparison.Ordinal)}} } catch VelaRuntimeException error { print(error.message); }
                print(crc);
                try { {{loop.Replace("rows", "lists", StringComparison.Ordinal)}} } catch VelaRuntimeException error { print(error.message); }
                print(crc + k);
            }
            """;
        var output = GeneratedProgram.RunBothWays(source);
        Assert.StartsWith(failure, output, StringComparison.Ordinal);
        Assert.Equal(failure.Length > 0, output.Contains("Index", StringComparison.Ordinal));
    }

    /// <summary>What a loop knows of its bounds is about the variables from outside, and not about its own.</summary>
    [Theory]
    [InlineData("let n = 60; for n in 0..n { print(100 / n); }", "Invalid arithmetic operation '")]
    [InlineData("let n = 60; for n in 0..n { print(100 % n); }", "Invalid arithmetic operation '")]
    [InlineData("let n = 60L; for n in 0L..(n) { print(100L / n); }", "Invalid arithmetic operation '")]
    [InlineData("let n = -2147483640; for n in -2147483648..n { print(0 - n); }", "Arithmetic overflow during 'Int subtraction'.")]
    [InlineData("let n = 3; for n in n..=5 { print(10 / (n - 3)); }", "Invalid arithmetic operation '")]
    public void ALoopWhoseVariableHidesItsBoundKeepsItsChecks(string loop, string failure)
    {
        var source = $$"""
            fn main() -> Void {
                try { {{loop}} } catch VelaRuntimeException error { print(error.message); }
            }
            """;
        Assert.StartsWith(failure, GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }

    /// <summary>An array that only its function uses can be in local storage, which the runtime cannot follow.</summary>
    [Theory]
    [InlineData("for d in data { crc = (crc >> 8) ^ table[(crc ^ d) & 255]; }")]
    [InlineData("for i in 0..data.length { crc = (crc >> 8) ^ table[(crc ^ data[i]) & 255]; }")]
    [InlineData("for d in data { crc += d % 7; } crc += table[3];")]
    public void ALocalTableIsRight(string loop)
    {
        var source = $$"""
            fn checksum(data: Array<Int>) -> Int {
                let table = Array<Int>(256);
                for i in 0..256 { table[i] = i * 7919; }
                var crc = 77;
                {{loop}}
                return crc;
            }
            fn main() -> Void {
                let data = Array<Int>(300);
                for i in 0..300 { data[i] = i * 31 % 256; }
                print(checksum(data));
            }
            """;
        Assert.Contains("__velaArena.Take(256)", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomProgramsGiveTheSameResults(int seed) => _ = GeneratedProgram.RunBothWays(RandomWholeLoops.Create(seed));
}
