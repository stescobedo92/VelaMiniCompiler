using Xunit;

namespace Vela.Backend.Tests;

/// <summary>An element that exists proves that its index is neither negative nor the largest Int.</summary>
public sealed class ElementIndexTests
{
    [Theory]
    [InlineData("let v = a[i]; total += v;")]
    [InlineData("a[i] = 3;")]
    [InlineData("a[i] += 3;")]
    [InlineData("total = a[i] + total;")]
    [InlineData("total = -(a[i]);")]
    [InlineData("total = Int(longs[i] % 5L);")]
    [InlineData("let v = rows[i][0]; total += v;")]
    [InlineData("let v = rows[i].length; total += v;")]
    [InlineData("let v = rows[0][i]; total += v;")]
    [InlineData("let v = list[i]; total += v;")]
    [InlineData("let v = a[a[i]]; total += v;")]
    [InlineData("let v = a[i + 1]; total += v;")]
    [InlineData("if a[i] > 2 { total += 1; }")]
    [InlineData("if a[i] > 2 && x > 1 { total += 1; } else { total += a[i]; }")]
    public void MovingAnIndexAfterReadingItsElementHasNoCheck(string statement) => Check(statement, isChecked: false);

    [Theory]

    // Nobody knows whether the element was read.
    [InlineData("if x > 1 { total += a[i]; }")]
    [InlineData("let v = if x > 1 { a[i] } else { 2 }; total += v;")]
    [InlineData("let v = x > 1 && a[i] > 2; if v { total += 1; }")]
    [InlineData("if x > 1 && a[i] > 2 { total += 1; }")]
    [InlineData("for k in 0..x { total += a[i]; }")]
    [InlineData("try { total += a[i]; } catch VelaRuntimeException error { print(error.message); }")]
    [InlineData("while x > 2 { total += a[i]; break; }")]

    // The variable has another value since then.
    [InlineData("i = a[i];")]
    [InlineData("total += a[i]; i = x;")]
    [InlineData("i = a[i] + a[x & 1];")]
    [InlineData("if a[i] > 2 { i = x; }")]

    // The index is another one, or there is no index.
    [InlineData("total += a[x];")]
    [InlineData("total += a[i & 1];")]
    [InlineData("total += a[i - 1];")]
    [InlineData("total += map[i];")]
    [InlineData("total += Int(d[i]);")]
    public void MovingAnyOtherVariableKeepsItsCheck(string statement) => Check(statement, isChecked: true);

    // The new variable is a list, but the one that the program reads is a map, whose keys can be any number.
    [Theory]
    [InlineData("Int", "let lists = lists[key]; key += 1; print(key + lists.count);")]
    [InlineData("Int", "let lists = lists[key]; print(key * x + x * 3 + key * 5 + lists.count);")]
    [InlineData("Int", "let lists = (lists[key])[0]; key += 1; print(key + lists);")]
    [InlineData("Long", "let lists = lists[key]; print(Int(key) + lists.count);")]
    [InlineData("Long", "let lists = lists[key]; print(key + 1L + Long(lists.count));")]
    public void AVariableThatHidesAMapProvesNothingAboutTheKeys(string type, string statement)
    {
        var suffix = type == "Long" ? "L" : string.Empty;
        string[] keys = [$"-7{suffix}", $"7{suffix}", $"2147483647{suffix}", $"-2147483647{suffix} - 1{suffix}", .. type == "Long" ? ["5000000000L", "9223372036854775807L"] : Array.Empty<string>()];
        var source = $$"""
            fn run(lists: HashMap<{{type}}, List<Int>>, from: {{type}}, x: Int) -> Void {
                var key = from;
                key += {{type}}(x) - 4{{suffix}};
                try {
                    if x > 1 { {{statement}} }
                } catch VelaRuntimeException error {
                    print(error.message);
                }
            }

            fn main() -> Void {
                let lists = HashMap<{{type}}, List<Int>>();
                {{string.Concat(keys.Select(static key => $"lists[{key}] = List<Int>(); lists[{key}].append(1); "))}}
                {{string.Concat(keys.Select(static key => $"run(lists, {key}, 4); "))}}
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
    }

    private static void Check(string statement, bool isChecked)
    {
        var source = $$"""
            fn run(a: Array<Int>, longs: Array<Long>, d: Array<Double>, rows: Array<Array<Int>>, list: List<Int>, map: HashMap<Int, Int>, from: Int, x: Int) -> Void {
                var i = from;
                var total = 0;
                try {
                    {{statement}}
                    i += 1;
                } catch VelaRuntimeException error {
                    print(error.message);
                }
                print($"{i} {total}");
            }

            fn main() -> Void {
                let map = HashMap<Int, Int>();
                map[2147483647] = 1;
                let edges = [0, 1, 2, 3, 4, -1, 2147483646, 2147483647, -2147483647 - 1];
                for from in edges {
                    for x in edges {
                        let a = Array<Int>(4);
                        let longs = Array<Long>(4);
                        let rows = Array<Array<Int>>(4);
                        let list = List<Int>();
                        for k in 0..4 {
                            a[k] = k;
                            longs[k] = Long(k);
                            rows[k] = Array<Int>(4);
                            list.append(k);
                        }
                        a[3] = 2147483647;
                        if x < 4 { run(a, longs, Array<Double>(4), rows, list, map, from, x); }
                    }
                }
            }
            """;
        _ = GeneratedProgram.RunBothWays(source);
        var generated = GeneratedProgram.Generate(source, optimize: true);
        Assert.Contains(isChecked ? "i = VelaNumeric.Increase(i, 1, " : "i = (i + 1);", generated, StringComparison.Ordinal);
    }
}
