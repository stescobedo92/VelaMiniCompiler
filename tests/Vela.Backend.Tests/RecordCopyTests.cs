using Vela.Core.Diagnostics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class RecordCopyTests
{
    [Fact]
    public async Task ACopyChangesOnlyTheNamedFields()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Point { x: Int; y: Long; name: Text; }
            record Box<T> { value: T; at: Point; }
            fn log(text: Text, value: Int) -> Int { print(text); return value; }
            fn main() -> Int {
                let with = 3;
                let p = Point(1, 2L, "a");
                let q = p with { y: log("y", -6), x: log("x", 5) };
                let r = Box<Int>(7, p) with { value: 8, at: q with { name: "b" }, };
                print($"{p.x} {p.y} {q.x} {q.y} {r.value} {r.at.name} {(p with { name: "c" }).name} {with}");
                if p == (p with { x: 1 }) { print("same"); }
                return 0;
            }
            """);
        Assert.Equal(["y", "x", "1 2 5 -6 8 b c 3", "same"], lines);
    }

    [Fact]
    public async Task AListIsCopiedAndChangedByPosition()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            fn main() -> Int {
                let list = [1, 2, 3];
                let other = list.copy();
                other.insert(0, 9);
                other.insert(4, 10);
                print($"{list.count} {other.count} {other.remove_at(1)} {other[0]} {other[3]}");
                return 0;
            }
            """);
        Assert.Equal(["3 5 1 9 10"], lines);
    }

    [Theory]
    [InlineData("""p with { z: 1 }""", "VEL3009", "has no field 'z'")]
    [InlineData("""p with { x: 1, x: 2 }""", "VEL3000", "more than once")]
    [InlineData("""p with { x: "a" }""", "VEL3002", "expected Int, found Text")]
    [InlineData("""5 with { x: 1 }""", "VEL3002", "'with' copies a record")]
    [InlineData("""p with { x = 1 }""", "P001", "Expected ':', found '='")]
    public void MistakesHaveOneClearMessage(string expression, string code, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(
            $$"""record Point { x: Int; } fn main() -> Void { let p = Point(1); let q = {{expression}}; }""", "copy.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics, static item => item.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }
}
