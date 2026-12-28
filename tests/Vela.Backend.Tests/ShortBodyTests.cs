using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class ShortBodyTests
{
    private const string Hint = "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";

    // The parts of the class that every method below uses.
    private const string Account = """
        class Account(owner: Int) {
            private var balance: Long = 0L;
            private var moves: Int = 0;
            private var price: Decimal = 1.0m;
            private var next: Account? = nil;
            private names: List<Text> = List<Text>();
            fn plus(value: Int) -> Int { return value + owner; }
            METHOD
        }
        fn main() -> Void { }
        """;

    [Theory]
    [InlineData("fn work(amount: Int) -> Void { self.balance += Long(amount); self.moves += 1; }")]
    [InlineData("fn work(amount: Int) -> Bool { if Long(amount) > self.balance { return false; } self.balance -= Long(amount); return true; }")]
    [InlineData("fn work(amount: Int) -> Int { var left = amount - 1; if left < 0 { left = 0; } else { left += owner; } return left; }")]
    [InlineData("fn work(other: Account) -> Void { other.next = self.next; self.next = some<Account>(other); }")]
    [InlineData("fn work(name: Text) -> Void { self.names.append(name); self.moves += 1; }")]
    [InlineData("fn work(amount: Int) -> Int { self.moves += 1; return self.plus(amount); }")]
    [InlineData("fn work(other: Account) -> Int { self.moves += 1; return other.work(self); }")]
    public void AShortMethodOfSeveralStatementsIsExpanded(string method) => Assert.True(HasHint(method));

    [Theory]
    [InlineData("fn work(amount: Int) -> Void { for i in 0..amount { self.moves += i; } }")]
    [InlineData("fn work(amount: Int) -> Void { while self.moves < amount { self.moves += 1; } }")]
    [InlineData("fn work(amount: Int) -> Void { try { self.moves += amount; } catch VelaRuntimeException error { self.moves = 0; } }")]
    [InlineData("fn work(amount: Int) -> Void { defer self.plus(1); self.moves += amount; }")]
    [InlineData("fn work(amount: Int) -> Fn<(Int), Int> { self.moves += 1; return fn(value: Int) -> Int { return value + amount; }; }")]
    [InlineData("async fn work(amount: Int) -> Int { self.moves += 1; return amount; }")]
    [InlineData("fn work(amount: Int) -> Text { self.moves += 1; return $\"{amount} {self.moves}\"; }")]
    [InlineData("fn work(amount: Int) -> List<Int> { self.moves += 1; return [amount, self.moves]; }")]
    [InlineData("fn work(amount: Int) -> Int { let first = self.plus(amount); return first + self.plus(first); }")]
    [InlineData("fn work(amount: Int) -> Int { if amount == 0 { return 0; } return self.work(amount - 1); }")]
    [InlineData("fn work(amount: Int) -> Void { self.price += 1.5m; self.moves += amount; }")]
    [InlineData("fn work(amount: Decimal) -> Void { let before = self.price; self.price = amount; self.moves += 1; }")]
    public void AMethodThatWouldNotGainIsNotExpanded(string method) => Assert.False(HasHint(method));

    [Theory]
    [InlineData(4, true)]
    [InlineData(12, false)]
    public void ALongMethodIsNotExpanded(int statements, bool isShort) =>
        Assert.Equal(isShort, HasHint($"fn work(amount: Int) -> Void {{ {string.Concat(Enumerable.Repeat("self.moves += amount; ", statements))}}}"));

    [Fact]
    public void AShortFunctionOfSeveralStatementsIsExpanded()
    {
        const string source = """
            fn wrap(at: Int, step: Int, size: Int) -> Int {
                var next = at + step;
                if next >= size { next -= size; }
                return next;
            }

            fn main() -> Void {
                var at = 0;
                for i in 0..100 { at = wrap(at, i, 13); }
                print(at);
            }
            """;

        Assert.True(HasHint(GeneratedProgram.Generate(source, optimize: true), "int wrap("));
        Assert.False(HasHint(GeneratedProgram.Generate(source, optimize: false), "int wrap("));
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AnInstrumentedProgramCallsEveryFunction()
    {
        var source = Account.Replace("METHOD", "fn work(amount: Int) -> Void { self.balance += Long(amount); self.moves += 1; }", StringComparison.Ordinal);
        VelaCompileOptions[] instrumented = [new() { Profile = true }, new(Coverage: true), new(DebugHooks: true)];
        Assert.All(instrumented, options => Assert.DoesNotContain(Hint, VelaCompiler.Compile(new SourceText(source, "program.vela"), options).GeneratedSource!, StringComparison.Ordinal));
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

        var output = GeneratedProgram.RunBothWays(source);
        Assert.Contains("program.vela:6:", output, StringComparison.Ordinal);
        Assert.Contains("program.vela:7:", output, StringComparison.Ordinal);
    }

    /// <summary>Whether the method named <c>work</c> asks .NET to expand its calls.</summary>
    private static bool HasHint(string method) =>
        HasHint(GeneratedProgram.Generate(Account.Replace("METHOD", method, StringComparison.Ordinal), optimize: true), " work(");

    private static bool HasHint(string generated, string declaration)
    {
        var lines = generated.ReplaceLineEndings("\n").Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains(declaration, StringComparison.Ordinal) && !text.EndsWith(';'));
        Assert.True(line > 0, generated);
        return lines[line - 1].Trim() == Hint;
    }
}
