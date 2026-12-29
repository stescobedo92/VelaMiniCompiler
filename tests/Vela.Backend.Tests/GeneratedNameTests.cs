using System.Runtime.InteropServices;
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

    /// <summary>A variable does not hide a function: a call finds the function.</summary>
    [Theory]
    [InlineData("for twice in [4, 2] { print(twice); print(twice(3)); }", "4 6 2 6")]
    [InlineData("for twice in 0..2 { print(twice(twice)); }", "0 2")]
    [InlineData("for (twice, other) in [(1, 2), (3, 4)] { print(twice + other); print(twice(3)); }", "3 6 7 6")]
    [InlineData("print(use(5)); print(use());", "11 9")]
    [InlineData("print(Room(2).add(5));", "13")]
    [InlineData("let work = fn(twice: Int) -> Int { return twice(3) + twice; }; print(work(1));", "7")]
    [InlineData("try { print([1][3]); } catch VelaRuntimeException twice { print(twice.message == \"\"); print(twice(3)); }", "False 6")]
    [InlineData("match Shape.Square(4) { case Square(twice) { print(twice(3) + twice); } case Empty { } }", "10")]
    [InlineData("print(match Shape.Square(4) { case Square(twice) => twice(twice), case Empty => 0 });", "8")]
    [InlineData("let twice = 4; print(twice(3) + twice);", "10")]
    [InlineData("let (twice, other) = (4, 1); print(twice(3) + twice + other);", "11")]
    [InlineData("for lock in 0..2 { print(lock(lock)); }", "1 2")]
    [InlineData("print(down(4));", "4")]
    [InlineData("for Task in 1..3 { print(Task(Task)); }", "5 10")]
    [InlineData("for item in [1, 2] { let twice = item + 1; print(twice(twice)); }", "4 6")]
    public void AVariableCanHaveTheNameOfAFunction(string statements, string expected) =>
        Assert.Equal(expected, Lines("""
            enum Shape { Square(size: Int), Empty }
            class Room(base: Int) { fn add(twice: Int) -> Int { return twice(3) + twice + base; } }
            fn twice(x: Int) -> Int { var sum = 0; for i in 0..2 { sum += x; } return sum; }
            fn lock(x: Int) -> Int { var sum = 1; for i in 0..x { sum += i + 1; } return sum; }
            fn Task(x: Int) -> Int { var sum = 0; for i in 0..5 { sum += x; } return sum; }
            fn down(down: Int) -> Int { if down <= 0 { return 0; } return down(down - 1) + 1; }
            fn use(twice: Int = 2, other: Int = twice + 1) -> Int { return if twice == 2 { twice(3) + other } else { twice(3) + twice }; }

            """ + "fn main() -> Void { " + statements + " }"));

    /// <summary>A default value is written at the call, where a variable can have the name of the function that it uses.</summary>
    [Theory]
    [InlineData("print(run(fn(x: Int) -> Int { return 100; }));", "106")]
    [InlineData("for twice in 1..3 { print(apply(twice)); }", "2 4")]
    [InlineData("for twice in 1..3 { print(add(twice)); }", "11 12")]
    [InlineData("for twice in 1..3 { let f: Fn<(Int), Int> = Tool().get(); print(f(twice)); }", "2 4")]
    public void AVariableDoesNotHideTheFunctionOfADefaultValue(string statements, string expected) =>
        Assert.Equal(expected, Lines("""
            fn twice(x: Int) -> Int { var sum = 0; for i in 0..2 { sum += x; } return sum; }
            fn apply(x: Int, f: Fn<(Int), Int> = twice) -> Int { return f(x); }
            fn add(x: Int, y: Int = twice(5)) -> Int { return x + y; }
            fn run(twice: Fn<(Int), Int>) -> Int { return apply(3) + twice(0); }
            class Tool() { fn get() -> Fn<(Int), Int> { return twice; } }

            """ + "fn main() -> Void { " + statements + " }"));

    [Theory]
    [InlineData("System")]
    [InlineData("Clone")]
    [InlineData("Task")]
    [InlineData("__velaCallArg0")]
    public void AnArgumentCanNameAFieldOrAParameterWithAnyName(string name)
    {
        // A record cannot have a field called Clone.
        var field = name == "Clone" ? "Copy" : name;
        Assert.Equal("1 2 1 2 1 2 1 2 1 2", Lines($$"""
            record R { {{field}}: Int; n: Int; }
            struct S { {{name}}: Int; n: Int; }
            enum E { None, Some({{name}}: Int, n: Int) }
            class C({{name}}: Int, n: Int) { fn show() -> Void { print({{name}}); print(n); } }
            fn show({{name}}: Int, n: Int) -> Void { print({{name}}); print(n); }
            fn main() -> Void {
                let r = R(n: 2, {{field}}: 1); print(r.{{field}}); print(r.n);
                let s = S(n: 2, {{name}}: 1); print(s.{{name}}); print(s.n);
                match E.Some(n: 2, {{name}}: 1) { case Some(a, b) { print(a); print(b); } case None { } }
                C(n: 2, {{name}}: 1).show();
                show(n: 2, {{name}}: 1);
            }
            """));
    }

    /// <summary>These types have another name in C#, which a program does not show.</summary>
    [Fact]
    public void ATypeShowsItsOwnName() => Assert.Equal(
        "Vela.Generated.Clone|Vela.Generated.Plain|Vela.Generated.Task`1[System.Int32]|<Vela.Generated.System>|Cannot unbox value of type 'Clone' as 'Int32'.|Cannot unbox value of type 'Int32' as 'System'.",
        string.Join('|', GeneratedProgram.RunBothWays("""
            class Clone(x: Int) { }
            class Plain(x: Int) { }
            class Task<T>(x: T) { }
            struct System { x: Int; }
            fn main() -> Void {
                print(Clone(1));
                print(Plain(1));
                print(Task(1));
                print($"<{System(1)}>");
                let object: Any = Clone(1);
                try { print(unbox<Int>(object)); } catch VelaRuntimeException error { print(error.message); }
                let number: Any = 1;
                try { print(unbox<System>(number).x); } catch VelaRuntimeException error { print(error.message); }
            }
            """).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Split(" (program.vela")[0])));

    /// <summary>The library exports the function of the program, not a member of every type with the same name.</summary>
    [Theory]
    [InlineData("", "Equals")]
    [InlineData("", "ReferenceEquals")]
    [InlineData("", "System")]
    [InlineData("", "Task")]
    [InlineData("", "add")]
    [InlineData("module sample;", "add")]
    [InlineData("", "add", "Program")]
    public void ALibraryExportsTheFunctionWithTheName(string module, string name, string parameter = "a")
    {
        var exports = GeneratedProgram.Exports($"{module} public ffi fn {name}({parameter}: Int, b: Int) -> Int {{ return {parameter} * 10 + b; }}", "sample");
        Assert.Equal(12, Marshal.GetDelegateForFunctionPointer<Export>(exports[$"vela_sample_{name}"])(1, 2));
    }

    [Fact]
    public void AnExportCanHaveAParameterCalledResult() => _ = Assert.Contains("vela_sample_join", GeneratedProgram.Exports(
        "public ffi fn join(result: Text, VelaAbiCodec: Array<Int>, VelaAbiStatus: Int) -> Text { return $\"{result}{VelaAbiCodec[0]}{VelaAbiStatus}\"; }", "sample"));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Export(int a, int b);

    /// <summary>Every type of C# has members with some of these names, and a record has others.</summary>
    [Theory]
    [InlineData("System")]
    [InlineData("Equals")]
    [InlineData("ReferenceEquals")]
    [InlineData("GetHashCode")]
    [InlineData("GetType")]
    [InlineData("ToString")]
    [InlineData("Finalize")]
    [InlineData("MemberwiseClone")]
    [InlineData("Deconstruct")]
    [InlineData("PrintMembers")]
    [InlineData("EqualityContract")]
    [InlineData("Clone")]
    [InlineData("__VelaCase")]
    [InlineData("__velaRangeEnd0")]
    public void ADeclarationCanHaveTheNameOfAMemberOfEveryType(string name)
    {
        Assert.Equal($"{name} {{ x = 3 }} True {name} {{ x = 4 }}", Lines(
            $"record {name} {{ x: Int; }} fn main() -> Void {{ let a = {name}(3); print(a); print(a == {name}(3)); print(a with {{ x: 4 }}); }}"));
        Assert.Equal("5", Lines($"struct {name} {{ var x: Int; }} fn main() -> Void {{ var a = {name}(3); a.x += 2; print(a.x); }}"));
        Assert.Equal("4", Lines($"class {name}(x: Int) {{ fn next() -> Int {{ return x + 1; }} }} fn main() -> Void {{ print({name}(3).next()); }}"));
        Assert.Equal("3", Lines($"interface {name} {{ fn x() -> Int; }} class A() implements {name} {{ fn x() -> Int {{ return 3; }} }} fn main() -> Void {{ let a: {name} = A(); print(a.x()); }}"));
        Assert.Equal("Full(x: 3) 3", Lines($"enum {name} {{ Empty, Full(x: Int) }} fn main() -> Void {{ let a = {name}.Full(3); print(a); print(match a {{ case Full(x) => x, case Empty => 0 }}); }}"));
        Assert.Equal("7", Lines($"fn {name}(a: Any, b: Any) -> Int {{ return 7; }} fn main() -> Void {{ print({name}(1, 2)); }}"));
        Assert.Equal("7", Lines($"fn {name}() -> Int {{ return 7; }} fn main() -> Void {{ print({name}()); }}"));
        Assert.Equal("1 3 5", Lines($"fn main() -> Void {{ let list = [1, 3, 5]; for i in 0..list.count {{ let {name} = list[i]; print({name}); }} }}"));
    }

    [Fact]
    public void AMemberAndATypeParameterCanHaveTheNameSystem() => Assert.Equal("4 6 [6, 12, 20, 30] System System(x: 4) R { System = 1 }", Lines("""
        fn same<System>(value: System) -> System { return value; }
        enum Theme { Light, Dark, System }
        enum Source { None, System(x: Int) }
        record R { System: Int; }
        class Table() {
            fn System(value: Int) -> Int { return value / 2 + 1; }
            fn both(value: Int) -> Int { return self.System(value) * 2; }
            fn rows(a: Array<Double>, b: Array<Double>) -> Void {
                for turn in 0..2 { for i in 0..a.length { b[i] = a[i] * a[i] + a[i] * 1.0; } }
                for i in 0..a.length { a[i] = b[i]; }
            }
        }
        fn main() -> Void {
            let table = Table();
            print(same(4));
            print(table.both(4));
            let a = Array<Double>(4);
            for i in 0..4 { a[i] = Double(i + 2); }
            table.rows(a, Array<Double>(4));
            print($"[{a[0]}, {a[1]}, {a[2]}, {a[3]}]");
            print(Theme.System);
            print(Source.System(4));
            print(R(1));
        }
        """));

    [Theory]
    [InlineData("Equals")]
    [InlineData("ReferenceEquals")]
    public void AMethodCannotReplaceTheOneThatComparesTwoValues(string name)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"class A() {{ fn {name}(a: Any, b: Any) -> Bool {{ return true; }} }} fn main() -> Void {{ }}", "members.vela"));
        var diagnostic = Assert.Single(compilation.Diagnostics);
        Assert.Equal(("VEL3000", $"'{name}' cannot be a method of 'A' that receives two values of type 'Any'."), (diagnostic.Code, diagnostic.Message));
        Assert.Equal("True", Lines($"class A() {{ fn {name}(a: Int, b: Any) -> Bool {{ return true; }} }} fn main() -> Void {{ print(A().{name}(1, 2)); }}"));
    }

    [Fact]
    public void AFunctionCanHaveTheNameScript() => Assert.Equal("32", Lines("""
        fn script(items: List<Int>) -> Int { return items.map(fn(x: Int) -> Int { return x + 1; }).sum(); }
        var items = [1, 2, 3];
        items.append(4);
        print(items.map(fn(x: Int) -> Int { return x + 2; }).sum() + script(items));
        """));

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

    private static string Lines(string program) =>
        string.Join(' ', GeneratedProgram.RunBothWays(program).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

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
