using System.Text.Json.Nodes;
using Xunit;
using static Vela.LanguageServer.Tests.LspTestHost;

namespace Vela.LanguageServer.Tests;

public sealed class LspServerTests
{
    private const string DocumentUri = "file:///C:/vela/tests/document.vela";

    [Fact]
    public async Task InitializeReturnsCapabilities()
    {
        var session = await RunAsync(Request(1, "initialize"));

        var result = session.Response(1)["result"]!;
        Assert.Equal(1, (int)result["capabilities"]!["textDocumentSync"]!);
        Assert.Equal("vela-language-server", (string?)result["serverInfo"]!["name"]);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize" """)]
    [InlineData("")]
    public async Task MalformedJsonGetsParseErrorAndServerKeepsServing(string body)
    {
        var session = await RunAsync(Frame(body), Request(42, "initialize"));

        var error = Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32700, LspSession.ErrorCode(error));
        Assert.NotNull(session.Response(42)["result"]);
        Assert.Contains("parse error", session.Log, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Content-Length: -1\r\n\r\n")]
    [InlineData("Content-Length: abc\r\n\r\n")]
    [InlineData("Content-Length: \r\n\r\n")]
    [InlineData("Content-Length: 99999999999999999999999\r\n\r\n")]
    [InlineData("Content-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n")]
    public async Task InvalidContentLengthIsRejectedAndServerKeepsServing(string header)
    {
        var session = await RunAsync(Raw(header), Request(42, "initialize"));

        var error = Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32600, LspSession.ErrorCode(error));
        Assert.NotNull(session.Response(42)["result"]);
        Assert.Contains("Content-Length", session.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NegativeContentLengthWithBodyResynchronisesOnTheNextHeader()
    {
        var session = await RunAsync(
            Raw("""Content-Length: -1""" + "\r\n\r\n" + """{"jsonrpc":"2.0","id":1,"method":"initialize"}"""),
            Request(42, "initialize"));

        Assert.Single(session.ErrorsWithoutId);
        Assert.False(session.HasResponse(1));
        Assert.NotNull(session.Response(42)["result"]);
    }

    [Fact]
    public async Task OversizedContentLengthIsSkippedAndServerKeepsServing()
    {
        var session = await RunAsync(
            [Raw("Content-Length: 5000\r\n\r\n"), Raw(new string('x', 5000)), Request(42, "initialize")],
            maxContentLength: 1024,
            diagnosticsDelay: TimeSpan.Zero);

        var error = Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32600, LspSession.ErrorCode(error));
        Assert.NotNull(session.Response(42)["result"]);
        Assert.Contains("5000-byte", session.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutADelayTheDiagnosticsWaitForTheEndOfTheInput()
    {
        const string uri = "file:///main.vela";
        var session = await RunAsync(
            [Request(1, "initialize"), DidOpen(uri, InvalidSource), DidChange(uri, ValidSource, version: 2), DocumentRequest(2, "textDocument/documentSymbol", uri)],
            maxContentLength: 4096,
            diagnosticsDelay: null);

        Assert.Equal(["1", "2", "textDocument/publishDiagnostics"], session.Messages.Select(static message => (message["id"] ?? message["method"])!.ToString()));
        Assert.Equal(2, (int)session.Messages[2]["params"]!["version"]!);
    }

    [Fact]
    public async Task ContentLengthAtTheLimitIsAccepted()
    {
        const string body = """{"jsonrpc":"2.0","id":42,"method":"initialize"}""";

        var session = await RunAsync([Frame(body)], maxContentLength: body.Length, diagnosticsDelay: TimeSpan.Zero);

        Assert.Empty(session.ErrorsWithoutId);
        Assert.NotNull(session.Response(42)["result"]);
    }

    [Theory]
    [InlineData("2147483647")]
    [InlineData("1099511627776")]
    public async Task HugeContentLengthIsNotBufferedAndDoesNotCrash(string contentLength)
    {
        var session = await RunAsync(Raw($"Content-Length: {contentLength}\r\n\r\n{{\"jsonrpc\":\"2.0\"}}"));

        var error = Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32600, LspSession.ErrorCode(error));
        Assert.Equal(1, session.ExitCode);
    }

    [Fact]
    public async Task HeaderNamesAreCaseInsensitive()
    {
        var body = """{"jsonrpc":"2.0","id":42,"method":"initialize"}""";
        var session = await RunAsync(
            Raw($"content-type: application/vscode-jsonrpc; charset=utf-8\r\nCONTENT-LENGTH:{body.Length}\r\n\r\n{body}"));

        Assert.NotNull(session.Response(42)["result"]);
    }

    [Fact]
    public async Task BodyLargerThanTheReadBufferIsServed()
    {
        var padding = new string('p', LspMessageReader.ReadBufferSize * 3);
        var session = await RunAsync(Request(42, "vela/unknown", $$"""{"padding":"{{padding}}"}"""));

        Assert.Equal(-32601, LspSession.ErrorCode(session.Response(42)));
    }

    [Theory]
    [InlineData("shutdown")]
    [InlineData("initialize")]
    public async Task RequestWithoutIdGetsInvalidRequest(string method)
    {
        var session = await RunAsync(Notification(method), Request(42, "initialize"));

        var error = Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32600, LspSession.ErrorCode(error));

        // The id-less shutdown must not have shut the server down.
        Assert.NotNull(session.Response(42)["result"]);
        Assert.Equal(1, session.ExitCode);
    }

    [Fact]
    public async Task UnknownRequestGetsMethodNotFoundAndUnknownNotificationIsIgnored()
    {
        var session = await RunAsync(
            Request(7, "vela/unknown"),
            Notification("vela/unknownNotification"),
            Frame("""{"jsonrpc":"2.0","id":"abc","method":"vela/unknown"}"""));

        Assert.Equal(2, session.Messages.Count);
        Assert.Equal(-32601, LspSession.ErrorCode(session.Response(7)));
        var stringIdResponse = Assert.Single(
            session.Messages,
            static message => message["id"] is JsonValue id && id.TryGetValue<string>(out var value) && value == "abc");
        Assert.Equal(-32601, LspSession.ErrorCode(stringIdResponse));
    }

    [Theory]
    [InlineData("[1,2,3]", null)]
    [InlineData("42", null)]
    [InlineData("""{"jsonrpc":"2.0","id":{"nested":1},"method":"initialize"}""", null)]
    [InlineData("""{"jsonrpc":"2.0","id":5,"method":17}""", 5)]
    [InlineData("""{"jsonrpc":"2.0","id":6}""", 6)]
    public async Task InvalidRequestShapesGetInvalidRequest(string body, int? expectedId)
    {
        var session = await RunAsync(Frame(body), Request(42, "initialize"));

        var error = expectedId is { } id ? session.Response(id) : Assert.Single(session.ErrorsWithoutId);
        Assert.Equal(-32600, LspSession.ErrorCode(error));
        Assert.NotNull(session.Response(42)["result"]);
    }

    [Fact]
    public async Task ClientResponsesAreIgnored()
    {
        var session = await RunAsync(
            Frame("""{"jsonrpc":"2.0","id":9,"result":null}"""),
            Frame("""{"jsonrpc":"2.0","id":10,"error":{"code":-1,"message":"no"}}"""));

        Assert.Empty(session.Messages);
    }

    [Fact]
    public async Task MalformedNotificationParamsAreLoggedAndIgnored()
    {
        var session = await RunAsync(
            Notification("textDocument/didOpen", """{"textDocument":{"uri":5,"text":"x"}}"""),
            Notification("textDocument/didOpen", $$$"""{"textDocument":{"uri":"{{{DocumentUri}}}","text":"x","version":"one"}}"""),
            Notification("textDocument/didChange", $$"""{"textDocument":{"uri":"{{DocumentUri}}","version":2},"contentChanges":"nope"}"""),
            Notification("textDocument/didClose", """{"textDocument":null}"""),
            Notification("textDocument/didOpen", "[]"),
            Request(42, "initialize"));

        Assert.Contains("malformed 'textDocument/didOpen'", session.Log, StringComparison.Ordinal);
        Assert.Contains("malformed 'textDocument/didChange'", session.Log, StringComparison.Ordinal);
        Assert.Contains("malformed 'textDocument/didClose'", session.Log, StringComparison.Ordinal);
        Assert.Empty(session.Diagnostics);
        var response = Assert.Single(session.Messages);
        Assert.Equal(42, (int)response["id"]!);
    }

    [Fact]
    public async Task ShutdownThenExitStopsWithExitCodeZero()
    {
        var session = await RunAsync(Request(1, "shutdown"), Notification("exit"), Request(2, "initialize"));

        var response = session.Response(1);
        Assert.True(response.TryGetPropertyValue("result", out var result));
        Assert.Null(result);
        Assert.False(session.HasResponse(2));
        Assert.Equal(0, session.ExitCode);
    }

    [Fact]
    public async Task ExitWithoutShutdownReturnsOne()
    {
        var session = await RunAsync(Notification("exit"), Request(2, "initialize"));

        Assert.Empty(session.Messages);
        Assert.Equal(1, session.ExitCode);
    }

    [Fact]
    public async Task RequestsAfterShutdownFailWithInvalidRequest()
    {
        var session = await RunAsync(
            Request(1, "shutdown"),
            Request(2, "initialize"),
            DidOpen(DocumentUri, InvalidSource),
            Notification("exit"));

        Assert.Equal(-32600, LspSession.ErrorCode(session.Response(2)));
        Assert.Empty(session.Diagnostics);
        Assert.Equal(0, session.ExitCode);
    }

    [Fact]
    public async Task DidOpenPublishesDiagnosticsForTheDocument()
    {
        var session = await RunAsync(DidOpen(DocumentUri, InvalidSource, version: 3));

        var publish = Assert.Single(session.Diagnostics);
        var parameters = publish["params"]!;
        Assert.Equal(DocumentUri, (string?)parameters["uri"]);
        Assert.Equal(3, (int)parameters["version"]!);
        var diagnostics = parameters["diagnostics"]!.AsArray();
        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, diagnostic => (int)diagnostic!["severity"]! == 1);
        Assert.All(diagnostics, diagnostic => Assert.Equal("vela", (string?)diagnostic!["source"]));
    }

    [Fact]
    public async Task ValidDocumentPublishesEmptyDiagnostics()
    {
        var session = await RunAsync(DidOpen(DocumentUri, ValidSource));

        var publish = Assert.Single(session.Diagnostics);
        Assert.Empty(publish["params"]!["diagnostics"]!.AsArray());
    }

    [Fact]
    public async Task RapidEditsCompileOnlyTheNewestVersion()
    {
        var frames = new List<byte[]> { DidOpen(DocumentUri, InvalidSource) };
        for (var version = 2; version <= 20; version++)
        {
            frames.Add(DidChange(DocumentUri, InvalidSource, version));
        }

        frames.Add(DidChange(DocumentUri, ValidSource, 21));

        // A long debounce holds the first compile back until the burst has landed; end of input flushes it.
        var session = await RunAsync(frames, LspMessageReader.DefaultMaxContentLength, TimeSpan.FromSeconds(10));

        var publish = Assert.Single(session.Diagnostics);
        Assert.Equal(21, (int)publish["params"]!["version"]!);
        Assert.Empty(publish["params"]!["diagnostics"]!.AsArray());
    }

    [Fact]
    public async Task ClosedDocumentIsNotPublished()
    {
        var session = await RunAsync(
            [DidOpen(DocumentUri, InvalidSource), Notification("textDocument/didClose", $$$"""{"textDocument":{"uri":"{{{DocumentUri}}}"}}""")],
            LspMessageReader.DefaultMaxContentLength,
            TimeSpan.FromSeconds(10));

        Assert.Empty(session.Diagnostics);
    }

    [Fact]
    public async Task ConcurrentDiagnosticsAndResponsesNeverInterleave()
    {
        const int documentCount = 25;
        var frames = new List<byte[]>();
        for (var i = 0; i < documentCount; i++)
        {
            frames.Add(DidOpen($"file:///C:/vela/tests/document{i}.vela", InvalidSource));
            frames.Add(Request(100 + i, "vela/unknown"));
        }

        // Decoding every frame proves no two writes interleaved on the output stream.
        var session = await RunAsync([.. frames]);

        Assert.Equal(documentCount, session.Diagnostics.Count);
        for (var i = 0; i < documentCount; i++)
        {
            Assert.Equal(-32601, LspSession.ErrorCode(session.Response(100 + i)));
        }
    }

    [Fact]
    public async Task ServerHandlesInputDeliveredOneByteAtATime()
    {
        var session = await RunAsync(
            [Raw("Content-Length: -1\r\n\r\n"), Request(1, "initialize"), DidOpen(DocumentUri, ValidSource), Request(2, "shutdown")],
            LspMessageReader.DefaultMaxContentLength,
            TimeSpan.Zero,
            static bytes => new TrickleStream(bytes));

        Assert.Single(session.ErrorsWithoutId);
        Assert.NotNull(session.Response(1)["result"]);
        Assert.True(session.Response(2).ContainsKey("result"));
        Assert.Equal(0, session.ExitCode);
    }

    [Fact]
    public void PublicConstructorRejectsNullStreams()
    {
        using var stream = new MemoryStream();

        Assert.Throws<ArgumentNullException>(() => new LspServer(null!, stream));
        Assert.Throws<ArgumentNullException>(() => new LspServer(stream, null!));
    }
}
