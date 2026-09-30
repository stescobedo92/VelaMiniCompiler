using Vela.Backend;
using Vela.Backend.Semantics;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class SemanticModelTests
{
    private const string Program = """
        record Point {
            x: Int;
            y: Int;
        }

        const ORIGIN_X: Int = 0;

        fn add(a: Int, b: Int) -> Int {
            return a + b;
        }

        fn main() -> Void {
            let point = Point(x: 1, y: 2);
            var total: Int = add(point.x, ORIGIN_X);
            total += point.y;
            print(total);
        }
        """;

    [Fact]
    public void ModelIsOnlyCollectedWhenRequested()
    {
        Assert.Null(VelaCompiler.Compile(new SourceText(Program, "semantic.vela")).SemanticModel);
        Assert.NotNull(Compile().SemanticModel);
    }

    [Fact]
    public void ReferencesResolveToTheirDeclarations()
    {
        var model = Compile().SemanticModel!;

        var add = model.FindSymbol(At("add(point.x"))!;
        Assert.Equal(VelaSymbolKind.Function, add.Kind);
        Assert.Equal("fn add(a: Int, b: Int) -> Int", add.Detail);
        Assert.Equal(At("add(a: Int"), add.Declaration.Start);

        var point = model.FindSymbol(At("point.x"))!;
        Assert.Equal(VelaSymbolKind.Local, point.Kind);
        Assert.Equal("let point: Point", point.Detail);

        var field = model.FindSymbol(At("point.y;") + "point.".Length)!;
        Assert.Equal(VelaSymbolKind.Field, field.Kind);
        Assert.Equal("Point", field.Container);

        var total = model.FindSymbol(At("total);"))!;
        Assert.Equal("var total: Int", total.Detail);
        Assert.Equal(2, model.FindUses(total).Count);

        Assert.Equal(VelaSymbolKind.Constant, model.FindSymbol(At("ORIGIN_X);"))!.Kind);
        Assert.Equal(VelaSymbolKind.Parameter, model.FindSymbol(At("a + b"))!.Kind);
    }

    [Fact]
    public void VisibleSymbolsAndMembersSupportCompletion()
    {
        var model = Compile().SemanticModel!;

        var visible = model.GetVisibleSymbols(At("print(total)")).Select(static symbol => symbol.Name).ToHashSet();
        Assert.Contains("point", visible);
        Assert.Contains("total", visible);
        Assert.Contains("add", visible);
        Assert.Contains("Point", visible);
        Assert.DoesNotContain("a", visible);

        Assert.Equal(["x", "y"], model.GetMembers("Point").Select(static symbol => symbol.Name));
    }

    [Fact]
    public void UnusedAndNeverReassignedBindingsWarn()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn main() -> Void {
                let unused = 1;
                var fixedValue: Int = 2;
                var counter: Int = 0;
                counter += fixedValue;
                let _ignored = 3;
                for i in 0..3 { }
            }
            """, "lints.vela"));

        Assert.False(compilation.HasErrors);
        var warnings = compilation.Diagnostics.Select(static diagnostic => (diagnostic.Code, diagnostic.Message)).ToArray();
        Assert.Contains(("VELW005", "'unused' is never used."), warnings);
        Assert.Contains(("VELW006", "'fixedValue' is declared with 'var' but never reassigned."), warnings);
        Assert.DoesNotContain(warnings, static warning => warning.Message.Contains("counter", StringComparison.Ordinal) && warning.Code == "VELW006");
        Assert.DoesNotContain(warnings, static warning => warning.Message.Contains("_ignored", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, static warning => warning.Message.Contains("'i'", StringComparison.Ordinal));
    }

    [Fact]
    public void NamedArgumentsReferenceTheFieldsAndParametersTheyName()
    {
        var model = Compile().SemanticModel!;

        // 'x' in 'Point(x: 1, ...)' is a use of the record field, so renaming the field also renames it.
        var namedField = model.FindReference(At("x: 1"));
        Assert.NotNull(namedField);
        Assert.Equal(VelaSymbolKind.Field, namedField.Value.Symbol.Kind);
        Assert.Equal("Point", namedField.Value.Symbol.Container);
        Assert.Contains(model.FindUses(namedField.Value.Symbol), span => span.Start == At("x: 1"));
    }

    [Fact]
    public void DeclarationsCarryNameSpansAndResolvedTypes()
    {
        var model = Compile().SemanticModel!;

        var total = model.FindDeclaration(At("total: Int ="))!;
        Assert.Equal("total", total.Name);
        Assert.Equal("total".Length, total.Declaration.Length);
        Assert.Null(model.FindDeclaration(At("add(point.x")));

        Assert.Equal("Int", model.FindTopLevel("add")!.Type!.Name);
        Assert.Equal("Int", model.FindTopLevel("ORIGIN_X")!.Type!.Name);
        Assert.All(model.GetMembers("Point"), static field => Assert.Equal("Int", field.Type!.Name));
        Assert.Equal(2, model.GetMembers("Point").Count);
    }

    [Fact]
    public void BindingsAreScopedToTheConstructThatIntroducesThem()
    {
        const string Code = """
            fn main() -> Void {
                if true {
                    let inner = 1;
                    print(inner);
                }

                for item in [1, 2] {
                    print(item);
                }

                let twice: Fn<(Int), Int> = fn(x: Int) -> Int { return x * 2; };
                match some<Int>(3) {
                    case Some(found) { print(twice(found)); }
                    case None { print(0); }
                }
            }
            """;
        var compilation = VelaCompiler.Compile(new SourceText(Code, "scopes.vela"), new VelaCompileOptions(CollectSemanticModel: true));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        var model = compilation.SemanticModel!;

        VelaSymbol Declared(string name) => model.Declarations.Single(symbol => symbol.Name == name);
        string ScopeText(string name) => Code[Declared(name).Scope!.Value.Start..Declared(name).Scope!.Value.End];

        Assert.StartsWith("{\n        let inner", ScopeText("inner").ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.StartsWith("for item in", ScopeText("item"), StringComparison.Ordinal);
        Assert.StartsWith("fn(x: Int)", ScopeText("x"), StringComparison.Ordinal);
        Assert.StartsWith("case Some(found)", ScopeText("found"), StringComparison.Ordinal);
        Assert.StartsWith("{\n    if true", ScopeText("twice").ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain(model.GetVisibleSymbols(Code.IndexOf("let twice", StringComparison.Ordinal)), static symbol => symbol.Name is "inner" or "item");

        var main = model.FindTopLevel("main")!;
        Assert.Equal(new TextSpan(0, Code.Length), main.Extent);
    }

    private static VelaCompilation Compile()
    {
        var compilation = VelaCompiler.Compile(new SourceText(Program, "semantic.vela"), new VelaCompileOptions(CollectSemanticModel: true));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        return compilation;
    }

    private static int At(string fragment)
    {
        var index = Program.IndexOf(fragment, StringComparison.Ordinal);
        Assert.True(index >= 0, fragment);
        return index;
    }
}
