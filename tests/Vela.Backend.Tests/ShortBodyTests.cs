using System.Text.RegularExpressions;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Checks which calls run the copy of a function that .NET expands, and that the program does the same with it.</summary>
public sealed partial class ShortBodyTests
{
    // The parts of the class that the methods below use, and a loop that calls the method.
    private const string Account = """
        include vela.core.text as text;
        record Move { amount: Int; fee: Int; }
        fn double(value: Int) -> Int { let twice = value + value; return twice; }
        fn apply(values: List<Int>, change: Fn<(Int), Int>) -> Int { let changed = values.map(change); return changed.count; }
        class Account(owner: Int) {
            var balance: Long = 0L;
            var moves: Int = 0;
            var price: Decimal = 1.0m;
            var next: Account? = nil;
            names: List<Text> = List<Text>();
            fn plus(value: Int) -> Int { return value + owner; }
            METHOD
        }
        fn run(account: Account, other: Account) -> Void {
            for i in 0..5 { CALL; }
            print($"{account.balance} {account.moves} {account.price} {account.names.count} {account.next.has_value} {other.next.has_value}");
        }
        fn main() -> Void { run(Account(1), Account(2)); }
        """;

    private const string Work = "fn work(amount: Int) -> Void { self.balance += Long(amount); self.moves += 1; }";

