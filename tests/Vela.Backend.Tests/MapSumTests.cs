using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A sum in a map, which searches the key only once.</summary>
public sealed class MapSumTests
{
    private const string Header = """
        record Pair { x: Int; y: Int; }
        class Counter() {
            counts: HashMap<Text, Int> = HashMap<Text, Int>();
            fn add(word: Text) -> Void { self.counts[word] = self.counts.get_or(word, 0) + 1; }
        }
        fn attempt(work: Fn<(), Void>) -> Void {
            try { work(); } catch VelaRuntimeException error { print(error.message); }
        }

        """;

    [Theory]
    [InlineData("counts[\"a\"] = counts.get_or(\"a\", 0) + 1;", "AddOr")]
    [InlineData("counts[\"a\"] = counts.get_or(\"a\", 5) + n * 2;", "AddOr")]
    [InlineData("counts[\"a\"] = counts[\"a\"] + n;", "AddTo")]
    [InlineData("counts[\"a\"] += 1;", "AddTo")]
    [InlineData("counts[\"a\"] += n;", "AddTo")]
    [InlineData("counts[\"a\"] += n * 2;", null)]
    [InlineData("counts[\"a\"] = counts.get_or(\"b\", 0) + 1;", null)]
    [InlineData("counts[\"a\"] = others.get_or(\"a\", 0) + 1;", null)]
    [InlineData("counts[\"a\"] = counts.get_or(\"a\", 0) + counts[\"b\"];", null)]
    [InlineData("counts[\"a\"] = counts.get_or(\"a\", n) + 1;", null)]
    [InlineData("counts[\"a\"] = counts.get_or(\"a\", 0) - 1;", null)]
    [InlineData("counts[\"a\"] = 1 + counts.get_or(\"a\", 0);", null)]
    public void OnlyASumOfTheSameKeySearchesOnce(string statement, string? method)
    {
        var source = Program($$"""
            let counts = HashMap<Text, Int>();
            let others = HashMap<Text, Int>();
            var n = 3;
            n += 1;
            counts["a"] = 10;
            counts["b"] = 20;
            others["a"] = 30;
            {{statement}}
            print(counts["a"]);
            print(counts["b"]);
            print(counts.count);
            """);
        var code = GeneratedProgram.Generate(source, optimize: true);

        // The class at the start of the program has a sum of its own.
        Assert.Equal(method == "AddOr" ? 2 : 1, Count(code, "AddOr"));
        Assert.Equal(method == "AddTo" ? 1 : 0, Count(code, "AddTo"));
        Assert.DoesNotContain("VelaHashMap.Add", GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);

        static int Count(string code, string name) => code.Split($"VelaHashMap.{name}(").Length - 1;
    }

    [Theory]

    // The sum has the number that the map had before the call, which writes another one.
    [InlineData("counts[1] = counts.get_or(1, 0) + near(1, counts);")]
    [InlineData("let next = fn(i: Int) -> Int { return change(counts, i); }; counts[1] = counts.get_or(1, 0) + next(1);")]
    public void ACallThatChangesTheMapDoesNotChangeTheSum(string statement) =>
        Assert.Equal("6\n", GeneratedProgram.RunBothWays("""
            fn change(counts: HashMap<Int, Int>, i: Int) -> Int { counts[i] = 100; return 1; }
            fn near(i: Int, counts: HashMap<Int, Int>, by: Int = change(counts, i)) -> Int { return by; }
            fn next(i: Int) -> Int { return i + 1; }

            """ + Program("let counts = HashMap<Int, Int>(); counts[1] = 5; " + statement + " print(counts[1]);")).ReplaceLineEndings("\n"));

    [Fact]
    public void KeysAndNumbersOfEveryKindGiveTheSameResult()
    {
        var output = GeneratedProgram.RunBothWays(Program("""
            let words = HashMap<Text, Int>();
            let totals = HashMap<Int, Long>();
            let places = HashMap<Pair, Long>();
            let counter = Counter();
            for i in 0..200 {
                let word = $"w{i % 7}";
                words[word] = words.get_or(word, 0) + 1;
                counter.add(word);
                let key = i % 5;
                totals[key] = totals.get_or(key, 100L) + Long(i) * 3L;
                totals[key] += 1L;
                totals[key] = totals.get_or(key, 0) + i;
                let place = Pair(i % 3, i % 2);
                places[place] = places.get_or(place, 0L) + 2L;
                places[place] += i;
            }
            for i in 0..7 { print(words[$"w{i}"]); print(counter.counts[$"w{i}"]); }
            for i in 0..5 { print(totals[i]); }
            for x in 0..3 { print(places[Pair(x, 0)]); print(places[Pair(x, 1)]); }
            print(words.count + totals.count + places.count);
            """));
        Assert.EndsWith("18", output.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void ASumThatFailsChangesNothing()
    {
        var output = GeneratedProgram.RunBothWays(Program("""
            let counts = HashMap<Text, Int>();
            counts["full"] = 2147483647;
            let none = 0;
            attempt(fn() -> Void { counts["full"] = counts.get_or("full", 0) + 1; });
            attempt(fn() -> Void { counts["full"] += 1; });
            attempt(fn() -> Void { counts["new"] = counts.get_or("new", 2147483647) + 1; });
            attempt(fn() -> Void { counts["new"] = counts.get_or("new", 0) + 1 / none; });
            attempt(fn() -> Void { counts["new"] += 1; });
            attempt(fn() -> Void { counts["new"] += 1 / none; });
            print(counts["full"]);
            print(counts.contains("new"));
            print(counts.count);
            """));
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(9, lines.Length);
        Assert.All(lines[..3], static line => Assert.Contains("Arithmetic overflow", line, StringComparison.Ordinal));
        Assert.Equal(["2147483647", "False", "1"], lines[6..]);
    }

    private static string Program(string body) => Header + "fn main() -> Void {\n" + body + "\n}\n";
}
