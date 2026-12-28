using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Vela.Backend;

namespace Vela.LanguageServer;

/// <summary>Minimal JSON-RPC language server over stdio with Content-Length framing.</summary>
/// <remarks>
/// Every message is handled in isolation: malformed input yields a JSON-RPC error (requests) or a stderr line
/// (notifications) and the server keeps serving. Diagnostics run on a background loop that compiles only the newest
/// pending version of each document, and all output goes through a single serialized writer. Language feature
/// requests reuse the same per-version compilation (see <see cref="VelaWorkspace"/>).
/// </remarks>
public sealed partial class LspServer : IDisposable
{
    private const int ParseError = -32700;
    private const int InvalidRequest = -32600;
    private const int MethodNotFound = -32601;
    private const int InternalError = -32603;

    // Room for "Content-Length: " + int.MaxValue + "\r\n\r\n"; the header is patched in once the payload size is known.
    private const int FrameHeaderReserve = 32;

    private static readonly TimeSpan DefaultDiagnosticsDelay = TimeSpan.FromMilliseconds(100);

    private readonly VelaWorkspace _workspace = new();
    private readonly PendingDiagnostics _pendingDiagnostics = new();
    private readonly SemaphoreSlim _diagnosticsSignal = new(0);
    private readonly CancellationTokenSource _flushDiagnostics = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly PooledBufferWriter _frame = new(4096);
    private readonly Utf8JsonWriter _json;
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly TextWriter _log;
    private readonly int _maxContentLength;
    private readonly TimeSpan? _diagnosticsDelay;
    private bool _shutdownRequested;
    private bool _exitRequested;

    public LspServer(Stream input, Stream output)
        : this(input, output, Console.Error, LspMessageReader.DefaultMaxContentLength, DefaultDiagnosticsDelay)
    {
    }

    /// <param name="diagnosticsDelay">
    /// How long a change waits for the next one, or <see langword="null"/> to publish the diagnostics only when the input
    /// ends. Then nothing runs beside the messages, and the same input always does the same work in the same order.
    /// </param>
    internal LspServer(Stream input, Stream output, TextWriter log, int maxContentLength, TimeSpan? diagnosticsDelay)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        ArgumentNullException.ThrowIfNull(log);
        ArgumentOutOfRangeException.ThrowIfNegative(maxContentLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(diagnosticsDelay ?? TimeSpan.Zero, TimeSpan.Zero);
        _log = TextWriter.Synchronized(log);
        _maxContentLength = maxContentLength;
        _diagnosticsDelay = diagnosticsDelay;
        _json = new Utf8JsonWriter(_frame);
    }

    /// <summary>Serves messages until <c>exit</c>, the end of the input or cancellation.</summary>
    /// <returns>The process exit code: 0 when <c>shutdown</c> was received, otherwise 1.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        using var stopDiagnostics = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var diagnosticsLoop = _diagnosticsDelay is null ? null : RunDiagnosticsLoopAsync(stopDiagnostics.Token);
        var inputEnded = false;
        try
        {
            inputEnded = await ServeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Pending diagnostics are still published when the input simply ended; exit and failures drop them.
            if (!inputEnded)
            {
                await stopDiagnostics.CancelAsync().ConfigureAwait(false);
            }

            if (_pendingDiagnostics.Complete())
            {
                _diagnosticsSignal.Release();
            }

            await _flushDiagnostics.CancelAsync().ConfigureAwait(false);
            await (diagnosticsLoop ?? RunDiagnosticsLoopAsync(stopDiagnostics.Token)).ConfigureAwait(false);
        }