    [Theory]
    [InlineData("account.work(i)", Work)]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Bool { if Long(amount) > self.balance { return false; } self.balance -= Long(amount); return true; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { var left = amount - 1; if left < 0 { left = 0; } else { left += owner; } return left; }")]
    [InlineData("account.work(other)", "fn work(other: Account) -> Void { other.next = self.next; self.next = some<Account>(other); }")]
    [InlineData("account.work(\"a\")", "fn work(name: Text) -> Void { self.names.append(name); self.moves += text.length(name) + text.code_at(name, 0); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { self.moves += 1; return self.plus(amount); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { self.moves += 1; return double(amount); }")]
    [InlineData("account.work(1.5m)", "fn work(amount: Decimal) -> Void { let before = self.price; self.price = before + amount; self.moves += 1; }")]
    [InlineData("account.work(Move(i, 2))", "fn work(move: Move) -> Move { let Move { amount, fee } = move; const extra = 3; self.moves += amount; return Move(fee, extra); }")]
    [InlineData("account.work<Text>(\"a\")", "fn work<T>(value: T) -> T { self.moves += 1; return value; }")]
    public void ALoopExpandsAShortMethodOfSeveralStatements(string call, string method)
    {
        var source = Program(call, method);
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["work"], Copies(generated));
        Assert.Equal(["work"], ExpandedIn(generated, "run"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { for i in 0..amount { self.moves += i; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { while self.moves < amount { self.moves += 1; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { try { self.moves += amount; } catch VelaRuntimeException error { self.moves = 0; } }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Void { defer self.plus(1); self.moves += amount; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Fn<(Int), Int> { self.moves += 1; return fn(value: Int) -> Int { return value + amount; }; }")]
    [InlineData("account.work(i)", "async fn work(amount: Int) -> Int { self.moves += 1; return amount; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Text { self.moves += 1; return $\"{amount} {self.moves}\"; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> List<Int> { self.moves += 1; return [amount, self.moves]; }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { let first = self.plus(amount); return first + self.plus(first); }")]
    [InlineData("account.work(i)", "fn work(amount: Int) -> Int { if amount == 0 { return 0; } return self.work(amount - 1); }")]
    [InlineData("apply([i], double)", Work)]
    public void AFunctionThatWouldNotGainIsCalled(string call, string method)
    {
        Assert.DoesNotContain("__velaExpanded", GeneratedProgram.Generate(Program(call, method), optimize: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(20, false)]
    public void ALongMethodIsCalled(int statements, bool isExpanded)
    {
        var method = $"fn work(amount: Int) -> Void {{ {string.Concat(Enumerable.Repeat("self.moves += amount; ", statements))}}}";

        Assert.Equal(isExpanded, Copies(GeneratedProgram.Generate(Program("account.work(i)", method), optimize: true)).Length > 0);
    }

    [Fact]
    public void AMethodThatOnlyReturnsAShortExpressionHasNoCopy()
    {
        var generated = GeneratedProgram.Generate(Program("account.plus(i)", Work), optimize: true);

        Assert.Empty(Copies(generated));
        Assert.Matches(@"AggressiveInlining\)\]\s+public int plus\(", generated);
    }

    [Fact]
    public void ACallOutsideALoopUsesTheFunctionItself()
    {
        // Expanding the calls before the loop would leave .NET without room for the loop.
        var setup = string.Concat(Enumerable.Range(0, 40).Select(static index => $"account.work({index}); "));
        var source = Program("account.work(i)", Work).Replace("fn run(account: Account, other: Account) -> Void {", $"fn run(account: Account, other: Account) -> Void {{ {setup}", StringComparison.Ordinal);
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "run");

        Assert.Equal(40, Regex.Count(body, @"\.work\("));
        Assert.Single(Regex.Matches(body, @"\.work__velaExpanded\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("while next(at) < 20 { at += 3; } return at;")]
    [InlineData("for i in 0..at { at = next(at); } return at;")]
    [InlineData("while at < 20 { if at % 2 == 0 { at = next(at); } else { at += 3; } } return at;")]
    [InlineData("let step = fn(value: Int) -> Int { let after = next(value); return after + 1; }; for i in 0..3 { at = step(at); } return at;")]
    public void EveryKindOfLoopExpandsItsCalls(string body)
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at + 5; if after >= 90 { after -= 90; } return after; }
            fn count(start: Int) -> Int { var at = start; {{body}} }
            fn main() -> Void { print(count(4)); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "count"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData("for i in 0..9 { total += step(i); }", "", 4, true)]
    [InlineData("total += step(1);", "", 4, false)]
    [InlineData("for i in 0..9 { total += step(i); }", "for i in 0..2 { value += i; }", 4, false)]
    [InlineData("for i in 0..9 { total += step(i); }", "", 9, false)]
    public void AFunctionWithoutLoopsExpandsTheShortestBodiesWhenALoopRunsIt(string calls, string loop, int additions, bool isExpanded)
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at; {{string.Concat(Enumerable.Repeat("after += at; ", additions))}}return after; }
            fn step(at: Int) -> Int { var value = at; {{loop}} let first = next(value); let second = next(first); return first + second; }
            fn main() -> Void { var total = 0; {{calls}} print(total); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(generated, "step"));
        Assert.Equal(isExpanded ? ["next"] : [], Copies(generated));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ALongFunctionKeepsTheRoomForItsDeepestLoopsAndShortestBodies()
    {
        static string Repeat(string call, int count) => string.Concat(Enumerable.Repeat(call, count));
        var source = $$"""
            fn long(at: Int) -> Int { var after = at; {{Repeat("after += at % 3; ", 7)}}return after; }
            fn short(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(size: Int) -> Int {
                var total = 0;
                for i in 0..size {
                    {{Repeat("total += long(i); ", 16)}}
                    {{Repeat("total += short(i); ", 20)}}
                    for j in 0..size { {{Repeat("total += long(j); ", 6)}} }
                }
                return total;
            }
            fn main() -> Void { print(fill(4)); }
            """;
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "fill");

        Assert.Equal(6, Regex.Count(body, @"long__velaExpanded\("));
        Assert.Equal(16, Regex.Count(body, @"long\("));
        Assert.Equal(20, Regex.Count(body, @"short__velaExpanded\("));
        Assert.Equal(["1:1 True", "2:1 True", "6:18 False"], Report(source));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(60, false)]
    public void TheUsesOfAnOptionTakeMoreRoom(int calls, bool isExpanded)
    {
        // .NET keeps several variables for each one. With as many nodes, 60 calls to other functions would fit.
        var source = $$"""
            fn next(at: Int?) -> Int { var after = 1; if at.has_value { after += at.value; } return after; }
            fn fill(size: Int?) -> Int {
                var total = 0;
                for i in 0..3 { {{string.Concat(Enumerable.Repeat("total += next(size); ", calls))}} }
                return total;
            }
            fn main() -> Void { print(fill(some<Int>(4))); }
            """;

        Assert.Equal(isExpanded ? ["next"] : [], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionThatFillsAMethodByItselfExpandsNothing()
    {
        var source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn fill(size: Int) -> Int {
                var total = 0;
                {{string.Concat(Enumerable.Repeat("total += size % 7; ", 300))}}
                for i in 0..size { total += next(i); }
                return total;
            }
            fn main() -> Void { print(fill(4)); }
            """;

        Assert.Empty(ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
    }

    [Theory]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + walk(depth - 1); }")]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + back(depth); } fn back(depth: Int) -> Int { var left = depth; while left > 5 { left -= 1; } return walk(left - 1); }")]
    [InlineData("interface Step { fn go(depth: Int) -> Int; } class Down() implements Step { fn go(depth: Int) -> Int { return walk(depth - 1); } } fn through(step: Step, depth: Int) -> Int { return step.go(depth); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + through(Down(), depth); }")]
    [InlineData("fn call(action: Fn<(Int), Int>, depth: Int) -> Int { return action(depth); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + call(walk, depth - 1); }")]
    [InlineData("fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } let action = fn() -> Int { return walk(depth - 1); }; return total + action(); }")]
    [InlineData("class Later(action: Fn<(Int), Int>) { fn run(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + action(depth - 1); } } fn walk(depth: Int) -> Int { return Later(walk).run(depth); }")]
    [InlineData("class Node(depth: Int) { value: Int = walk(depth - 1); } fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } let node = Node(depth); return total + node.value; }")]
    [InlineData("class Walker() { fn walk(depth: Int) -> Int { LOOP if depth == 0 { return total; } return total + self.other(depth); } fn other(depth: Int) -> Int { return self.walk(depth - 1); } } fn walk(depth: Int) -> Int { return Walker().walk(depth); }")]
    public void AFunctionThatCanCallItselfExpandsNothing(string functions)
    {
        // A larger frame would reach the end of the stack with fewer calls.
        const string next = "fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }";
        var source = $"{next} {functions.Replace("LOOP", "var total = 0; for i in 0..depth { total += next(i); }", StringComparison.Ordinal)} fn main() -> Void {{ print(walk(6)); }}";
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Empty(Copies(generated));
        Assert.DoesNotContain("__velaExpanded", generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AFunctionThatOnlyRunsARecursiveOneExpandsItsCalls()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(depth: Int) -> Int { if depth == 0 { return 0; } return 1 + walk(depth - 1); }
            fn main() -> Void { var total = 0; for i in 0..9 { total += walk(next(i)); } print(total); }
            """;

        Assert.Equal(["next"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "main"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void ABodyThatIsExpandedCallsTheOthers()
    {
        const string source = """
            fn first(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn second(at: Int) -> Int { let before = first(at); return before + at; }
            fn third(at: Int) -> Int { let before = second(at); return before + at; }
            fn main() -> Void { var total = 0; for i in 0..9 { total += third(i) + second(i); } print(total); }
            """;
        var generated = GeneratedProgram.Generate(source, optimize: true);

        Assert.Equal(["second", "third"], Copies(generated));
        Assert.Equal(["second", "third"], ExpandedIn(generated, "main"));
        Assert.Empty(ExpandedIn(generated, "third"));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void TheScriptExpandsTheCallsOfItsLoops()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            var total = next(3);
            for i in 0..9 { total += next(i); }
            print(total);
            """;
        var body = BodyOf(GeneratedProgram.Generate(source, optimize: true), "__script");

        Assert.Single(Regex.Matches(body, @"next__velaExpanded\("));
        Assert.Single(Regex.Matches(body, @"next\("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AProgramThatIsMeasuredOrKeptSmallCallsEveryFunction()
    {
        VelaCompileOptions[] settings = [new() { Profile = true }, new(Coverage: true), new(DebugHooks: true), new() { Optimize = false }, new() { PrefersSize = true }];

        Assert.All(settings, options => Assert.DoesNotContain(
            "__velaExpanded",
            VelaCompiler.Compile(new SourceText(Program("account.work(i)", Work), "program.vela"), options).GeneratedSource!,
            StringComparison.Ordinal));
    }

    [Fact]
    public void AProfileRaisesTheLimitOfAShortExpressionOnce()
    {
        var sum = string.Join(" + ", Enumerable.Repeat("at % 3", 12));
        var report = new List<string>();
        var generated = VelaCompiler.Compile(
            new SourceText($"fn next(at: Int) -> Int {{ return {sum}; }} fn main() -> Void {{ for i in 0..9 {{ print(next(i)); }} }}", "program.vela"),
            new VelaCompileOptions { HotFunctions = new HashSet<string> { "next" }, OptimizationReport = (_, _, message) => report.Add(message) }).GeneratedSource!;

        Assert.Single(report, static message => message.StartsWith("Profile raised", StringComparison.Ordinal));
        Assert.Empty(Copies(generated));
        Assert.Matches(@"AggressiveInlining\)\]\s+internal static int next\(", generated);
    }

    [Fact]
    public void ANativeLibraryExpandsTheCallsOfItsLoops()
    {
        const string source = """
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            public ffi fn count(size: Int) -> Int { var total = 0; for i in 0..size { total += next(i); } return total; }
            """;
        string Generate(VelaCompileOptions? options) =>
            VelaCompiler.CompileLibrary(new SourceText(source, "library.vela"), "sample", options).Compilation.GeneratedSource!;

        Assert.Equal(["next"], Copies(Generate(null)));
        Assert.Empty(Copies(Generate(new VelaCompileOptions { PrefersSize = true })));
    }

    [Fact]
    public void AnExpandedMethodFailsInItsOwnPlaceAndKeepsWhatItHasDone()
    {
        const string source = """
            class Counter(limit: Int) {
                var total: Int = 2147483600;
                var moves: Int = 0;
                fn add(value: Int) -> Void {
                    self.moves += 1;
                    self.total += value;
                    self.moves += 100 % (limit - self.moves);
                }
            }

            fn fill(counter: Counter, step: Int) -> Void {
                try {
                    for i in 0..100 { counter.add(i * step); }
                } catch VelaRuntimeException error {
                    print(error.message);
                }
                print($"{counter.total} {counter.moves}");
            }

            fn main() -> Void {
                fill(Counter(1000000), 1);
                fill(Counter(1000000), -1);
                fill(Counter(1), 0);
            }
            """;

        Assert.Equal(["add"], ExpandedIn(GeneratedProgram.Generate(source, optimize: true), "fill"));
        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains("program.vela:6:", output, StringComparison.Ordinal);
        Assert.Contains("program.vela:7:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ATextKeepsTheNamesThatTheCompilerGivesToTheCopies()
    {
        const string text = "a__velaExpanded0_ b__velaExpanded( \u0001 \u00020\u0002";
        const string source = $$"""
            fn next(at: Int) -> Int { var after = at % 5; after += 1; return after; }
            fn walk(depth: Int) -> Int { for i in 0..next(depth) { print(next(i)); } if depth > 0 { print("{{text}}"); return walk(depth - 1); } return depth; }
            fn main() -> Void { for i in 0..2 { print($"{next(i)} {{text}}"); } print(walk(1)); }
            """;

        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains($"\n{text}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains($"\n2 {text}", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void ACopyHasTheLinesOfItsFunction()
    {
        var lines = GeneratedProgram.Generate(Program("account.work(i)", Work), optimize: true).ReplaceLineEndings("\n").Split('\n');
        var function = Array.FindIndex(lines, static line => line.Contains(" work(", StringComparison.Ordinal));
        var copy = Array.FindIndex(lines, static line => line.Contains(" work__velaExpanded(", StringComparison.Ordinal));
        var length = Array.IndexOf(lines, "    }", function) - function + 1;

        // Everything is the same but the name and the hint, which is in the line of the declaration to keep the numbers.
        Assert.StartsWith("#line", lines[function - 1].TrimStart(), StringComparison.Ordinal);
        Assert.Equal(lines[function - 1], lines[copy - 1]);
        Assert.EndsWith(lines[function].Trim(), lines[copy].Replace("__velaExpanded", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(lines[(function + 1)..(function + length)], lines[(copy + 1)..(copy + length)]);
    }

    /// <summary>Returns the places that the optimization report gives for the expansions, and whether each one was made.</summary>
    private static string[] Report(string source)
    {
        var report = new List<string>();
        _ = VelaCompiler.Compile(new SourceText(source, "program.vela"), new VelaCompileOptions
        {
            OptimizationReport = (site, applied, message) =>
            {
                if (message.Contains("xpanded", StringComparison.Ordinal))
                {
                    report.Add($"{site["program.vela:".Length..]} {applied}");
                }
            }
        });
        return [.. report.Order(StringComparer.Ordinal)];
    }

    private static string Program(string call, string method) =>
        Account.Replace("CALL", call, StringComparison.Ordinal).Replace("METHOD", method, StringComparison.Ordinal);

    /// <summary>Returns the functions that have a copy that .NET expands.</summary>
    private static string[] Copies(string generated) => [.. CopyDeclaration().Matches(generated).Select(static match => match.Groups[1].Value)];

    /// <summary>Returns the functions whose copies another function calls.</summary>
    private static string[] ExpandedIn(string generated, string function) =>
        [.. CopyCall().Matches(BodyOf(generated, function)).Select(static match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];

    private static string BodyOf(string generated, string function)
    {
        var match = Regex.Match(generated, $@"^    (?:public|internal|private) [^\n]* {function}\([^\n]*\n    {{.*?^    }}\r?$", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(match.Success, generated);
        return match.Value;
    }

    [GeneratedRegex(@"AggressiveInlining\)\] [^(]*?(\w+)__velaExpanded")]
    private static partial Regex CopyDeclaration();

    [GeneratedRegex(@"(\w+)__velaExpanded[<(]")]
    private static partial Regex CopyCall();
}
