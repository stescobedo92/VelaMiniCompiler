using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using static Vela.LanguageServer.Tests.LspTestHost;

namespace Vela.LanguageServer.Tests;

public sealed class LanguageFeatureTests
{
    private const string Uri = "file:///C:/vela/tests/features.vela";

    private static readonly string Program = """
        include vela.core;

        record Point {
            x: Int;
            y: Int;
        }

        enum Color {
            Red,
            Green
        }

        class Counter(start: Int) {
            var count: Int = start;

            fn increment() -> Int {
                self.count = self.count + 1;
                return self.count;
            }
        }

        const LIMIT: Int = 10;

        fn distance(p: Point) -> Int {
            return p.x + p.y;
        }

        fn main() -> Int {
            let origin = Point(x: 1, y: 2);
            let color: Color = Color.Red;
            let counter = Counter(LIMIT);
            var total: Int = distance(origin) + LIMIT;
            total += counter.increment() + origin.x;
            print(color);
            let label = "é😀"; print(label);
            return total;
        }

        """.ReplaceLineEndings("\n");

    [Fact]
    public async Task InitializeAdvertisesLanguageFeatures()
    {
        var prepareSupport = new JsonObject
        {
            ["capabilities"] = new JsonObject { ["textDocument"] = new JsonObject { ["rename"] = new JsonObject { ["prepareSupport"] = true } } },
        };

        var session = await RunAsync(Request(1, "initialize"), Request(2, "initialize", prepareSupport.ToJsonString()));

        var capabilities = session.Result(1)!["capabilities"]!;
        Assert.Equal("utf-16", (string?)capabilities["positionEncoding"]);
        Assert.True((bool)capabilities["hoverProvider"]!);
        Assert.True((bool)capabilities["definitionProvider"]!);
        Assert.True((bool)capabilities["referencesProvider"]!);
        Assert.True((bool)capabilities["documentHighlightProvider"]!);
        Assert.True((bool)capabilities["documentSymbolProvider"]!);
        Assert.Equal(".", (string?)capabilities["completionProvider"]!["triggerCharacters"]![0]);
        Assert.True((bool)capabilities["renameProvider"]!);
        Assert.True((bool)session.Result(2)!["capabilities"]!["renameProvider"]!["prepareProvider"]!);
    }

