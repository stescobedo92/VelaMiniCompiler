using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Vela.DebugAdapter;
using Vela.LanguageServer;

namespace Vela.Fuzz;

/// <summary>A server that reads <c>Content-Length</c> frames from an editor.</summary>
/// <remarks>
/// Data that starts with <c>Content-</c> is the raw stream. In any other data each line is the body of one message, and
/// the target adds the frame, because a fuzzer cannot keep a length and a body in step.
/// </remarks>
internal abstract class ProtocolTarget : FuzzTarget
{
    protected static MemoryStream Frame(ReadOnlySpan<byte> data, Predicate<byte[]>? accept = null)
    {
        var stream = new MemoryStream();
        if (data.StartsWith("Content-"u8))
        {
            stream.Write(data);
        }
        else
        {
            foreach (var line in data.Split((byte)'\n'))
            {
                var body = data[line].ToArray();
                if (accept is null || accept(body))
                {
                    stream.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n\r\n")));
                    stream.Write(body);
                }
            }
        }

        stream.Position = 0;
        return stream;
    }

    protected static byte[] Framed(string body) =>
        Bytes(string.Create(CultureInfo.InvariantCulture, $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}"));
}

/// <summary>The language server, including the semantic analysis of the documents that the messages open.</summary>
internal sealed class LanguageServerTarget : ProtocolTarget
{
    private const string Uri = "file:///fuzz/main.vela";

    // Without needless escapes, so that a change to the message is a change to the program inside it.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override void Run(ReadOnlySpan<byte> data)
    {
        using var input = Frame(data);
        using var output = new MemoryStream();
        using var log = new FailureLog();

        // Diagnostics that run beside the messages would give the same input another coverage each time.
        using (var server = new LspServer(input, output, log, maxContentLength: 1024 * 1024, diagnosticsDelay: null))
        {
            _ = server.RunAsync().GetAwaiter().GetResult();
        }

        // The server survives an unexpected exception and logs it. For this target it is a finding all the same.
        Require(log.Failure is null, log.Failure ?? "");
    }

    public override IEnumerable<byte[]> Seeds(string repository)
    {
        const string Document = $"\"textDocument\":{{\"uri\":\"{Uri}\"}}";
        const string Position = Document + ",\"position\":{\"line\":1,\"character\":8}";
        const string Range = Document + ",\"range\":{\"start\":{\"line\":0,\"character\":0},\"end\":{\"line\":9,\"character\":0}}";
        var initialize = Request("initialize", "\"capabilities\":{}");
        var requests = new[]
        {
            Request("textDocument/hover", Position),
            Request("textDocument/definition", Position),
            Request("textDocument/references", Position + ",\"context\":{\"includeDeclaration\":true}"),
            Request("textDocument/documentHighlight", Position),
            Request("textDocument/completion", Position),
            Request("textDocument/signatureHelp", Position),
            Request("textDocument/prepareRename", Position),
            Request("textDocument/rename", Position + ",\"newName\":\"b\""),
            Request("textDocument/documentSymbol", Document),
            Request("textDocument/semanticTokens/full", Document),
            Request("textDocument/formatting", Document),
            Request("textDocument/inlayHint", Range),
            Request("textDocument/codeAction", Range + ",\"context\":{\"diagnostics\":[]}")
        };
        var programs = Files(repository, "*.vela", maximumBytes: 1024).Take(2 * requests.Length).ToArray();
        for (var index = 0; index < programs.Length; index++)
        {
            yield return Bytes(string.Join('\n', initialize, Open(Encoding.UTF8.GetString(programs[index])), requests[index % requests.Length]));
        }

        yield return Bytes(string.Join(
            '\n',
            Open("fn main() {}\n"),
            Notification(
                "textDocument/didChange",
                $"\"textDocument\":{{\"uri\":\"{Uri}\",\"version\":2}},\"contentChanges\":[{{\"text\":\"fn main() {{ print(1) }}\"}}]"),
            Notification("textDocument/didClose", Document),
            Request("shutdown", ""),
            Notification("exit", "")));
        yield return Framed(initialize);

        // The log repeats this name, and that does not make it a failure of the server.
        const string Name = "\\nvela-lsp: 'a' failed: ";
        yield return Bytes($"{{\"{Name}\":0,\"{Name}\":1}}");
    }

