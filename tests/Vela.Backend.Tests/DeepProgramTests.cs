using Vela.Backend.Portable;
using Vela.Core.Analysis;
using Vela.Core.Formatting;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>
/// The compiler walks the tree with recursion, and a stack overflow ends the process. These programs have the most
/// levels that the parser accepts, and the tests run in threads of the pool, which have the smallest stack.
/// </summary>
public sealed class DeepProgramTests
{
    private const string Declarations = """
        record P { x: Int; }
        class A() {
            fn next() -> A { return self; }
            fn add(x: Int) -> Int { return x; }
        }
        fn f(x: Int) -> Int { return x; }
        fn same<T>(x: T) -> T { return x; }
        fn call(g: Fn<(Int), Int>) -> Int { return g(1); }

        """;

    public static TheoryData<string, string, string, string> Managed => new()
    {
        { "let _x = ", "(", "1", ");" },
        { "let _x = ", "- ", "1", ";" },
        { "let a = 1; let _x = ", "a + ", "a", ";" },
        { "let a = true; let _x = ", "a && ", "a", ";" },
        { "let _x = ", "\"a\" + ", "\"b\"", ";" },
        { "let _x = ", "f(", "1", ");" },
        { "let _x = ", "same(", "1", ");" },
        { "let a = A(); let _x = ", "a.add(", "1", ");" },
        { "var a = 1; ", "a = ", "a", ";" },
        { "var a = 1; let _x = ", "(a = ", "1", ");" },
        { "var a = 1; let _x = ", "f(a = ", "1", ");" },
        { "let a = A(); let _x = a", ".next()", "", ";" },
        { "let _x = ", "call(fn(x: Int) -> Int { return ", "1", "; });" },
        { "let _x = ", "if true { ", "1", " } else { 0 };" },
        { "let _x = ", "match 1 { case 1 => ", "1", ", default => 0 };" },
        { "let _x = ", "(", "1", ", 1);" },
        { "let _x = ", "$\"{", "1", "}\";" },
        { "let p = P(1); let _x = p", " with { x: 2 }", "", ";" },
        { "", "if true { ", "", "}" },
        { "", "while false { ", "", "}" },
        { "", "for i in 0..1 { ", "", "}" },
        { "", "try { ", "", "} finally { }" },
        { "", "match 1 { case 1 { ", "", "} default { } }" },
        { "", "switch 1 { case 1 { ", "", "} default { } }" },
        { "let a = 1; if a == 0 { }", " else if a == 1 { }", "", "" }
    };

    [Theory]
    [MemberData(nameof(Managed))]
    public void TheCompilerReachesTheLimitOfLevels(string before, string open, string middle, string close)
    {
        var source = Deepest(levels =>
        {
            // The end of a statement appears once, after every closing bracket.
            var end = close.EndsWith(';') ? ";" : "";
            var closing = end.Length > 0 ? close[..^1] : close;
            return Declarations + "fn main() -> Void { " + before
                + string.Concat(Enumerable.Repeat(open, levels)) + middle + string.Concat(Enumerable.Repeat(closing, levels)) + end + " }\n";
        });

        var compilation = VelaCompiler.Compile(source);

        Assert.DoesNotContain(compilation.Diagnostics, static item => item.Severity == Core.Diagnostics.DiagnosticSeverity.Error);
        Assert.NotNull(compilation.GeneratedSource);
        _ = VelaLinter.Analyze(compilation.ParseResult.Root);
        Assert.Empty(VelaFormatter.FormatWithDiagnostics(source).Errors);
    }

    [Theory]
    [InlineData("return ", "(", "1", ")", ";")]
    [InlineData("let a = 1; return ", "a + ", "a", "", ";")]
    [InlineData("let a = 1; return ", "f(", "a", ")", ";")]
    [InlineData("let a = true; ", "if a { ", "", "}", " return 0;")]
    [InlineData("let a = true; ", "while a { ", "break;", "}", " return 0;")]
    public void ThePortableCompilerReachesTheLimitOfLevels(string before, string open, string middle, string close, string after)
    {
        var source = Deepest(levels => "fn f(x: Int) -> Int { return x; }\nfn main() -> Int { " + before
            + string.Concat(Enumerable.Repeat(open, levels)) + middle + string.Concat(Enumerable.Repeat(close, levels)) + after + " }\n");

        var module = VelaPortable.Emit(VelaCompiler.Compile(source), executable: true);

        Assert.Contains("define", module.Ir, StringComparison.Ordinal);
    }

    /// <summary>The program with the most repetitions that the parser accepts.</summary>
    private static SourceText Deepest(Func<int, string> write)
    {
        for (var levels = VelaParser.MaxDepth; levels > 0; levels--)
        {
            var source = new SourceText(write(levels), "deep.vela");
            if (VelaParser.Parse(source).Diagnostics.All(static item => item.Code != "P019"))
            {
                return source;
            }
        }

        throw new InvalidOperationException("The parser rejects one level.");
    }
}
