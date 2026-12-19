using System.Text.Json.Nodes;
using Xunit;
using static Vela.LanguageServer.Tests.LspTestHost;

namespace Vela.LanguageServer.Tests;

/// <summary>Protocol coverage for signature help, inlay hints, semantic tokens, formatting, and code actions.</summary>
public sealed class AdvancedFeatureTests
{
    private const string Uri = "file:///C:/vela/tests/advanced.vela";

    private static readonly string Program = """
        include vela.core;

        fn add(a: Int, b: Int) -> Int {
            return a + b;
        }

        fn main() -> Int {
            let total = add(1, 2);
            var mutable = total;
            return mutable;
        }

        """.ReplaceLineEndings("\n");

    [Fact]
    public async Task InitializeAdvertisesSecondWaveCapabilities()
    {
        var session = await RunAsync(Request(1, "initialize"));

        var capabilities = session.Result(1)!["capabilities"]!;
        Assert.True((bool)capabilities["documentFormattingProvider"]!);
        Assert.True((bool)capabilities["inlayHintProvider"]!);
        Assert.Equal("(", (string?)capabilities["signatureHelpProvider"]!["triggerCharacters"]![0]);
        Assert.Equal("quickfix", (string?)capabilities["codeActionProvider"]!["codeActionKinds"]![0]);
        Assert.Equal("keyword", (string?)capabilities["semanticTokensProvider"]!["legend"]!["tokenTypes"]![0]);
        Assert.True((bool)capabilities["semanticTokensProvider"]!["full"]!);
    }

    [Fact]
    public async Task SignatureHelpTracksTheActiveParameter()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            DocumentRequest(1, "textDocument/signatureHelp", Uri, PositionOf(Program, "add(1, ", "add(1, ".Length)));

        var help = session.Result(1)!;
        var signature = help["signatures"]![0]!;
        Assert.Contains("fn add(a: Int, b: Int) -> Int", (string?)signature["label"], StringComparison.Ordinal);
        Assert.Equal("a: Int", (string?)signature["parameters"]![0]!["label"]);
        Assert.Equal("b: Int", (string?)signature["parameters"]![1]!["label"]);
        Assert.Equal(1, (int)help["activeParameter"]!);
    }

    [Fact]
    public async Task InlayHintsAnnotateInferredLocalsOnly()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            RangeRequest(1, "textDocument/inlayHint", Uri, Program));

        var hints = session.Result(1)!.AsArray();
        Assert.NotEmpty(hints);
        Assert.All(hints, static hint => Assert.StartsWith(": ", (string?)hint!["label"], StringComparison.Ordinal));
        Assert.Contains(hints, static hint => (string?)hint!["label"] == ": Int");
    }

    [Fact]
    public async Task SemanticTokensAreDeltaEncodedTuples()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            Request(1, "textDocument/semanticTokens/full", $"{{\"textDocument\":{{\"uri\":\"{Uri}\"}}}}"));

        var data = session.Result(1)!["data"]!.AsArray();
        Assert.NotEmpty(data);
        Assert.Equal(0, data.Count % 5);
    }

    [Fact]
    public async Task FormattingRewritesTheWholeDocument()
    {
        const string messy = "fn main()->Int{return 1;}";
        var session = await RunAsync(
            DidOpen(Uri, messy),
            Request(1, "textDocument/formatting", $"{{\"textDocument\":{{\"uri\":\"{Uri}\"}},\"options\":{{\"tabSize\":4,\"insertSpaces\":true}}}}"));

        var edits = session.Result(1)!.AsArray();
        var edit = Assert.Single(edits);
        Assert.Contains("fn main() -> Int {", (string?)edit!["newText"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CodeActionsOfferTheVarToLetQuickFix()
    {
        var session = await RunAsync(
            DidOpen(Uri, Program),
            RangeRequest(1, "textDocument/codeAction", Uri, Program));

        var actions = session.Result(1)!.AsArray();
        var fix = Assert.Single(actions, static action => (string?)action!["kind"] == "quickfix");
        Assert.Equal("Declare with 'let' instead of 'var'", (string?)fix!["title"]);
        var edits = fix["edit"]!["changes"]![Uri]!.AsArray();
        Assert.Equal("let", (string?)Assert.Single(edits)!["newText"]);
    }

    [Fact]
    public async Task CodeActionsOfferTheLongLiteralQuickFix()
    {
        const string overflow = "fn main() -> Void { print(9999999999); }\n";
        var session = await RunAsync(
            DidOpen(Uri, overflow),
            RangeRequest(1, "textDocument/codeAction", Uri, overflow));

        var actions = session.Result(1)!.AsArray();
        var fix = Assert.Single(actions, static action => (string?)action!["kind"] == "quickfix");
        var edits = fix!["edit"]!["changes"]![Uri]!.AsArray();
        Assert.Equal("L", (string?)Assert.Single(edits)!["newText"]);
    }

    private static byte[] RangeRequest(int id, string method, string uri, string text)
    {
        var lines = text.Split('\n');
        var endLine = lines.Length - 1;
        var endCharacter = lines[^1].Length;
        var parameters = new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["range"] = new JsonObject
            {
                ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter }
            },
            ["context"] = new JsonObject { ["diagnostics"] = new JsonArray() }
        };
        return Request(id, method, parameters.ToJsonString());
    }
}