    private static string Open(string text) =>
        Notification(
            "textDocument/didOpen",
            $"\"textDocument\":{{\"uri\":\"{Uri}\",\"languageId\":\"vela\",\"version\":1,\"text\":{JsonSerializer.Serialize(text, Readable)}}}");

    private static string Request(string method, string parameters) =>
        $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{method}\",\"params\":{{{parameters}}}}}";

    private static string Notification(string method, string parameters) =>
        $"{{\"jsonrpc\":\"2.0\",\"method\":\"{method}\",\"params\":{{{parameters}}}}}";

    /// <summary>Finds the failures in the log of the server by the start of each entry, because the rest can repeat the input.</summary>
    private sealed class FailureLog : StringWriter
    {
        public string? Failure { get; private set; }

        public override void WriteLine(string? value)
        {
            var isMethod = value!.StartsWith("vela-lsp: '", StringComparison.Ordinal)
                && !value.EndsWith("' was sent without an id.", StringComparison.Ordinal);
            if (isMethod || value.StartsWith("vela-lsp: diagnostics for '", StringComparison.Ordinal))
            {
                Failure ??= value;
            }
        }
    }
}

/// <summary>The debug adapter up to the point where it would start the program.</summary>
/// <remarks>
/// A launch request names the program to start, which an editor may do and a fuzzer must not. Messages that set the
/// path of the compiler are dropped, and eng/tests/fuzz.sh runs without a <c>vela</c> on the path.
/// </remarks>
internal sealed class DebugAdapterTarget : ProtocolTarget
{
    private static ReadOnlySpan<byte> CompilerPath => "velaPath"u8;

    public override void Run(ReadOnlySpan<byte> data)
    {
        // The raw stream is for the frame parser. An escape could hide the property from this check.
        if (data.StartsWith("Content-"u8) && (data.Contains((byte)'\\') || data.IndexOf(CompilerPath) >= 0))
        {
            return;
        }

        using var input = Frame(data, IsSafe);
        using var output = new MemoryStream();
        using var server = new DapServer(input, output);
        _ = server.RunAsync().GetAwaiter().GetResult();
    }

    public override IEnumerable<byte[]> Seeds(string repository)
    {
        yield return Bytes("""
            {"seq":1,"type":"request","command":"initialize","arguments":{"adapterID":"vela"}}
            {"seq":2,"type":"request","command":"launch","arguments":{"program":"main.vela","args":["a"],"stopOnEntry":true}}
            {"seq":3,"type":"request","command":"setBreakpoints","arguments":{"source":{"path":"main.vela"},"breakpoints":[{"line":2}]}}
            {"seq":4,"type":"request","command":"configurationDone"}
            {"seq":5,"type":"request","command":"threads"}
            {"seq":6,"type":"request","command":"stackTrace","arguments":{"threadId":1}}
            {"seq":7,"type":"request","command":"scopes","arguments":{"frameId":1}}
            {"seq":8,"type":"request","command":"variables","arguments":{"variablesReference":1}}
            {"seq":9,"type":"request","command":"evaluate","arguments":{"expression":"a.b[0]"}}
            {"seq":10,"type":"request","command":"disconnect"}
            """);
        yield return Framed("""{"seq":1,"type":"request","command":"initialize"}""");
    }

    private static bool IsSafe(byte[] body)
    {
        try
        {
            using var message = JsonDocument.Parse(body);
            return !NamesCompiler(message.RootElement);
        }
        catch (JsonException)
        {
            // The server reads the message with the same parser, so it rejects it too.
            return true;
        }
        catch (InvalidOperationException)
        {
            // A name that is not valid text. The server can still find the names after it.
            return false;
        }
    }

    private static bool NamesCompiler(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(property => property.NameEquals(CompilerPath) || NamesCompiler(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(NamesCompiler),
        _ => false
    };
}