        return _shutdownRequested ? 0 : 1;
    }

    public void Dispose()
    {
        _json.Dispose();
        _frame.Dispose();
        _writeLock.Dispose();
        _diagnosticsSignal.Dispose();
        _flushDiagnostics.Dispose();
    }

    /// <returns><see langword="true"/> when the input ended, <see langword="false"/> after exit or a transport failure.</returns>
    private async Task<bool> ServeAsync(CancellationToken cancellationToken)
    {
        using var reader = new LspMessageReader(_input, _maxContentLength);
        try
        {
            while (!_exitRequested)
            {
                var frame = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (frame.Kind == LspFrameKind.EndOfStream)
                {
                    return true;
                }

                try
                {
                    await HandleFrameAsync(frame, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    reader.ReleaseBody();
                }
            }

            return false;
        }
        catch (IOException exception)
        {
            _log.WriteLine($"vela-lsp: transport failure: {exception.Message}");
            return false;
        }
    }

    private async Task HandleFrameAsync(LspFrame frame, CancellationToken cancellationToken)
    {
        if (frame.Kind == LspFrameKind.InvalidContentLength)
        {
            _log.WriteLine("vela-lsp: dropped a message without a valid Content-Length header.");
            await SendErrorAsync(default, InvalidRequest, "Missing or invalid Content-Length header.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (frame.Kind == LspFrameKind.ContentTooLarge)
        {
            _log.WriteLine($"vela-lsp: skipped a {frame.ContentLength}-byte message (limit {_maxContentLength} bytes).");
            await SendErrorAsync(default, InvalidRequest, "Message exceeds the maximum Content-Length.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(frame.Body);

            // JsonDocument decodes strings lazily: invalid UTF-8 and unpaired surrogates only surface when a
            // string is read, which would otherwise escape mid-dispatch. Force every string (and reject
            // duplicate object properties) here, inside the parse-error boundary.
            ValidateJsonStrings(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            document?.Dispose();
            _log.WriteLine($"vela-lsp: parse error: {exception.Message}");
            await SendErrorAsync(default, ParseError, "Parse error.", cancellationToken).ConfigureAwait(false);
            return;
        }

        using (document)
        {
            await HandleMessageAsync(document.RootElement, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Forces decoding of every property name and string value so invalid UTF-8 and unpaired surrogates throw
    /// here instead of during dispatch; duplicate object properties are rejected the same way.
    /// </summary>
    private static void ValidateJsonStrings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!seen.Add(property.Name))
                    {
                        throw new InvalidOperationException($"Duplicate JSON property '{property.Name}'.");
                    }

                    ValidateJsonStrings(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ValidateJsonStrings(item);
                }

                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    private async Task HandleMessageAsync(JsonElement message, CancellationToken cancellationToken)
    {
        if (message.ValueKind != JsonValueKind.Object)
        {
            _log.WriteLine("vela-lsp: dropped a message that is not a JSON object.");
            await SendErrorAsync(default, InvalidRequest, "Invalid request: expected a JSON object.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var hasId = message.TryGetProperty("id"u8, out var id);
        if (hasId && id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
        {
            _log.WriteLine("vela-lsp: dropped a message with an invalid id.");
            await SendErrorAsync(default, InvalidRequest, "Invalid request: id must be a string or a number.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!message.TryGetProperty("jsonrpc"u8, out var jsonRpc)
            || jsonRpc.ValueKind != JsonValueKind.String
            || !jsonRpc.ValueEquals("2.0"u8))
        {
            _log.WriteLine("vela-lsp: dropped a message without \"jsonrpc\": \"2.0\".");
            await SendErrorAsync(id, InvalidRequest, "Invalid request: jsonrpc must be \"2.0\".", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var hasMethod = message.TryGetProperty("method"u8, out var method);
        if (!hasMethod && hasId && (message.TryGetProperty("result"u8, out _) || message.TryGetProperty("error"u8, out _)))
        {
            // A response to a server-to-client request; this server never sends one, so there is nothing to match.
            return;
        }

        if (!hasMethod || method.ValueKind != JsonValueKind.String)
        {
            _log.WriteLine("vela-lsp: dropped a message without a string method.");
            await SendErrorAsync(id, InvalidRequest, "Invalid request: method must be a string.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        try
        {
            await DispatchAsync(message, method, hasId, id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or IOException))
        {
            _log.WriteLine($"vela-lsp: '{method.GetString()}' failed: {exception}");
            if (hasId)
            {
                await SendErrorAsync(id, InternalError, "Internal error.", cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DispatchAsync(
        JsonElement message,
        JsonElement method,
        bool hasId,
        JsonElement id,
        CancellationToken cancellationToken)
    {
        if (hasId
            && (method.ValueEquals("exit"u8)
                || method.ValueEquals("initialized"u8)
                || method.ValueEquals("textDocument/didOpen"u8)
                || method.ValueEquals("textDocument/didChange"u8)
                || method.ValueEquals("textDocument/didClose"u8)))
        {
            // These methods are notifications: carrying an id makes the message a request for an operation
            // that has no result (and, for exit, must not end the session).
            await SendErrorAsync(id, InvalidRequest, $"Invalid request: '{method.GetString()}' is a notification and must not carry an id.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (method.ValueEquals("exit"u8))
        {
            _exitRequested = true;
            return;
        }

        if (_shutdownRequested)
        {
            // After shutdown only exit is honoured: requests fail with InvalidRequest and notifications are dropped.
            if (hasId)
            {
                await SendErrorAsync(id, InvalidRequest, "Server is shutting down.", cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var isInitialize = method.ValueEquals("initialize"u8);
        if (isInitialize || method.ValueEquals("shutdown"u8))
        {
            if (!hasId)
            {
                var name = method.GetString();
                _log.WriteLine($"vela-lsp: '{name}' was sent without an id.");
                await SendErrorAsync(default, InvalidRequest, $"{name} is a request and requires an id.", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            if (message.TryGetProperty("params"u8, out var parameters)
                && parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            {
                await SendErrorAsync(id, InvalidParams, "Invalid params: expected an object.", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            if (isInitialize)
            {
                await SendInitializeResultAsync(id, ClientSupportsPrepareRename(message), cancellationToken).ConfigureAwait(false);
                return;
            }

            _shutdownRequested = true;
            _pendingDiagnostics.Clear();
            await SendNullResultAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        var feature = GetFeature(method);
        if (feature != Feature.None)
        {
            if (!hasId)
            {
                var name = method.GetString();
                _log.WriteLine($"vela-lsp: '{name}' was sent without an id.");
                await SendErrorAsync(default, InvalidRequest, $"{name} is a request and requires an id.", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            await HandleFeatureAsync(feature, message, id, cancellationToken).ConfigureAwait(false);
            return;
        }

        bool wellFormed;
        if (method.ValueEquals("textDocument/didOpen"u8))
        {
            wellFormed = HandleDidOpen(message);
        }
        else if (method.ValueEquals("textDocument/didChange"u8))
        {
            wellFormed = HandleDidChange(message);
        }
        else if (method.ValueEquals("textDocument/didClose"u8))
        {
            wellFormed = HandleDidClose(message);
        }
        else
        {
            // Unknown notifications ("initialized", "$/cancelRequest", ...) are ignored; unknown requests are not.
            if (hasId)
            {
                await SendErrorAsync(id, MethodNotFound, $"Method not found: {method.GetString()}", cancellationToken)
                    .ConfigureAwait(false);
            }

            return;
        }

        if (!wellFormed)
        {
            _log.WriteLine($"vela-lsp: ignored malformed '{method.GetString()}' notification.");
        }
    }

    private bool HandleDidOpen(JsonElement message)
    {
        if (!TryGetTextDocument(message, out _, out var textDocument)
            || !TryGetString(textDocument, "uri"u8, out var uri)
            || !TryGetString(textDocument, "text"u8, out var text)
            || !TryGetVersion(textDocument, out var version))
        {
            return false;
        }

        ScheduleDiagnostics(_workspace.OpenDocument(uri, text, version));
        return true;
    }

    private bool HandleDidChange(JsonElement message)
    {
        if (!TryGetTextDocument(message, out var parameters, out var textDocument)
            || !TryGetString(textDocument, "uri"u8, out var uri)
            || !TryGetVersion(textDocument, out var version)
            || !parameters.TryGetProperty("contentChanges"u8, out var changes)
            || changes.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        // With full sync every change carries the whole document, so only the last one matters.
        var last = default(JsonElement);
        foreach (var change in changes.EnumerateArray())
        {
            last = change;
        }

        if (last.ValueKind == JsonValueKind.Undefined)
        {
            return true;
        }

        if (last.ValueKind != JsonValueKind.Object || !TryGetString(last, "text"u8, out var text))
        {
            return false;
        }

        if (_workspace.ChangeDocument(uri, text, version) is { } document)
        {
            ScheduleDiagnostics(document);
        }

        return true;
    }

    private bool HandleDidClose(JsonElement message)
    {
        if (!TryGetTextDocument(message, out _, out var textDocument) || !TryGetString(textDocument, "uri"u8, out var uri))
        {
            return false;
        }

        _workspace.CloseDocument(uri);
        _pendingDiagnostics.Remove(uri);
        return true;
    }

    private static bool TryGetTextDocument(JsonElement message, out JsonElement parameters, out JsonElement textDocument)
    {
        textDocument = default;
        return message.TryGetProperty("params"u8, out parameters)
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("textDocument"u8, out textDocument)
            && textDocument.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetString(JsonElement element, ReadOnlySpan<byte> name, [NotNullWhen(true)] out string? value)
    {
        if (element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString()!;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetVersion(JsonElement textDocument, out int version)
    {
        if (!textDocument.TryGetProperty("version"u8, out var property) || property.ValueKind == JsonValueKind.Null)
        {
            version = 1;
            return true;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out version))
        {
            return true;
        }

        version = 0;
        return false;
    }

    private void ScheduleDiagnostics(DocumentState document)
    {
        if (_pendingDiagnostics.Enqueue(document))
        {
            _diagnosticsSignal.Release();
        }
    }

    /// <summary>
    /// Single consumer of <see cref="_pendingDiagnostics"/>. After a wake-up it waits out the debounce delay so a burst
    /// of edits lands first, then compiles the newest snapshot of every pending document.
    /// </summary>
    private async Task RunDiagnosticsLoopAsync(CancellationToken stopToken)
    {
        try
        {
            while (true)
            {
                await _diagnosticsSignal.WaitAsync(stopToken).ConfigureAwait(false);
                if (_diagnosticsDelay is { } delay && delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, _flushDiagnostics.Token)
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                while (!stopToken.IsCancellationRequested && _pendingDiagnostics.TryDequeue(out var document))
                {
                    await PublishDiagnosticsAsync(document, stopToken).ConfigureAwait(false);
                }

                if (_pendingDiagnostics.IsCompleted)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
        }
    }

    private async Task PublishDiagnosticsAsync(DocumentState document, CancellationToken cancellationToken)
    {
        try
        {
            // The workspace compiles each version once and shares it with requests on that version. A snapshot that
            // was superseded or closed before its turn is skipped: its diagnostics would be discarded anyway.
            if (_workspace.Analyze(document) is not { } analysis)
            {
                return;
            }

            var compilation = analysis.Compilation;
            try
            {
                var project = LoadProject(document, cancellationToken);
                if (project?.SourceBundle?.GetOffset(DocumentPath.FromUri(document.Uri), 0) >= 0)
                {
                    compilation = project;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or VelaPackageException or ArgumentException)
            {
                // Retain single-file diagnostics if a package is incomplete while the editor saves it.
            }

            var reports = VelaWorkspace.BuildDiagnosticReports(compilation);
            if (compilation.SourceBundle is not null)
            {
                var path = DocumentPath.FromUri(document.Uri);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                reports = reports.Where(r => r.File.Equals(path, comparison)).ToArray();
            }

            // The result is stale when a newer version was queued or the document closed while it compiled.
            if (_pendingDiagnostics.Contains(document.Uri) || !_workspace.IsCurrent(document))
            {
                return;
            }

            await SendDiagnosticsAsync(document, reports, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.WriteLine($"vela-lsp: diagnostics for '{document.Uri}' failed: {exception}");
        }
    }

    private Task SendInitializeResultAsync(JsonElement id, bool prepareRename, CancellationToken cancellationToken)
        => SendAsync((Id: id, PrepareRename: prepareRename), static (writer, state) =>
        {
            WriteResponseStart(writer, state.Id);
            writer.WriteStartObject("result"u8);
            WriteCapabilities(writer, state.PrepareRename);
            writer.WriteStartObject("serverInfo"u8);
            writer.WriteString("name"u8, "vela-language-server"u8);
            writer.WriteString("version"u8, "0.1.0"u8);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private Task SendNullResultAsync(JsonElement id, CancellationToken cancellationToken)
        => SendAsync(id, static (writer, requestId) =>
        {
            WriteResponseStart(writer, requestId);
            writer.WriteNull("result"u8);
            writer.WriteEndObject();
        }, cancellationToken);

    /// <summary>Sends an error response; a default <paramref name="id"/> is written as <c>null</c>.</summary>
    private Task SendErrorAsync(JsonElement id, int code, string message, CancellationToken cancellationToken)
        => SendAsync((Id: id, Code: code, Message: message), static (writer, error) =>
        {
            WriteResponseStart(writer, error.Id);
            writer.WriteStartObject("error"u8);
            writer.WriteNumber("code"u8, error.Code);
            writer.WriteString("message"u8, error.Message);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private Task SendDiagnosticsAsync(
        DocumentState document,
        IReadOnlyList<DiagnosticReport> reports,
        CancellationToken cancellationToken)
        => SendAsync((Document: document, Reports: reports), static (writer, state) =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc"u8, "2.0"u8);
            writer.WriteString("method"u8, "textDocument/publishDiagnostics"u8);
            writer.WriteStartObject("params"u8);
            writer.WriteString("uri"u8, state.Document.Uri);
            writer.WriteNumber("version"u8, state.Document.Version);
            writer.WriteStartArray("diagnostics"u8);
            for (var i = 0; i < state.Reports.Count; i++)
            {
                var report = state.Reports[i];
                writer.WriteStartObject();
                writer.WriteStartObject("range"u8);
                WritePosition(writer, "start"u8, report.Line, report.Column);
                WritePosition(writer, "end"u8, report.EndLine, report.EndColumn);
                writer.WriteEndObject();
                writer.WriteNumber("severity"u8, report.Severity == "error" ? 1 : 2);
                writer.WriteString("code"u8, report.Code);
                writer.WriteString("source"u8, "vela"u8);
                writer.WriteString("message"u8, report.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private static void WriteResponseStart(Utf8JsonWriter writer, JsonElement id)
    {
        writer.WriteStartObject();
        writer.WriteString("jsonrpc"u8, "2.0"u8);
        if (id.ValueKind is JsonValueKind.String or JsonValueKind.Number)
        {
            writer.WritePropertyName("id"u8);
            id.WriteTo(writer);
        }
        else
        {
            writer.WriteNull("id"u8);
        }
    }

    private static void WritePosition(Utf8JsonWriter writer, ReadOnlySpan<byte> name, int line, int column)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("line"u8, Math.Max(0, line - 1));
        writer.WriteNumber("character"u8, Math.Max(0, column - 1));
        writer.WriteEndObject();
    }

    /// <summary>Serializes and writes one frame. Writers are serialized so frames from the diagnostics loop and
    /// the message loop never interleave.</summary>
    private async Task SendAsync<TState>(
        TState state,
        Action<Utf8JsonWriter, TState> writeMessage,
        CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var frame = BuildFrame(state, writeMessage);
            await _output.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Writes the JSON payload after a reserved prefix, then patches the header in front of it so the
    /// whole frame goes out in a single write from one pooled buffer. Caller must hold the write lock.</summary>
    private ReadOnlyMemory<byte> BuildFrame<TState>(TState state, Action<Utf8JsonWriter, TState> writeMessage)
    {
        _frame.Reset();
        _frame.GetSpan(FrameHeaderReserve);
        _frame.Advance(FrameHeaderReserve);
        _json.Reset(_frame);
        writeMessage(_json, state);
        _json.Flush();

        Span<byte> header = stackalloc byte[FrameHeaderReserve];
        "Content-Length: "u8.CopyTo(header);
        var headerLength = "Content-Length: "u8.Length;
        Utf8Formatter.TryFormat(_frame.WrittenCount - FrameHeaderReserve, header[headerLength..], out var digits);
        headerLength += digits;
        "\r\n\r\n"u8.CopyTo(header[headerLength..]);
        headerLength += 4;

        var start = FrameHeaderReserve - headerLength;
        var frame = _frame.WrittenMemory;
        header[..headerLength].CopyTo(frame.Span[start..]);
        return frame[start..];
    }
}
