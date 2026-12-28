using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Vela.LanguageServer.Tests;

/// <summary>Drives <see cref="LspServer"/> over in-memory streams and decodes the frames it writes back.</summary>
internal static class LspTestHost
{
    public const string ValidSource = "include vela.core;\n\nfn main() -> Int {\n    return 0;\n}\n";

    public const string InvalidSource = "include vela.core;\n\nfn main() -> Int {\n    let answer: Int = 42;\n    answer = 43;\n    return 0;\n}\n";

    public static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        return [.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body];
    }

    public static byte[] Raw(string text) => Encoding.UTF8.GetBytes(text);

    public static byte[] Request(int id, string method, string parameters = "{}")
        => Frame($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{parameters}}}""");

    public static byte[] Notification(string method, string parameters = "{}")
        => Frame($$"""{"jsonrpc":"2.0","method":"{{method}}","params":{{parameters}}}""");

    public static byte[] DidOpen(string uri, string text, int version = 1)
        => Notification("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject
            {
                ["uri"] = uri,
                ["languageId"] = "vela",
                ["version"] = version,
                ["text"] = text,
            },
        }.ToJsonString());

    public static byte[] DidChange(string uri, string text, int version)
        => Notification("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
        }.ToJsonString());

    /// <summary>A request on a document, with an optional position and extra params.</summary>
    public static byte[] DocumentRequest(
        int id,
        string method,
        string uri,
        (int Line, int Character)? position = null,
        JsonObject? extra = null)
    {
        var parameters = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } };
        if (position is { } at)
        {
            parameters["position"] = new JsonObject { ["line"] = at.Line, ["character"] = at.Character };
        }

        if (extra is not null)
        {
            foreach (var property in extra)
            {
                parameters[property.Key] = property.Value?.DeepClone();
            }
        }

        return Request(id, method, parameters.ToJsonString());
    }

    /// <summary>The LSP position of <paramref name="fragment"/> in <paramref name="text"/>, moved by <paramref name="delta"/>.</summary>
    public static (int Line, int Character) PositionOf(string text, string fragment, int delta = 0)
    {
        var offset = text.IndexOf(fragment, StringComparison.Ordinal);
        Assert.True(offset >= 0, $"'{fragment}' does not occur in the document.");
        return PositionAt(text, offset + delta);
    }

    /// <summary>Converts a UTF-16 offset of a '\n'-separated text to an LSP position.</summary>
    public static (int Line, int Character) PositionAt(string text, int offset)
    {
        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var line = text.AsSpan(0, lineStart).Count('\n');
        return (line, offset - lineStart);
    }

    public static Task<LspSession> RunAsync(params byte[][] frames)
        => RunAsync(frames, LspMessageReader.DefaultMaxContentLength, TimeSpan.Zero);

    public static async Task<LspSession> RunAsync(
        IEnumerable<byte[]> frames,
        int maxContentLength,
        TimeSpan? diagnosticsDelay,
        Func<byte[], Stream>? createInput = null)
    {
        var bytes = frames.SelectMany(static frame => frame).ToArray();
        using var input = createInput?.Invoke(bytes) ?? new MemoryStream(bytes);
        using var output = new MemoryStream();
        using var log = new StringWriter(CultureInfo.InvariantCulture);
        using var server = new LspServer(input, output, log, maxContentLength, diagnosticsDelay);
        var exitCode = await server.RunAsync().WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        return new LspSession(exitCode, DecodeFrames(output.ToArray()), log.ToString());
    }

    private static List<JsonObject> DecodeFrames(byte[] data)
    {
        const string prefix = "Content-Length: ";
        var messages = new List<JsonObject>();
        var position = 0;
        while (position < data.Length)
        {
            var headerLength = data.AsSpan(position).IndexOf("\r\n\r\n"u8);
            Assert.True(headerLength > 0, "Output ends with a truncated frame header.");
            var header = Encoding.ASCII.GetString(data, position, headerLength);
            Assert.StartsWith(prefix, header, StringComparison.Ordinal);
            var length = int.Parse(header.AsSpan(prefix.Length), CultureInfo.InvariantCulture);
            position += headerLength + 4;
            Assert.True(position + length <= data.Length, "Output ends with a truncated frame body.");
            messages.Add(JsonNode.Parse(data.AsSpan(position, length))!.AsObject());
            position += length;
        }

        return messages;
    }
}

/// <summary>Everything a server run produced: exit code, decoded output frames and the stderr log.</summary>
internal sealed record LspSession(int ExitCode, IReadOnlyList<JsonObject> Messages, string Log)
{
    public JsonObject Response(int id)
        => Assert.Single(Messages, message => message["id"] is JsonValue value
            && value.TryGetValue<int>(out var actual)
            && actual == id);

    public bool HasResponse(int id)
        => Messages.Any(message => message["id"] is JsonValue value && value.TryGetValue<int>(out var actual) && actual == id);

    public IReadOnlyList<JsonObject> ErrorsWithoutId
        => [.. Messages.Where(static message => message.TryGetPropertyValue("id", out var id)
            && id is null
            && message["error"] is JsonObject)];

    public IReadOnlyList<JsonObject> Diagnostics
        => [.. Messages.Where(static message => (string?)message["method"] == "textDocument/publishDiagnostics")];

    public static int ErrorCode(JsonObject response) => (int)response["error"]!["code"]!;

    /// <summary>Gets the result of the response to <paramref name="id"/>, asserting it is not an error.</summary>
    public JsonNode? Result(int id)
    {
        var response = Response(id);
        Assert.False(response.ContainsKey("error"), response.ToJsonString());
        Assert.True(response.TryGetPropertyValue("result", out var result));
        return result;
    }
}
