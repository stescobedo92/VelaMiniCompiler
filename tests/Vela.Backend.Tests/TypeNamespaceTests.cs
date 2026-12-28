using System.Text.RegularExpressions;
using Vela.Core.Formatting;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class TypeNamespaceTests
{
    private const string Sales = """
        module sales;
        public const LABEL = "sale";
        public record Item { id: Int; }
        public enum State { Open, Closed }
        public enum Shape { Dot, Circle(radius: Int) }
        public fn make(id: Int) -> Item { return Item(id); }
        public fn read(item: Item) -> Int { return item.id; }
        """;

    private const string Stock = """
        module stock;
        public const LABEL = "stock";
        public record Item { name: Text; units: Int; }
        public enum State { Open, Empty }
        public enum Shape { Square(side: Int), Line }
        public class Counter(start: Int) { var value: Int = start; fn next() -> Int { self.value = self.value + 1; return self.value; } }
        public fn make(name: Text) -> Item { return Item(name, 2); }
        """;

    private static VelaSourceDocument Unit(string path, string contents, string? package = null) =>
        new(new SourceText(contents, path), package);

    private static VelaCompilation Compile(params string[] units) =>
        VelaCompiler.Compile([.. units.Select((text, index) => Unit($"unit{index}.vela", text))],
            options: new VelaCompileOptions(CollectSemanticModel: true));

    [Fact]
    public async Task ModulesCanDeclareTheSameTypesAndConstants()
    {
        var compilation = Compile(Sales, Stock, """
            include sales as sales;
            include stock as stock;

            record Pair { sold: sales.Item; kept: stock.Item; }

            fn units(items: List<stock.Item>) -> Int {
                var total = 0;
                for item in items { total += item.units; }
                return total;
            }

            fn area(shape: stock.Shape) -> Int {
                return match shape { case Square(side) => side * side, case Line => 0 };
            }

            fn main() -> Void {
                let pair = Pair(sales.Item(7), stock.make("box"));
                print(pair.sold.id);
                print(pair.kept.name);
                print(units([stock.Item("a", 3), pair.kept]));
                print(sales.LABEL + "/" + stock.LABEL);
                let state: stock.State = stock.State.Empty;
                match state { case Open { print("open"); } case Empty { print("empty"); } }
                print(area(stock.Shape.Square(4)));
                let counter = stock.Counter(4);
                print(counter.next());
                let missing: stock.Item? = none<stock.Item>();
                print(missing.has_value);
                print(sales.read(sales.make(9)));
            }
            """);
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(["7", "box", "5", "sale/stock", "empty", "16", "5", "False", "9"], await LanguageFeatureTests.RunAsync(compilation));
    }

    [Fact]
    public void AnUnqualifiedNamePrefersItsOwnModule()
    {
        var compilation = Compile(Sales, """
            module stock;
            include sales;
            public record Item { name: Text; }
            public fn make() -> Item { return Item("own"); }
            """, "include stock; fn main() -> Void { print(stock.make().name); }");
        Assert.Empty(compilation.Diagnostics);
    }

    [Theory]
    [InlineData("fn main() -> Void { let item: Item? = none<Item>(); print(item.has_value); }", "Item")]
    [InlineData("fn main() -> Void { let item = Item(1); print(item.id); }", "Item")]
    [InlineData("fn main() -> Void { print(LABEL); }", "LABEL")]
    public void AmbiguousImportsRequireAnAlias(string program, string name)
    {
        var compilation = Compile(Sales, Stock, "include sales as a; include stock as b;\n" + program);
        var error = compilation.Diagnostics.First(static item => item.Code == "VEL3050");
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        Assert.Contains("a." + name, error.Help, StringComparison.Ordinal);
        Assert.Contains("b." + name, error.Help, StringComparison.Ordinal);
        Assert.Equal("unit2.vela", compilation.MapDiagnostic(error).Source.FilePath);
    }

    [Fact]
    public void PrivateDeclarationsDoNotMakeAnImportAmbiguous()
    {
        var compilation = Compile(
            "module a; private record Item { hidden: Int; } public fn one() -> Int { return Item(1).hidden; }",
            "module b; public record Item { id: Int; }",
            "include a; include b; fn main() -> Void { let item = Item(2); print(item.id + a.one()); }");
        Assert.Empty(compilation.Diagnostics);
    }

    [Theory]
    [InlineData("let x: a.Item? = none<a.Item>(); print(x.has_value);", "VEL3043")]
    [InlineData("print(a.Item(1).hidden);", "VEL3043")]
    [InlineData("let x: a.Missing? = none<a.Missing>(); print(x.has_value);", "VEL3044")]
    [InlineData("print(a.MISSING);", "VEL3044")]
    [InlineData("let x: nowhere.Item? = none<nowhere.Item>(); print(x.has_value);", "VEL3044")]
    public void QualifiedNamesRespectVisibilityAndExistence(string body, string code)
    {
        var compilation = Compile(
            "module a; private record Item { hidden: Int; }",
            "include a; fn main() -> Void { " + body + " }");
        Assert.Contains(compilation.Diagnostics, item => item.Code == code);
    }

    [Fact]
    public void TypesFromDifferentModulesAreNotInterchangeable()
    {
        var compilation = Compile(Sales, Stock,
            "include sales; include stock; fn main() -> Void { print(sales.read(stock.make(\"x\"))); }");
        var error = Assert.Single(compilation.Diagnostics, static item => item.Code == "VEL3002");
        Assert.Contains("sales.Item", error.Message, StringComparison.Ordinal);
        Assert.Contains("stock.Item", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("__t", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondDeclarationInTheSameModuleIsStillRejected()
    {
        var compilation = Compile(Sales, "module sales; public record Item { other: Int; }", "fn main() -> Void {}");
        Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3000" && item.Message.Contains("'Item'", StringComparison.Ordinal));
    }

    [Fact]
    public void UniqueNamesKeepTheirGeneratedIdentity()
    {
        var compilation = Compile(Sales, "include sales; fn main() -> Void { print(Item(1).id); print(sales.Item(2).id); }");
        Assert.Empty(compilation.Diagnostics);
        Assert.Contains("public sealed record Item(int id)", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__t5_", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferencesPointToTheDeclarationInTheirModule()
    {
        var compilation = Compile(Sales, Stock,
            "include sales; include stock; fn main() -> Void { print(stock.make(\"x\").units); print(stock.Item(\"y\", 1).units); }");
        Assert.Empty(compilation.Diagnostics);
        var use = compilation.Source.Text.LastIndexOf("Item(", StringComparison.Ordinal);
        var symbol = compilation.SemanticModel!.FindReference(use)!.Value.Symbol;
        Assert.Equal("Item", symbol.Name);
        Assert.Equal("unit1.vela", compilation.SourceBundle!.GetLocation(symbol.Declaration).FilePath);
    }

    [Fact]
    public void JsonSchemasNameTheModuleOnlyWhenNamesCollide()
    {
        const string program = """
            include sales;
            include vela.core.http as http;
            fn describe(server: HttpServer) -> Void { http.contract<sales.Item>(server, "GET", "/item", 200); }
            fn main() -> Void {}
            """;
        var alone = Compile(Sales, program);
        Assert.Empty(alone.Diagnostics);
        Assert.Contains("\\\"title\\\":\\\"Item\\\"", alone.GeneratedSource, StringComparison.Ordinal);
        var shared = Compile(Sales, Stock, program);
        Assert.Empty(shared.Diagnostics);
        Assert.Contains("\\\"title\\\":\\\"sales.Item\\\"", shared.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PatternsAndDestructuringFollowTheTypeOfTheValue()
    {
        var compilation = Compile(Sales, Stock, """
            include sales as sales;
            include stock as stock;

            fn side(shape: stock.Shape) -> Int {
                match shape {
                    case stock.Shape.Square(side) { return side; }
                    case stock.Shape.Line { return 0; }
                }
            }

            fn radius(shape: sales.Shape) -> Int {
                return match shape { case Shape.Circle(radius) => radius, case sales.Shape.Dot => -1 };
            }

            fn describe(state: sales.State) -> Text {
                return match state { case sales.State.Open => "open", case Closed => "closed" };
            }

            fn main() -> Void {
                let Item { name, units } = stock.make("box");
                print(name); print(units);
                print(side(stock.Shape.Square(3)) + side(stock.Shape.Line));
                print(radius(sales.Shape.Circle(8)) + radius(sales.Shape.Dot));
                print(describe(sales.State.Closed));
                print(sales.make(5));
            }
            """);
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(["box", "2", "3", "7", "closed", "Item { id = 5 }"], await LanguageFeatureTests.RunAsync(compilation));
    }

    [Fact]
    public void APatternCannotNameTheEnumOfAnotherModule()
    {
        var compilation = Compile(Sales, Stock, """
            include sales; include stock;
            fn f(shape: stock.Shape) -> Int { return match shape { case sales.Shape.Square(side) => side, case Line => 0 }; }
            fn main() -> Void { print(f(stock.Shape.Line)); }
            """);
        Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3024");
    }

    [Fact]
    public void InterfacesAndConstraintsCanBeQualified()
    {
        var compilation = Compile(
            "module a; public interface Named { fn name() -> Text; }",
            "module b; public interface Named { fn label() -> Text; }",
            """
            include a; include b;
            class User(value: Text) implements a.Named, b.Named { fn name() -> Text { return value; } fn label() -> Text { return value; } }
            fn show<T: b.Named>(item: T) -> Text { return item.label(); }
            fn main() -> Void { print(show(User("x"))); }
            """);
        Assert.Empty(compilation.Diagnostics);
    }

    [Fact]
    public void OwnershipAcceptsQualifiedConstructors()
    {
        var compilation = Compile(Sales, Stock, """
            include sales; include stock;
            include vela.core.ownership as mem;
            fn main() -> Void { let item = mem.own(stock.Item("a", 1)); let view = mem.borrow(item); print(view.units); }
            """);
        Assert.Empty(compilation.Diagnostics);
    }

    [Fact]
    public async Task ATypeCanReuseABuiltInNameInsideItsModule()
    {
        var compilation = Compile("module calendar; public record Date { year: Int; } public fn next(date: Date) -> Date { return Date(date.year + 1); }", """
            include calendar;
            record Uuid { value: Int; }
            fn year(date: calendar.Date) -> Int { return date.year; }
            fn parse(value: Date) -> Date { return value; }
            fn main() -> Void { let id: Uuid = Uuid(7); print(year(calendar.next(calendar.Date(2026)))); print(id); }
            """);
        Assert.Empty(compilation.Diagnostics);
        Assert.Contains("DateOnly parse(global::System.DateOnly", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal(["2027", "Uuid { value = 7 }"], await LanguageFeatureTests.RunAsync(compilation));
    }

    [Fact]
    public async Task ATypeCanHaveTheNameOfATypeThatTheGeneratedCodeUses()
    {
        var compilation = Compile("module work; public record Task { id: Int; } public enum Action { Stop, Run(task: Task) } public record Program { name: Text; }", """
            include work;
            include vela.core.json as json;
            record VelaJson { text: Text; }
            record Console { lines: Int; }
            class Func(size: Int) { var size: Int = size; }
            interface Type { fn name() -> Text; }
            fn describe(action: Action) -> Text {
                return match action { case Stop => "stop", case Run(task) => $"run {task.id}" };
            }
            async fn wait(task: Task) -> Task { return task; }
            async fn finish() -> Void { print(await wait(Task(3))); }
            async fn main() -> Int {
                await finish();
                let create: Fn<(Task), Action> = Action.Run;
                print(describe(create(Task(4))));
                print(describe(Action.Stop));
                print(json.serialize(VelaJson("a")));
                print(json.deserialize<Program>("{\"name\":\"b\"}").value.name);
                print(Console(1).lines + Func(2).size);
                return 0;
            }
            """);
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(["Task { id = 3 }", "run 4", "stop", "{\"text\":\"a\"}", "b", "3"], await LanguageFeatureTests.RunAsync(compilation));
    }

    [Fact]
    public void AMemberCanHaveTheNameOfATypeThatTheGeneratedCodeUses() => Assert.Equal(
        "shown 4 Err(small) row 1",
        string.Join(' ', GeneratedProgram.RunBothWays("""
            class Screen(start: Int) {
                Console: Int = start;
                Option: Text = "a";
                Result: Int = 1;
                Contract: Int = 2;
                fn show(value: Int) -> Int? {
                    print("shown");
                    assert value > 0, "positive";
                    return some<Int>(value);
                }
                fn check(value: Int) -> Result<Int, Text> {
                    if value > 0 { return ok<Int, Text>(value); }
                    return err<Int, Text>("small");
                }
            }
            record Row {
                Console: Int;
                Option: Int;
                fn show() -> Int? { print("row"); return some<Int>(1); }
            }
            fn main() -> Void {
                let screen = Screen(3);
                print(screen.show(1).value + screen.Console);
                print(screen.check(0));
                print(Row(1, 2).show().value);
            }
            """).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')));

    [Fact]
    public void AMessageShowsTheNameThatTheSourceUses()
    {
        var compilation = Compile("record Task { id: Int; } fn main() -> Void { let task: Task = 1; print(task.name); }");
        Assert.Contains("expected Task", compilation.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("'Task'", compilation.Diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HostNamesUsedByViewsAndAllocationReportsRemainValidInVela()
    {
        var output = GeneratedProgram.RunBothWays("""
            record Lazy { value: Int; }
            fn read(Memory: Lazy) -> Int { return Memory.value; }
            fn main() -> Void {
                let Memory = Lazy(42);
                print(read(Memory: Memory));
            }
            """);
        Assert.Equal("42", output.Trim());
    }

    [Fact]
    public void EveryTypeNamedByTheGeneratedCodeIsKnown()
    {
        var source = Path.Combine(VelaBackendTests.FindRepositoryRoot(), "src");
        string[] namespaces = ["System", "System.Collections.Generic", "System.Runtime.InteropServices", "System.Text", "System.Threading.Tasks"];
        var types = AppDomain.CurrentDomain.GetAssemblies().Where(static assembly => !assembly.IsDynamic)
            .SelectMany(static assembly => assembly.GetForwardedTypes().Concat(assembly.GetExportedTypes()))
            .Where(type => type.IsPublic && namespaces.Contains(type.Namespace, StringComparer.Ordinal))
            .Select(static type => type.Name.Split('`')[0]).ToHashSet(StringComparer.Ordinal);
        var declarations = new Regex(@"^public (?:\w+ )*(?:class|struct|enum|interface|record) (\w+)", RegexOptions.Multiline);
        foreach (var runtime in Directory.EnumerateDirectories(source, "Vela.*Runtime*"))
        {
            foreach (var file in Directory.EnumerateFiles(runtime, "*.cs", SearchOption.AllDirectories))
            {
                types.UnionWith(declarations.Matches(File.ReadAllText(file)).Select(static match => match.Groups[1].Value));
            }
        }

        Assert.Contains("Task", types);
        Assert.Contains("GrpcKind", types);
        var literals = new Regex("\"\"\".*?\"\"\"|\"(?:[^\"\\\\\\n]|\\\\.)*\"", RegexOptions.Singleline);
        var words = new Regex(@"\b[A-Z]\w*");
        var missing = Directory.EnumerateFiles(Path.Combine(source, "Vela.Backend"), "*Emitter*.cs")
            .Append(Path.Combine(source, "Vela.Backend", "VelaType.cs"))
            .SelectMany(file => literals.Matches(File.ReadAllText(file)).SelectMany(literal => words.Matches(literal.Value)))
            .Select(static match => match.Value).Where(types.Contains)
            .Where(static name => !CSharpEmitter.IsHostType(name)).Distinct().Order(StringComparer.Ordinal);
        Assert.Empty(missing);
    }

    [Fact]
    public void QualifiedTypesKeepTheirFormatting()
    {
        const string source = "include sales;\n\nfn f(item: sales.Item, all: List<sales.Item>) -> sales.Item? {\n    return none<sales.Item>();\n}\n";
        var formatted = VelaFormatter.Format(new SourceText(source));
        Assert.Equal(source, formatted.ReplaceLineEndings("\n"));
    }
}
