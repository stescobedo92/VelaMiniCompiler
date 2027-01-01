using Vela.Core.Source;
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
    [InlineData("counts.set(\"a\", counts.get_or(\"a\", 0) + 1);", "AddOr")]
    [InlineData("counts.set(\"a\", counts.get_or(\"a\", 5) + n * 2);", "AddOr")]
    [InlineData("counts.set(\"a\", counts[\"a\"] + n);", "AddTo")]
    [InlineData("counts.set(names[n - 4], counts.get_or(names[n - 4], 0) + 1);", "AddOr")]
    [InlineData("counts[names[0]] = counts.get_or((names[0]), 0) + 1;", "AddOr")]
    [InlineData("counts[names[0]] = counts.get_or(names[1], 0) + 1;", null)]
    [InlineData("counts.set(\"a\", counts.get_or(\"b\", 0) + 1);", null)]
    [InlineData("counts.set(\"a\", others.get_or(\"a\", 0) + 1);", null)]
    [InlineData("counts.set(\"a\", counts.get_or(\"a\", 0) + counts[\"b\"]);", null)]
    [InlineData("if counts.contains(\"a\") { counts[\"a\"] += 1; } else { counts[\"a\"] = 1; }", "AddOr")]
    [InlineData("if (counts.contains(\"c\")) { counts[\"c\"] = counts[\"c\"] + n; } else { counts.set(\"c\", n); }", "AddOr")]
    [InlineData("if !counts.contains(\"c\") { counts[\"c\"] = n * 2; } else { counts.set(\"c\", counts[\"c\"] + n * 2); }", "AddOr")]
    [InlineData("if !counts.contains(\"c\") { counts[\"c\"] = n; } else { counts[\"c\"] += n; }", "AddOr")]
    [InlineData("if counts.contains(\"a\") { counts[\"a\"] += 1; } else { counts[\"a\"] = 2; }", "AddTo")]
    [InlineData("if counts.contains(\"a\") { counts[\"a\"] += 1; } else { counts[\"b\"] = 1; }", "AddTo")]
    [InlineData("if others.contains(\"a\") { counts[\"a\"] += 1; } else { counts[\"a\"] = 1; }", "AddTo")]
    [InlineData("if counts.contains(\"a\") { counts[\"a\"] += counts[\"b\"]; } else { counts[\"a\"] = counts[\"b\"]; }", null)]
    [InlineData("if counts.contains(\"a\") { counts[\"a\"] += 1; n = 1; } else { counts[\"a\"] = 1; }", "AddTo")]
    public void OnlyASumOfTheSameKeySearchesOnce(string statement, string? method)
    {
        var source = Program($$"""
            let counts = HashMap<Text, Int>();
            let others = HashMap<Text, Int>();
            let names = ["a", "b"];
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
            let names = ["full"];
            counts["full"] = 2147483647;
            let none = 0;
            attempt(fn() -> Void { counts["full"] = counts.get_or("full", 0) + 1; });
            attempt(fn() -> Void { counts["full"] += 1; });
            attempt(fn() -> Void { counts["new"] = counts.get_or("new", 2147483647) + 1; });
            attempt(fn() -> Void { counts["new"] = counts.get_or("new", 0) + 1 / none; });
            attempt(fn() -> Void { counts["new"] += 1; });
            attempt(fn() -> Void { counts["new"] += 1 / none; });
            attempt(fn() -> Void { counts[names[9]] = counts.get_or(names[9], 0) + 1 / none; });
            attempt(fn() -> Void { if counts.contains(names[9]) { counts[names[9]] += 1 / none; } else { counts[names[9]] = 1 / none; } });
            attempt(fn() -> Void { counts.set("full", counts.get_or("full", 0) + 1); });
            attempt(fn() -> Void { counts.set("new", counts.get_or("new", 0) + 1 / none); });
            attempt(fn() -> Void { if counts.contains("full") { counts["full"] += 1; } else { counts["full"] = 1; } });
            attempt(fn() -> Void { if counts.contains("new") { counts["new"] += 1 / none; } else { counts["new"] = 1 / none; } });
            print(counts["full"]);
            print(counts.contains("new"));
            print(counts.count);
            """));
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(15, lines.Length);
        Assert.All(lines[..3], static line => Assert.Contains("Arithmetic overflow", line, StringComparison.Ordinal));
        Assert.Equal(["2147483647", "False", "1"], lines[12..]);
    }

    [Fact]
    public void AnIfThatAddsOrStartsGivesTheSameResultForEveryKind()
    {
        var output = GeneratedProgram.RunBothWays(Program("""
            let words = HashMap<Text, Int>();
            let totals = HashMap<Int, Long>();
            let reals = HashMap<Int, Double>();
            let step = 3;
            for i in 0..100 {
                let word = $"w{i % 7}";
                if words.contains(word) { words[word] += i; } else { words[word] = i; }
                let key = i % 5;
                if !totals.contains(key) { totals[key] = Long(i); } else { totals[key] += Long(i); }
                if totals.contains(key) { totals[key] += step; } else { totals[key] = step; }
                if reals.contains(key) { reals[key] += 0.5; } else { reals[key] = 0.5; }
            }
            for i in 0..7 { print(words[$"w{i}"]); }
            for i in 0..5 { print(totals[i]); print(reals[i]); }
            print(words.count + totals.count + reals.count);
            """));
        Assert.EndsWith("17", output.Trim(), StringComparison.Ordinal);
    }

    // The last statement of a function, of a method or of a lambda gives its value.
    [Theory]
    [InlineData("if m.contains(k) { m[k] = m[k] + 1; } else { m[k] = 1; }")]
    [InlineData("if !m.contains(k) { m[k] = 1; } else { m[k] = m[k] + 1; }")]
    [InlineData("if k == \"z\" { 7; } else if m.contains(k) { m[k] = m[k] + 1; } else { m[k] = 1; }")]
    public void AnIfThatIsTheLastStatementGivesItsValue(string body)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            fn count(m: HashMap<Text, Int>, k: Text) -> Int { {{body}} }
            fn only(m: HashMap<Text, Int>, k: Text) -> Void { {{body.Replace("7;", "", StringComparison.Ordinal)}} }
            class Counter() {
                var total: Int = 0;
                fn count(m: HashMap<Text, Int>, k: Text) -> Int { {{body}} }
            }
            fn main() -> Void {
                let m = HashMap<Text, Int>();
                let add = fn(k: Text) -> Int { {{body}} };
                let counter = Counter();
                only(m, "a");
                print(count(m, "a") * 1000 + counter.count(m, "a") * 100 + add("a") * 10 + count(m, "b"));
            }
            """);
        Assert.Equal("2341", output.Trim());
    }

    [Fact]
    public void AMistakeIsReportedOnce()
    {
        const string Body = """
            let counts = HashMap<Text, Int>();
            if counts.contains("a") { counts["a"] += missing; } else { counts["a"] = missing; }
            if counts.contains(lost) { counts.set(lost, counts[lost] + 1); } else { counts.set(lost, 1); }
            if counts.contains("a", "b") { print(counts["a"]); }
            if counts.contains(1) { print(counts[1]); }
            counts.set(lost, lost + 1);
            counts.set("a", counts.get_or("a", 0) + missing);
            counts.set("a", counts.get_or("a", 0) + "b");
            if !counts.contains("a") { counts["a"] = "b"; } else { counts["a"] += "b"; }
            """;
        var mistakes = Mistakes(optimize: true);
        Assert.Equal(mistakes.Distinct(), mistakes);
        Assert.Equal(Mistakes(optimize: false), mistakes);
        Assert.True(mistakes.Length > 10);

        static string[] Mistakes(bool optimize) =>
            [.. VelaCompiler.Compile(new SourceText(Program(Body), "program.vela"), new VelaCompileOptions { Optimize = optimize }).Diagnostics
                .Select(static mistake => $"{mistake.Span} {mistake.Code} {mistake.Message}")];
    }

    // `self` is a mistake in a default value, and looking for the type of the map must not report it again.
    [Fact]
    public void AMistakeInADefaultValueIsReportedAsOftenAsWithoutOptimizing()
    {
        const string Source = """
            fn free(key: Int, add: Fn<(Int), Void> = fn(x: Int) -> Void { if self.counts.contains(x) { self.counts[x] += 1; } else { self.counts[x] = 1; } }) -> Void { add(key); }
            class Box() {
                public var counts: HashMap<Int, Int> = HashMap<Int, Int>();
                fn add(key: Int) -> Void { free(key); free(key); }
            }
            fn main() -> Void { let box = Box(); box.add(1); print(box.counts[1]); }
            """;
        var mistakes = Mistakes(optimize: false);
        Assert.Contains(mistakes, static mistake => mistake.Contains("VEL3001", StringComparison.Ordinal));
        Assert.Equal(mistakes, Mistakes(optimize: true));

        static string[] Mistakes(bool optimize) =>
            [.. VelaCompiler.Compile(new SourceText(Source, "program.vela"), new VelaCompileOptions { Optimize = optimize }).Diagnostics
                .Select(static mistake => $"{mistake.Span} {mistake.Code} {mistake.Message}")];
    }

    // Writing the key twice at each level would write the innermost one 2^30 times.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void AKeyWithAnotherSumIsWrittenOnce(bool optimize, bool collectSymbols)
    {
        const int Levels = 30;
        var body = string.Concat(Enumerable.Repeat("m.set(run(fn() -> Int { let y = 1; ", Levels)) + string.Concat(Enumerable.Repeat("return y; }), 1 + 1); ", Levels));
        var result = VelaCompiler.Compile(new SourceText($$"""
            fn run(value: Fn<(), Int>) -> Int { return value(); }
            fn main() -> Void { let m = HashMap<Int, Int>(); {{body}} print(m.count); }
            """, "program.vela"), new VelaCompileOptions(CollectSemanticModel: collectSymbols) { Optimize = optimize });
        Assert.False(result.HasErrors, string.Join('\n', result.Diagnostics));
        Assert.Equal(Levels + 1, result.GeneratedSource!.Split("run(").Length - 1);
        Assert.Equal(collectSymbols ? Levels : 0, result.SemanticModel?.Declarations.Count(static symbol => symbol.Name == "y") ?? 0);
    }

    private static string Program(string body) => Header + "fn main() -> Void {\n" + body + "\n}\n";
}
