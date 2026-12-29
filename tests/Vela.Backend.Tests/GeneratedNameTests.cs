using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Names of a program that the generated C# also uses for something else.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class GeneratedNameTests
{
    [Fact]
    public async Task FunctionsVariablesAndParametersCanHaveTheNameOfAHostType()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            class Holder(Task: Int, Option: Int? = nil) { fn sum() -> Int { return if Option.has_value { Task + Option.value } else { Task }; } }
            fn Main() -> Int { return 7; }
            fn Console(Task: Int, Object: Text = "x") -> Text { return $"{Task}{Object}"; }
            fn Math<T>(value: T) -> T { return value; }
            async fn Program(Func: Int) -> Int { return Func; }
            async fn main() -> Void {
                print(Main());
                print(Console(1));
                print(Console(Object: "y", Task: 2));
                let apply: Fn<(Int), Int> = Math;
                print(apply(3) + await Program(4));
                let Console = 5;
                var Task = 6;
                Task += Console;
                let Option: Int? = some<Int>(Task);
                print(Option.value);
                for Convert in [8] { print(fn(Array: Int) -> Int { return Array + Convert; }(1)); }
                print(Holder(Option: some<Int>(1), Task: 1).sum());
            }
            """);
        Assert.Equal(["7", "1x", "2y", "7", "11", "9", "2"], lines);
    }

    /// <summary>The compiler writes copies of a small recursive function, with another name in each one.</summary>
    [Fact]
    public void ARecursiveFunctionKeepsTheNamesAndTheTextsOfTheProgram()
    {
        const string text = "[__velaSelfCall \u0001\u0002 __velaSelfName]";
        const string source = $$"""
            fn __velaSelfCall(n: Int) -> Int { return 100 + n; }
            fn __velaSelfName(n: Int) -> Int { return 200 + n; }
            fn calls(n: Int) -> Int {
                if n < 2 { return __velaSelfCall(n) + __velaSelfName(n); }
                return calls(n - 1) + calls(n - 2);
            }
            fn texts(n: Int) -> Text {
                if n < 2 { return "{{text}}"; }
                return texts(n - 1) + texts(n - 2);
            }
            fn main() -> Void { print(calls(2)); print(texts(2)); }
            """;

        foreach (var optimize in new[] { false, true })
        {
            Assert.Equal(["602", text + text], GeneratedProgram.Run(source, optimize).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.TrimEnd('\r')));
        }
    }

    [Fact]
    public async Task NamesCanBeCSharpKeywords()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record object { string: Text; delegate: Int; }
            class event(base: Int) { var lock: Int = base; fn new(params: Int) -> Int { return self.lock + params; } }
            enum namespace { internal_, char(value: Int) }
            fn void(int: Int, out: Text = "x") -> Text { return $"{int}{out}"; }
            fn main() -> Void {
                let static = object("s", 1);
                print(static.string);
                let checked = event(2);
                print(checked.new(params: 3));
                print(void(out: "y", int: 1));
                let decimal: namespace = namespace.char(4);
                print(match decimal { case char(value) => value, case internal_ => 0 });
            }
            """);
        Assert.Equal(["s", "5", "1y", "4"], lines);
    }

    [Fact]
    public async Task AMemberCanHaveTheNameOfItsType()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            record Token { Token: Text; size: Int; fn show() -> Text { return $"{self.Token}/{self.size}"; } }
            record Path { text: Text; fn Path() -> Path { return self with { text: "/" }; } }
            class Counter(start: Int) { var Counter: Int = start; fn add() -> Counter { self.Counter += 1; return self; } }
            class Job<T>(value: T) { fn Job() -> T { return value; } }
            enum Shape { Shape(size: Int), Empty }
            fn main() -> Void {
                let token = Token("a", 2);
                print(token);
                print(token.show());
                print(Path("x").Path().text);
                print(Counter(1).add().Counter);
                print(Job(4).Job());
                print(match Shape.Shape(3) { case Shape(size) => size, case Empty => 0 });
                print(Shape.Shape(3) == Shape.Empty);
            }
            """);
        Assert.Equal(["Token { Token = a, size = 2 }", "a/2", "/", "2", "4", "3", "False"], lines);
    }

    [Theory]
    [InlineData("class A() { var size: Int = 1; fn size() -> Int { return 2; } }", "Duplicate member 'size' in 'A'.")]
    [InlineData("class A() { fn add(x: Int) -> Int { return x; } fn add(x: Text) -> Text { return x; } }", "Duplicate member 'add' in 'A'.")]
    [InlineData("struct A { x: Int; x: Int; }", "Duplicate member 'x' in 'A'.")]
    [InlineData("interface A { fn a() -> Int; fn a() -> Int; }", "Duplicate member 'a' in 'A'.")]
    [InlineData("class A() { fn ToString() -> Int { return 1; } }", "'ToString' cannot be the name of a member of 'A'.")]
    [InlineData("record A { GetType: Int; }", "'GetType' cannot be the name of a member of 'A'.")]
    [InlineData("record A { Clone: Int; }", "'Clone' cannot be the name of a member of 'A'.")]
    [InlineData("enum A { ToString, Other(x: Int) }", "'ToString' cannot be the name of a member of 'A'.")]
    public void AMemberNeedsANameOfItsOwn(string declaration, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(declaration + " fn main() -> Void { }", "members.vela"));
        Assert.Equal(message, Assert.Single(compilation.Diagnostics).Message);
    }

    [Fact]
    public async Task AMethodCanHaveTheNameOfAnInheritedOneWithOtherParameters()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            class A() { fn ToString(x: Int) -> Int { return x; } fn Equals(other: A) -> Bool { return true; } }
            enum E { Equals(x: Int), None }
            fn main() -> Void { print(A().ToString(3)); print(A().Equals(A())); print(E.Equals(1) == E.None); }
            """);
        Assert.Equal(["3", "True", "False"], lines);
    }

    [Theory]
    [InlineData("folder/a b.vela", "folder/a b.vela")]
    [InlineData("C:\\folder\\new.vela", "C:\\folder\\new.vela")]
    [InlineData("a\"b.vela", "a\uFFFDb.vela")]
    [InlineData("a\\\"b.vela", "a\\\uFFFDb.vela")]
    [InlineData("a\nb.vela", "a\uFFFDb.vela")]
    [InlineData("a\rb.vela", "a\uFFFDb.vela")]
    [InlineData("a\u0085b.vela", "a\uFFFDb.vela")]
    [InlineData("a\u2028b.vela", "a\uFFFDb.vela")]
    [InlineData("a\u2029b.vela", "a\uFFFDb.vela")]
    public void ASourceFileCanHaveAnyName(string path, string mapped)
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { let a = [1]; print(a[0]); }", path));
        Assert.Empty(compilation.Diagnostics);

        var tree = CSharpSyntaxTree.ParseText(compilation.GeneratedSource!);
        Assert.Empty(tree.GetDiagnostics());
        var names = tree.GetRoot().DescendantNodes(descendIntoTrivia: true).OfType<LineDirectiveTriviaSyntax>()
            .Select(static directive => directive.File.Text)
            .Where(static name => name.Length > 0);
        Assert.Equal($"\"{mapped}\"", Assert.Single(names));
        Assert.Contains(tree.GetRoot().DescendantTokens(), token => token.Value is string text && text.StartsWith(path + ":", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("C:\\new\\test.vela")]
    [InlineData("a\"b.vela")]
    [InlineData("a\\\"b\\.vela")]
    [InlineData("a\tb\u001B.vela")]
    [InlineData("a\u0085b\u2028c\u2029.vela")]
    public void CoverageCountsTheStatementsOfAFileWithAnyName(string path)
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { let a = 1; print(a); }", path), new VelaCompileOptions(Coverage: true));
        var file = Assert.Single(VelaCoverageAnalyzer.Analyze(compilation.GeneratedSource!, new HashSet<string> { path + ":1:21" }).Files);
        Assert.Equal((path, 2, 1), (file.FilePath, file.TotalStatements, file.CoveredStatements));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATextCanContainAnyEndOfLine(bool optimize) =>
        Assert.Equal("a\u2028b\u2029c\u0085d 1\u2028", GeneratedProgram.Run("""
            fn main() -> Void { let n = 1; print("aLSbPScNLd" + $" {n}LS"); }
            """.Replace("LS", "\u2028", StringComparison.Ordinal).Replace("PS", "\u2029", StringComparison.Ordinal).Replace("NL", "\u0085", StringComparison.Ordinal), optimize).TrimEnd('\r', '\n'));
}
