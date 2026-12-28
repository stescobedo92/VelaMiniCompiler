using Xunit;

namespace Vela.Backend.Tests;

public sealed class CollectionPerformanceSafetyTests
{
    [Fact]
    public void AListKeepsItsNormalCapacityEvenWhenOnlyTheCallerReadsIt()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn build() -> List<Int> {
                let values = List<Int>();
                for i in 3..=35 { values.append(i); }
                return values;
            }
            fn main() -> Void {
                let values = build();
                let alias = values;
                print($"{alias.count} {alias.capacity} {alias[32]}");
                alias.clear();
                print($"{values.count} {values.capacity}");
            }
            """);
        Assert.Equal(["33 64 35", "0 64"], Lines(output));
    }

    [Fact]
    public void AnAppendCanReadTheCapacityBeforeItGrows()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn main() -> Void {
                let values = List<Int>();
                for i in 0..33 { values.append(values.capacity); }
                print($"{values[0]} {values[8]} {values[16]} {values[32]} {values.capacity}");
            }
            """);
        Assert.Equal("0 8 16 32 64", output.Trim());
    }

    [Fact]
    public void ALoopBoundCanHideAnOuterConstantAfterTheListIsCreated()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn main() -> Void {
                let limit = 65;
                if limit > 0 {
                    let values = List<Int>();
                    let limit = 2;
                    for i in 0..limit { values.append(i); }
                    print($"{values.count} {values.capacity}");
                }
            }
            """);
        Assert.Equal("2 8", output.Trim());
    }

    [Fact]
    public void ABreakInAnExtremeRangeNeedsOnlyTheFirstEntries()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn main() -> Void {
                let values = List<Int>();
                for i in -2147483648..2147483647 {
                    values.append(i);
                    if i == -2147483647 { break; }
                }
                let entries = HashMap<Int, Int>();
                for i in 0..=2147483647 {
                    entries[i] = i;
                    if i == 1 { break; }
                }
                let keys = HashSet<Long>();
                for i in 0L..9223372036854775807L {
                    keys.add(i);
                    if i == 1L { break; }
                }
                print($"{values.count} {values.capacity} {values[0]} {values[1]}");
                print($"{entries.count} {entries[1]} {keys.count} {keys.contains(1L)}");
            }
            """);
        Assert.Equal(["2 8 -2147483648 -2147483647", "2 1 2 True"], Lines(output));
    }

    [Fact]
    public void ConditionalWritesOnlyAddTheSelectedEntries()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn main() -> Void {
                let values = List<Int>();
                for i in 0..100 { if i % 40 == 0 { values.append(i); } }
                let entries = HashMap<Int, Int>();
                for i in 0..100 {
                    if i % 40 != 0 { continue; }
                    entries[i] = i + 1;
                }
                let keys = HashSet<Int>();
                for i in 0..100 { if i % 40 == 0 { keys.add(i); } }
                print($"{values.count} {values.capacity} {values[1]} {values[2]}");
                print($"{entries.count} {entries[80]} {entries.contains(81)}");
                print($"{keys.count} {keys.contains(40)} {keys.contains(41)}");
            }
            """);
        Assert.Equal(["3 8 40 80", "3 81 False", "3 True False"], Lines(output));
    }

    [Fact]
    public void AFailedAppendLeavesTheCompletedPrefixVisibleThroughAnAlias()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn main() -> Void {
                let source = [7, 9];
                let values = List<Int>();
                let alias = values;
                try {
                    for i in 0..100 { values.append(source[i]); }
                } catch VelaIndexOutOfRangeException error {
                    print(error.message);
                    print($"{alias.count} {alias.capacity}");
                    alias.append(11);
                }
                print($"{values.count} {values[0]} {values[1]} {values[2]}");
            }
            """);
        var lines = Lines(output);
        Assert.StartsWith("Index 2 is outside", lines[0], StringComparison.Ordinal);
        Assert.Contains("program.vela:", lines[0], StringComparison.Ordinal);
        Assert.Equal(["2 8", "3 7 9 11"], lines[1..]);
    }

    [Fact]
    public void AMapUpdateReadsBeforeTheAmountAndWritesOnlyAfterSuccess()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn change(entries: HashMap<Int, Int>) -> Int {
                entries.clear();
                entries[-1] = 90;
                entries[0] = 17;
                return 3;
            }
            fn main() -> Void {
                let entries = HashMap<Int, Int>();
                let alias = entries;
                let key = -1;
                let zero = 0;
                try { entries[key] += 1 / zero; }
                catch VelaKeyNotFoundException error { print(error.message); }
                try { entries[key] = entries.get_or(key, 2147483647) + 1; }
                catch VelaOverflowException error { print(error.message); }
                print($"{alias.count} {alias.contains(key)}");
                alias[key] = 5;
                entries[key] = entries.get_or(key, 0) + change(alias);
                print($"{entries.count} {alias[key]} {entries[0]}");
            }
            """);
        var lines = Lines(output);
        Assert.StartsWith("Key '-1' was not found", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("Arithmetic overflow", lines[1], StringComparison.Ordinal);
        Assert.Equal(["0 False", "2 8 17"], lines[2..]);
    }

    private static string[] Lines(string output) => output.TrimEnd().ReplaceLineEndings("\n").Split('\n');
}