    [Fact]
    public async Task HoverShowsTheDeclarationKindAndRange()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/hover", Uri, PositionOf(Program, "origin) + LIMIT", 2)),
            DocumentRequest(2, "textDocument/hover", Uri, PositionOf(Program, "p.x", 2)),
            DocumentRequest(3, "textDocument/hover", Uri, PositionOf(Program, "Color.Red;", 6)),
            DocumentRequest(4, "textDocument/hover", Uri, PositionOf(Program, "\n\nrecord", 1)),
            DocumentRequest(5, "textDocument/hover", Uri, PositionOf(Program, "distance(origin)", "distance".Length)));

        var local = session.Result(1)!;
        Assert.Equal("markdown", (string?)local["contents"]!["kind"]);
        Assert.Equal("```vela\nlet origin: Point\n```\n\nlocal", (string?)local["contents"]!["value"]);
        AssertRange(local["range"], PositionOf(Program, "origin) + LIMIT"), "origin".Length);

        Assert.Equal("```vela\nx: Int\n```\n\nfield of `Point`", (string?)session.Result(2)!["contents"]!["value"]);
        Assert.Equal("```vela\nColor.Red\n```\n\nenum member of `Color`", (string?)session.Result(3)!["contents"]!["value"]);
        Assert.Null(session.Result(4));

        // A cursor just past the name still hovers it.
        Assert.Contains("fn distance(p: Point) -> Int", (string?)session.Result(5)!["contents"]!["value"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fn main() -> Void { let a0 = (1, 2);", "let a# = (a$, a$);", "a8", " }")]
    [InlineData("const a0: Text = \"0123456789\";", "const a#: Text = a$ + a$;", "a18", "fn main() -> Void { }")]
    public async Task ADocumentWithValuesThatAreTooLargeHasOneError(string before, string line, string last, string after)
    {
        var lines = Enumerable.Range(1, 80).Select(index => line.Replace("#", $"{index}", StringComparison.Ordinal).Replace("$", $"{index - 1}", StringComparison.Ordinal));
        var program = before + "\n" + string.Join('\n', lines) + "\n" + after;

        var session = await RunAsync(
            DidOpen(Uri, program),
            DocumentRequest(1, "textDocument/hover", Uri, PositionOf(program, last)),
            DocumentRequest(2, "textDocument/hover", Uri, PositionOf(program, "a79")));

        var diagnostics = Assert.Single(session.Diagnostics)["params"]!["diagnostics"]!.AsArray();
        Assert.Single(diagnostics, static item => (string?)item!["code"] == "VEL3055");
        Assert.Contains(last, (string?)session.Result(1)!["contents"]!["value"], StringComparison.Ordinal);
        Assert.InRange(((string?)session.Result(2)!["contents"]!["value"])!.Length, 1, 1000);
    }

    [Fact]
    public async Task AWrongDefaultValueKeepsItsNamesAfterACall()
    {
        const string Wrong = "fn main() -> Void { print(next(1)); }\nfn next(start: Int, value: Int = start + missing) -> Int { return value; }\n";
        var session = await RunAsync(DidOpen(Uri, Wrong), DocumentRequest(1, "textDocument/hover", Uri, PositionOf(Wrong, "start + missing")));

        Assert.Single(Assert.Single(session.Diagnostics)["params"]!["diagnostics"]!.AsArray(), static item => (string?)item!["code"] == "VEL3001");
        Assert.Contains("start: Int", (string?)session.Result(1)!["contents"]!["value"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task PositionsAfterSurrogatePairsUseUtf16Characters()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/hover", Uri, (PositionOf(Program, "print(label)").Line, 29)));

        var hover = session.Result(1)!;
        Assert.Equal("```vela\nlet label: Text\n```\n\nlocal", (string?)hover["contents"]!["value"]);
        Assert.Equal(29, (int)hover["range"]!["start"]!["character"]!);
        Assert.Equal(34, (int)hover["range"]!["end"]!["character"]!);
    }

    [Fact]
    public async Task DefinitionNavigatesToTheDeclaredName()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/definition", Uri, PositionOf(Program, "distance(origin)")),
            DocumentRequest(2, "textDocument/definition", Uri, PositionOf(Program, "origin) + LIMIT")),
            DocumentRequest(3, "textDocument/definition", Uri, PositionOf(Program, "increment() + origin")),
            DocumentRequest(4, "textDocument/definition", Uri, PositionOf(Program, "print(color)")));

        var function = session.Result(1)!;
        Assert.Equal(Uri, (string?)function["uri"]);
        AssertRange(function["range"], PositionOf(Program, "distance(p"), "distance".Length);

        // The model records a let statement's whole span; the definition still targets just the name.
        AssertRange(session.Result(2)!["range"], PositionOf(Program, "origin = Point"), "origin".Length);
        AssertRange(session.Result(3)!["range"], PositionOf(Program, "increment() -> Int"), "increment".Length);

        // print is a built-in with no declaration in the document.
        Assert.Null(session.Result(4));
    }

    [Fact]
    public async Task ReferencesListUsesAndOptionallyTheDeclaration()
    {
        var at = PositionOf(Program, "total;");
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/references", Uri, at, new JsonObject { ["context"] = new JsonObject { ["includeDeclaration"] = true } }),
            DocumentRequest(2, "textDocument/references", Uri, at, new JsonObject { ["context"] = new JsonObject { ["includeDeclaration"] = false } }));

        var withDeclaration = session.Result(1)!.AsArray();
        Assert.Equal(3, withDeclaration.Count);
        Assert.All(withDeclaration, location => Assert.Equal(Uri, (string?)location!["uri"]));
        AssertRange(withDeclaration[0]!["range"], PositionOf(Program, "total: Int"), "total".Length);
        AssertRange(withDeclaration[1]!["range"], PositionOf(Program, "total +="), "total".Length);
        AssertRange(withDeclaration[2]!["range"], at, "total".Length);

        Assert.Equal(2, session.Result(2)!.AsArray().Count);
    }

    [Fact]
    public async Task DocumentHighlightMarksWritesAndReads()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/documentHighlight", Uri, PositionOf(Program, "total +=")),
            DocumentRequest(2, "textDocument/documentHighlight", Uri, PositionOf(Program, "count + 1")));

        var total = session.Result(1)!.AsArray();
        Assert.Equal([3, 3, 2], total.Select(static highlight => (int)highlight!["kind"]!));
        AssertRange(total[0]!["range"], PositionOf(Program, "total: Int"), "total".Length);

        // self.count = ... writes the field; the declaration and the reads follow.
        var count = session.Result(2)!.AsArray();
        Assert.Equal([3, 3, 2, 2], count.Select(static highlight => (int)highlight!["kind"]!));
    }

    [Fact]
    public async Task CompletionOffersKeywordsAndSymbolsInScope()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/completion", Uri, PositionOf(Program, "return total;")));

        var result = session.Result(1)!;
        Assert.False((bool)result["isIncomplete"]!);
        var items = Labels(result);
        Assert.Contains("match", items.Keys);
        Assert.Contains("step", items.Keys);
        Assert.Equal(14, items["let"]);
        Assert.Equal(6, items["origin"]);
        Assert.Equal(6, items["total"]);
        Assert.Equal(3, items["distance"]);
        Assert.Equal(22, items["Point"]);
        Assert.Equal(7, items["Counter"]);
        Assert.Equal(13, items["Color"]);
        Assert.Equal(21, items["LIMIT"]);

        // Parameters of other functions are not in scope.
        Assert.DoesNotContain("p", items.Keys);
        Assert.DoesNotContain("start", items.Keys);
    }

    [Fact]
    public async Task CompletionAfterADotUsesTheLastModelWhileTheDocumentDoesNotParse()
    {
        var typingMember = Program.Replace("    return total;\n", "    let probe = origin.\n    return total;\n", StringComparison.Ordinal);
        var typingEnum = Program + "fn pick() -> Color {\n    return Color.";
        var typingSelf = Program.Replace("        return self.count;", "        let next = self.\n        return self.count;", StringComparison.Ordinal);
        var typingObject = Program.Replace("    return total;\n", "    counter.\n    return total;\n", StringComparison.Ordinal);

        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/documentSymbol", Uri),
            DidChange(Uri, typingMember, 2),
            DocumentRequest(2, "textDocument/completion", Uri, PositionOf(typingMember, "origin.", "origin.".Length)),
            DidChange(Uri, typingEnum, 3),
            DocumentRequest(3, "textDocument/completion", Uri, PositionAt(typingEnum, typingEnum.Length)),
            DidChange(Uri, typingSelf, 4),
            DocumentRequest(4, "textDocument/completion", Uri, PositionOf(typingSelf, "self.\n", "self.".Length)),
            DidChange(Uri, typingObject, 5),
            DocumentRequest(5, "textDocument/completion", Uri, PositionOf(typingObject, "counter.\n", "counter.".Length)));

        Assert.Equal(new Dictionary<string, int> { ["x"] = 5, ["y"] = 5 }, Labels(session.Result(2)!));
        Assert.Equal(new Dictionary<string, int> { ["Red"] = 20, ["Green"] = 20 }, Labels(session.Result(3)!));
        Assert.Equal(new Dictionary<string, int> { ["count"] = 5, ["increment"] = 2 }, Labels(session.Result(4)!));
        Assert.Equal(new Dictionary<string, int> { ["count"] = 5, ["increment"] = 2 }, Labels(session.Result(5)!));

        // The last version still does not parse, and its diagnostics say so.
        var diagnostics = Assert.Single(session.Diagnostics, static publish => (int)publish["params"]!["version"]! == 5);
        Assert.NotEmpty(diagnostics["params"]!["diagnostics"]!.AsArray());
    }

    [Fact]
    public async Task CompletionWithoutAnyParsedVersionOffersKeywordsAndBuiltIns()
    {
        const string Broken = "fn main( {\n    ";
        var session = await RunAsync(
            DidOpen(Uri, Broken),
            DocumentRequest(1, "textDocument/completion", Uri, PositionAt(Broken, Broken.Length)),
            DocumentRequest(2, "textDocument/hover", Uri, (0, 3)));

        var items = Labels(session.Result(1)!);
        Assert.Equal(14, items["fn"]);
        Assert.Equal(3, items["print"]);
        Assert.Equal(3, items["HashMap"]);
        Assert.All(items.Values, static kind => Assert.True(kind is 3 or 14, $"unexpected kind {kind}"));
        Assert.Null(session.Result(2));
    }

    [Fact]
    public async Task BuiltInsHaveHoverAndAreNotRenamed()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/hover", Uri, PositionOf(Program, "print(color)", 2)),
            DocumentRequest(2, "textDocument/prepareRename", Uri, PositionOf(Program, "print(color)")));

        var hover = (string?)session.Result(1)!["contents"]!["value"];
        Assert.Equal("```vela\nfn print(value: Any) -> Void\n```\n\nbuilt-in function: Writes the value and a line break to standard output.", hover);
        AssertRange(session.Result(1)!["range"], PositionOf(Program, "print(color)"), "print".Length);
        Assert.Contains("'print' is a built-in and cannot be renamed", ErrorMessage(session, 2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelfResolvesToTheEnclosingTypeByItsDeclarationRange()
    {
        var complete = """
            class First(start: Int) {
                var value: Int = start;

                fn read() -> Int {
                    return self.value;
                }
            }

            class Second(start: Text) {
                var label: Text = start;

                fn read() -> Text {
                    return self.label;
                }
            }
            """.ReplaceLineEndings("\n");
        var typing = complete.Replace("return self.label;", "return self.", StringComparison.Ordinal);
        var session = await RunAsync(
            DidOpen(Uri, complete),
            DocumentRequest(1, "textDocument/hover", Uri, PositionOf(complete, "self.value", 1)),
            DocumentRequest(2, "textDocument/definition", Uri, PositionOf(complete, "self.value", 1)),
            DidChange(Uri, typing, 2),
            DocumentRequest(3, "textDocument/completion", Uri, PositionOf(typing, "return self.\n", "return self.".Length)));

        Assert.Contains("class First", (string?)session.Result(1)!["contents"]!["value"], StringComparison.Ordinal);
        AssertRange(session.Result(2)!["range"], PositionOf(complete, "First("), "First".Length);
        var members = Labels(session.Result(3)!);
        Assert.Contains("label", members.Keys);
        Assert.DoesNotContain("value", members.Keys);
    }

    [Fact]
    public async Task CompletionOnlyOffersBindingsWhoseBlockContainsThePosition()
    {
        var source = """
            fn main() -> Void {
                let outer = 1;
                if outer > 0 {
                    let inner = 2;
                    print(inner);
                }

                for item in [1, 2] {
                    print(item);
                }

                print(outer);
                print(outer);
            }
            """.ReplaceLineEndings("\n");
        var position = PositionOf(source, "print(outer);\n    print(outer);", "print(outer);\n    ".Length);
        var session = await RunAsync(DidOpen(Uri, source), DocumentRequest(1, "textDocument/completion", Uri, position));

        var items = Labels(session.Result(1)!);
        Assert.Contains("outer", items.Keys);
        Assert.DoesNotContain("inner", items.Keys);
        Assert.DoesNotContain("item", items.Keys);
    }

    [Fact]
    public async Task DocumentSymbolRangesCoverWholeDeclarations()
    {
        var session = await RunAsync(DidOpen(Uri, Program), DocumentRequest(1, "textDocument/documentSymbol", Uri));

        var distance = session.Result(1)!.AsArray().Single(static symbol => (string?)symbol!["name"] == "distance")!;
        var range = distance["range"]!;
        Assert.Equal(PositionOf(Program, "fn distance").Line, (int)range["start"]!["line"]!);
        Assert.Equal(PositionOf(Program, "fn distance").Line + 2, (int)range["end"]!["line"]!);
        AssertRange(distance["selectionRange"], PositionOf(Program, "distance(p"), "distance".Length);
    }

    [Fact]
    public async Task CrossFileNavigationUsesUnsavedTextAndOnlyRenamesResolvedSymbols()
    {
        var folder = Directory.CreateTempSubdirectory("vela-lsp-package-");
        try
        {
            var src = folder.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(folder.FullName, "vela.toml"),
                "[package]\nname = \"test.navigation\"\nversion = \"1.0.0\"\nkind = \"application\"\n");
            var rules = Path.Combine(src.FullName, "rules.vela");
            var entry = Path.Combine(src.FullName, "main.vela");
            const string definition = "module rules; public fn price() -> Int { return 2; }";
            const string caller = "include rules as r; fn main() -> Void { print(r.price()); }";
            File.WriteAllText(rules, definition);
            File.WriteAllText(entry, "fn main() -> Void {}");
            File.WriteAllText(Path.Combine(src.FullName, "other.vela"), "module other; public fn price() -> Int { return 8; }");
            var main = new System.Uri(entry).AbsoluteUri;
            var imported = new System.Uri(rules).AbsoluteUri;
            var session = await RunAsync(
                DidOpen(main, caller),
                DocumentRequest(1, "textDocument/definition", main, PositionOf(caller, "price")),
                DocumentRequest(2, "textDocument/rename", main, PositionOf(caller, "price"), new JsonObject { ["newName"] = "cost" }));
            Assert.Equal(imported, (string?)session.Result(1)!["uri"]);
            var changes = session.Result(2)!["changes"]!.AsObject();
            Assert.Equal(2, changes.Count);
            Assert.Contains("r.cost()", ApplyEdits(caller, changes[main]!.AsArray()), StringComparison.Ordinal);
            Assert.Contains("fn cost()", ApplyEdits(definition, changes[imported]!.AsArray()), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task NavigationAndRenameDistinguishTypesWithTheSameName()
    {
        var folder = Directory.CreateTempSubdirectory("vela-lsp-types-");
        try
        {
            var src = folder.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(folder.FullName, "vela.toml"),
                "[package]\nname = \"test.types\"\nversion = \"1.0.0\"\nkind = \"application\"\n");
            var stock = Path.Combine(src.FullName, "stock.vela");
            var entry = Path.Combine(src.FullName, "main.vela");
            const string definition = "module stock; public record Item { units: Int; }";
            const string caller = "include sales; include stock; fn main() -> Void { let a: stock.Item = stock.Item(2); let b = sales.Item(3); print(a.units + b.id); }";
            File.WriteAllText(stock, definition);
            File.WriteAllText(Path.Combine(src.FullName, "sales.vela"), "module sales; public record Item { id: Int; }");
            File.WriteAllText(entry, caller);
            var main = new System.Uri(entry).AbsoluteUri;
            var declared = new System.Uri(stock).AbsoluteUri;
            var session = await RunAsync(
                DidOpen(main, caller),
                DocumentRequest(1, "textDocument/definition", main, PositionOf(caller, "Item = ")),
                DocumentRequest(2, "textDocument/rename", main, PositionOf(caller, "Item(2)"), new JsonObject { ["newName"] = "Product" }));
            Assert.Equal(declared, (string?)session.Result(1)!["uri"]);
            var changes = session.Result(2)!["changes"]!.AsObject();
            Assert.Equal(2, changes.Count);
            Assert.Contains("let a: stock.Product = stock.Product(2); let b = sales.Item(3);", ApplyEdits(caller, changes[main]!.AsArray()), StringComparison.Ordinal);
            Assert.Contains("record Product", ApplyEdits(definition, changes[declared]!.AsArray()), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task APolicyBelongsToTheControllerOfItsModule()
    {
        var folder = Directory.CreateTempSubdirectory("vela-lsp-policy-");
        try
        {
            var src = folder.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(folder.FullName, "vela.toml"),
                "[package]\nname = \"test.policy\"\nversion = \"1.0.0\"\nkind = \"application\"\n");
            static string Module(string name) => $$"""
                module {{name}};
                include vela.core.http as http;
                @controller("/{{name}}")
                public class Api() {
                    @policy(owns)
                    @route("GET", "/")
                    fn find(req: HttpRequest) -> HttpResponse { return http.response(200, "{}"); }
                    fn owns(req: HttpRequest) -> Bool { return true; }
                }
                """;
            var entry = Path.Combine(src.FullName, "main.vela");
            var stock = Path.Combine(src.FullName, "stock.vela");
            File.WriteAllText(entry, "include sales; include stock; fn main() -> Void { let a = sales.Api(); let b = stock.Api(); }");
            File.WriteAllText(Path.Combine(src.FullName, "sales.vela"), Module("sales"));
            File.WriteAllText(stock, Module("stock"));
            var document = new System.Uri(stock).AbsoluteUri;
            var text = Module("stock");
            var session = await RunAsync(
                DidOpen(document, text),
                DocumentRequest(1, "textDocument/rename", document, PositionOf(text, "owns(req"), new JsonObject { ["newName"] = "allowed" }));
            var changes = session.Result(1)!["changes"]!.AsObject();
            Assert.Single(changes);
            Assert.Equal(text.Replace("owns", "allowed", StringComparison.Ordinal), ApplyEdits(text, changes[document]!.AsArray()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RenameRewritesTheDeclarationAndEveryUse()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/prepareRename", Uri, PositionOf(Program, "origin.x")),
            DocumentRequest(2, "textDocument/rename", Uri, PositionOf(Program, "origin.x"), new JsonObject { ["newName"] = "home" }),
            DocumentRequest(3, "textDocument/rename", Uri, PositionOf(Program, "Counter(start"), new JsonObject { ["newName"] = "Tally" }));

        var prepared = session.Result(1)!;
        Assert.Equal("origin", (string?)prepared["placeholder"]);
        AssertRange(prepared["range"], PositionOf(Program, "origin.x"), "origin".Length);

        var edits = session.Result(2)!["changes"]![Uri]!.AsArray();
        Assert.Equal(3, edits.Count);
        Assert.Equal(Program.Replace("origin", "home", StringComparison.Ordinal), ApplyEdits(Program, edits));

        var renamedType = ApplyEdits(Program, session.Result(3)!["changes"]![Uri]!.AsArray());
        Assert.Equal(Program.Replace("Counter", "Tally", StringComparison.Ordinal), renamedType);
    }

    [Fact]
    public async Task APolicyIsNavigatedAndRenamedWithItsMethod()
    {
        const string source = """
            include vela.core.http as http;
            fn can_read() -> Int { return 1; }
            @controller("/items")
            class Api() {
                @policy(can_read)
                @route("GET", "/{id}")
                fn find(req: HttpRequest) -> HttpResponse { return http.response(200, "{}"); }
                fn can_read(req: HttpRequest) -> Bool { return req.subject == "ada"; }
            }
            fn main() -> Void { http.controller(http.create_server("127.0.0.1", 0), Api()); print(can_read()); }
            """;
        var session = await RunAsync(
            DidOpen(Uri, source),
            DocumentRequest(1, "textDocument/definition", Uri, PositionOf(source, "can_read)")),
            DocumentRequest(2, "textDocument/rename", Uri, PositionOf(source, "can_read(req"), new JsonObject { ["newName"] = "owns" }));
        AssertRange(session.Result(1)!["range"], PositionOf(source, "can_read(req"), "can_read".Length);
        Assert.Equal(source.Replace("can_read)", "owns)", StringComparison.Ordinal).Replace("can_read(req", "owns(req", StringComparison.Ordinal),
            ApplyEdits(source, session.Result(2)!["changes"]![Uri]!.AsArray()));
    }

    [Fact]
    public async Task RenamingAFieldOrParameterAlsoRenamesNamedArguments()
    {
        const string source = """
            record Size {
                width: Int;
                height: Int;
            }

            fn area(width: Int, height: Int) -> Int {
                return width * height;
            }

            fn main() -> Void {
                let size = Size(width: 2, height: 3);
                print(area(width: size.width, height: size.height));
            }
            """;
        var session = await RunAsync(
            DidOpen(Uri, source),
            DocumentRequest(1, "textDocument/rename", Uri, PositionOf(source, "width: Int;"), new JsonObject { ["newName"] = "w" }),
            DocumentRequest(2, "textDocument/rename", Uri, PositionOf(source, "width: Int, height"), new JsonObject { ["newName"] = "across" }));

        var renamedField = ApplyEdits(source, session.Result(1)!["changes"]![Uri]!.AsArray());
        Assert.Contains("w: Int;", renamedField, StringComparison.Ordinal);
        Assert.Contains("Size(w: 2, height: 3)", renamedField, StringComparison.Ordinal);
        Assert.Contains("area(width: size.w,", renamedField, StringComparison.Ordinal);

        var renamedParameter = ApplyEdits(source, session.Result(2)!["changes"]![Uri]!.AsArray());
        Assert.Contains("fn area(across: Int, height: Int)", renamedParameter, StringComparison.Ordinal);
        Assert.Contains("return across * height;", renamedParameter, StringComparison.Ordinal);
        Assert.Contains("area(across: size.width,", renamedParameter, StringComparison.Ordinal);
        Assert.Contains("Size(width: 2,", renamedParameter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenameRejectsKeywordsBuiltInsInvalidNamesAndUnparsedDocuments()
    {
        var broken = Program + "fn broken( {";
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/prepareRename", Uri, PositionOf(Program, "return total")),
            DocumentRequest(2, "textDocument/prepareRename", Uri, PositionOf(Program, "print(color)")),
            DocumentRequest(3, "textDocument/prepareRename", Uri, PositionOf(Program, "\n\nrecord", 1)),
            DocumentRequest(4, "textDocument/rename", Uri, PositionOf(Program, "origin.x"), new JsonObject { ["newName"] = "let" }),
            DocumentRequest(5, "textDocument/rename", Uri, PositionOf(Program, "origin.x"), new JsonObject { ["newName"] = "1st" }),
            DidChange(Uri, broken, 2),
            DocumentRequest(6, "textDocument/rename", Uri, PositionOf(broken, "origin.x"), new JsonObject { ["newName"] = "home" }));

        Assert.Contains("keyword", ErrorMessage(session, 1), StringComparison.Ordinal);
        Assert.Contains("'print' is a built-in", ErrorMessage(session, 2), StringComparison.Ordinal);
        Assert.Null(session.Result(3));
        Assert.Contains("not a valid Vela identifier", ErrorMessage(session, 4), StringComparison.Ordinal);
        Assert.Contains("not a valid Vela identifier", ErrorMessage(session, 5), StringComparison.Ordinal);
        Assert.Contains("syntax errors", ErrorMessage(session, 6), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocumentSymbolsNestMembersUnderTheirTypes()
    {
        var session = await RunAsync(DidOpen(Uri, Program), DocumentRequest(1, "textDocument/documentSymbol", Uri));

        var symbols = session.Result(1)!.AsArray();
        Assert.Equal(
            ["Point", "Color", "Counter", "LIMIT", "distance", "main"],
            symbols.Select(static symbol => (string?)symbol!["name"]));
        Assert.Equal([23, 10, 5, 14, 12, 12], symbols.Select(static symbol => (int)symbol!["kind"]!));

        var point = symbols[0]!;
        Assert.Equal("record Point", (string?)point["detail"]);
        AssertRange(point["selectionRange"], PositionOf(Program, "Point {"), "Point".Length);
        Assert.Equal(["x", "y"], point["children"]!.AsArray().Select(static child => (string?)child!["name"]));
        Assert.Equal([22, 22], symbols[1]!["children"]!.AsArray().Select(static child => (int)child!["kind"]!));
        Assert.Equal([8, 6], symbols[2]!["children"]!.AsArray().Select(static child => (int)child!["kind"]!));
        Assert.Null(symbols[4]!["children"]);
    }

    [Fact]
    public async Task StaleModelKeepsServingPositionsOutsideTheEdit()
    {
        var broken = Program.Replace("fn distance", "fn broken( {\n\nfn distance", StringComparison.Ordinal);
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/documentSymbol", Uri),
            DidChange(Uri, broken, 2),
            DocumentRequest(2, "textDocument/documentSymbol", Uri),
            DocumentRequest(3, "textDocument/definition", Uri, PositionOf(broken, "distance(origin)")));

        // Every declaration outside the inserted text keeps its (shifted) position.
        var symbols = session.Result(2)!.AsArray();
        Assert.Equal(6, symbols.Count);
        AssertRange(symbols[4]!["selectionRange"], PositionOf(broken, "distance(p"), "distance".Length);
        AssertRange(symbols[5]!["selectionRange"], PositionOf(broken, "main()"), "main".Length);
        AssertRange(symbols[0]!["selectionRange"], PositionOf(broken, "Point {"), "Point".Length);
        AssertRange(session.Result(3)!["range"], PositionOf(broken, "distance(p"), "distance".Length);
    }

    [Fact]
    public async Task FeatureRequestsValidateParamsAndUnknownDocuments()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            Request(1, "textDocument/hover", """{"textDocument":{"uri":5},"position":{"line":0,"character":0}}"""),
            Request(2, "textDocument/hover", $$$"""{"textDocument":{"uri":"{{{Uri}}}"},"position":{"line":-1,"character":0}}"""),
            Request(3, "textDocument/rename", $$$"""{"textDocument":{"uri":"{{{Uri}}}"},"position":{"line":0,"character":0}}"""),
            DocumentRequest(4, "textDocument/hover", "file:///C:/vela/tests/unknown.vela", (0, 0)),
            DocumentRequest(5, "textDocument/definition", Uri, (9999, 9999)),
            Notification("textDocument/hover", $$$"""{"textDocument":{"uri":"{{{Uri}}}"},"position":{"line":0,"character":0}}"""),
            Request(42, "initialize"));

        Assert.Equal(-32602, LspSession.ErrorCode(session.Response(1)));
        Assert.Equal(-32602, LspSession.ErrorCode(session.Response(2)));
        Assert.Equal(-32602, LspSession.ErrorCode(session.Response(3)));
        Assert.Null(session.Result(4));
        Assert.Null(session.Result(5));
        Assert.Equal(-32600, LspSession.ErrorCode(Assert.Single(session.ErrorsWithoutId)));
        Assert.NotNull(session.Result(42));
    }

    private static Dictionary<string, int> Labels(JsonNode result)
        => result["items"]!.AsArray().ToDictionary(static item => (string)item!["label"]!, static item => (int)item!["kind"]!);

    private static string ErrorMessage(LspSession session, int id)
    {
        var response = session.Response(id);
        Assert.Equal(-32803, LspSession.ErrorCode(response));
        return (string)response["error"]!["message"]!;
    }

    private static void AssertRange(JsonNode? range, (int Line, int Character) start, int length)
    {
        Assert.NotNull(range);
        Assert.Equal(start.Line, (int)range["start"]!["line"]!);
        Assert.Equal(start.Character, (int)range["start"]!["character"]!);
        Assert.Equal(start.Line, (int)range["end"]!["line"]!);
        Assert.Equal(start.Character + length, (int)range["end"]!["character"]!);
    }

    /// <summary>Applies LSP text edits to a '\n'-separated text, last edit first so earlier offsets stay valid.</summary>
    private static string ApplyEdits(string text, JsonArray edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        var resolved = edits
            .Select(edit => (
                Start: lineStarts[(int)edit!["range"]!["start"]!["line"]!] + (int)edit["range"]!["start"]!["character"]!,
                End: lineStarts[(int)edit["range"]!["end"]!["line"]!] + (int)edit["range"]!["end"]!["character"]!,
                Text: (string)edit["newText"]!))
            .OrderByDescending(static edit => edit.Start);
        var builder = new StringBuilder(text);
        foreach (var edit in resolved)
        {
            builder.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
        }

        return builder.ToString();
    }
}
