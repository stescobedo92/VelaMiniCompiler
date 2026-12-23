using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Expressions that a program writes as a statement.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class StatementTests
{
    [Fact]
    public async Task TheResultOfACallCanBeIgnored()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Point { x: Int; }
            enum Shape { Circle(radius: Int), Empty }
            class Log() { fn add(text: Text) -> Log { print(text); return self; } }
            fn next(x: Int) -> Int { print(x); return x + 1; }
            fn largest<T: Numeric>(a: T, b: T) -> T { return if a > b { a } else { b }; }
            async fn wait(x: Int) -> Int { print(x); return x; }
            fn start() -> Void { wait(9); }
            async fn main() -> Void {
                next(1);
                (next(2));
                Log().add("a").add("b");
                Point(1);
                Shape.Circle(1);
                largest(1, 2);
                some<Int>(1);
                [next][0](3);
                await wait(4);
                let _ = wait(5);
                start();
                let each = fn(_: Int) -> Void { next(6); };
                each(0);
                let numbers = HashMap<Text, Int>();
                numbers.try_get("a");
                numbers.contains("a");
            }
            """);
        Assert.Equal(["1", "2", "a", "b", "3", "4", "5", "9", "6"], lines);
    }

    [Theory]
    [InlineData("let x = 1; x;")]
    [InlineData("1 + 2;")]
    [InlineData("let x = 1; x == 2;")]
    [InlineData("\"text\";")]
    [InlineData("[1, 2];")]
    [InlineData("Point(1).x;")]
    [InlineData("Shape.Empty;")]
    [InlineData("(1, 2);")]
    public void AValueThatNobodyUsesIsAnError(string statements)
    {
        var compilation = VelaCompiler.Compile(new SourceText(
            $$"""record Point { x: Int; } enum Shape { Circle(radius: Int), Empty } fn main() -> Void { {{statements}} }""", "value.vela"));
        Assert.Equal("VEL3053", Assert.Single(compilation.Diagnostics, static item => item.Severity == Core.Diagnostics.DiagnosticSeverity.Error).Code);
    }

    [Fact]
    public void AnAsyncFunctionWaitsForItsCalls()
    {
        var compilation = VelaCompiler.Compile(new SourceText(
            "async fn save() -> Void { } async fn main() -> Void { save(); }", "await.vela"));
        var error = Assert.Single(compilation.Diagnostics);
        Assert.Equal("VEL3053", error.Code);
        Assert.Contains("await", error.Help, StringComparison.Ordinal);
    }
}
