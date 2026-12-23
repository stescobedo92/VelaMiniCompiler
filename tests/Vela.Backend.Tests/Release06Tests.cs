using Vela.Backend.Portable;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class Release06Tests
{
    [Fact]
    public void ChangedOffsetsPreserveUnrelatedCodeAndInvalidateTransitiveUsers()
    {
        var cache = new VelaSyntaxCache();
        var options = new VelaCompileOptions { SyntaxCache = cache };
        VelaSourceDocument[] inputs =
        [
            new(new SourceText("module pricing; public fn amount() -> Int { let value = 8; return value; }", "rate.vela"), "pricing"),
            new(new SourceText("include pricing; fn result() -> Int { return pricing.amount(); }", "calc.vela")),
            new(new SourceText("fn stable() -> Int { var i = 0; while i < 8 { i = i + 1; } return i; }", "stable.vela")),
            new(new SourceText("fn main() -> Int { return result(); }", "main.vela"))
        ];
        var clean = VelaCompiler.Compile(inputs, options: options);
        Assert.False(clean.HasErrors, string.Join(", ", clean.Diagnostics.Select(d => d.Message)));
        inputs[0] = new(new SourceText("module pricing; public fn amount() -> Int { let value = 128; return value; }", "rate.vela"), "pricing");
        var edited = VelaCompiler.Compile(inputs, options: options);
        Assert.False(edited.HasErrors);
        Assert.Equal(3, cache.ReusedFunctions);
        Assert.Equal(VelaCompiler.Compile(inputs).GeneratedSource, edited.GeneratedSource);
        inputs[0] = new(new SourceText("module pricing; public fn amount() -> Bool { return true; }", "rate.vela"), "pricing");
        var invalid = VelaCompiler.Compile(inputs, options: options);
        Assert.True(invalid.HasErrors);
        Assert.Equal(VelaCompiler.Compile(inputs).Diagnostics, invalid.Diagnostics);
    }

    [Theory]
    [InlineData("SELECT id, title FROM missing WHERE id = $1")]
    [InlineData("SELECT id, unknown FROM tickets WHERE id = $1")]
    [InlineData("SELECT title AS id, id AS title FROM tickets WHERE id = $1")]
    [InlineData("SELECT id, title FROM tickets WHERE title = $1")]
    [InlineData("SELECT id, title FROM tickets WHERE id = $2")]
    [InlineData("SELECT id, title FROM tickets WHERE id = $1; DELETE FROM tickets")]
    [InlineData("SELECT id FROM tickets WHERE id = $1")]
    [InlineData("SELECT id, title FROM tickets WHERE id = $1 GROUP BY id")]
    [InlineData("SELECT id, title FROM tickets WHERE id = $1 AND id > $0")]
    public void RejectsInvalidQueriesBeforeOpeningADatabase(string sql)
    {
        var result = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.sqlite as db;
            @table("tickets") record Ticket { id: Int; title: Text; }
            record Key { id: Int; }
            fn main() -> Void {
                let c = db.open(":memory:");
                print(db.query_checked<Ticket>(c, "{{sql}}", Key(1)).count);
            }
            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3047");
        Assert.Null(result.GeneratedSource);
    }

    [Theory]
    [InlineData("public fn f(n: Int) -> Int { n = 1; return n; }")]
    [InlineData("public fn f(n: Bool) -> Int { if n { return 1; } }")]
    [InlineData("public fn f(n: Int) -> Bool { return n && true; }")]
    [InlineData("public fn f(n: Int) -> Int { return absent(n); }")]
    [InlineData("public fn f(n: Double) -> Double { return n % n; }")]
    [InlineData("public fn f(n: Int) -> Int { break; return n; }")]
    public void RejectsIllTypedPortablePrograms(string text)
    {
        var tree = VelaParser.Parse(new SourceText(text));
        Assert.Empty(tree.Diagnostics);
        Assert.Throws<NotSupportedException>(() => VelaPortable.Emit(tree.Root));
    }

    [Fact]
    public void InstrumentationIsOptInAndDistinguishesMethods()
    {
        var source = new SourceText("record A { n: Int; fn get() -> Int { return 1; } } fn main() -> Int { return A(2).get(); }");
        var normal = VelaCompiler.Compile(source);
        var measured = VelaCompiler.Compile(source, new VelaCompileOptions { Profile = true });
        Assert.DoesNotContain("VelaProfiler", normal.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaProfiler.Enter(\"A.get\")", measured.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaProfiler.Enter(\"main\")", measured.GeneratedSource, StringComparison.Ordinal);
    }
}
