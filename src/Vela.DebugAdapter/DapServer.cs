using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.DebugAdapter;

/// <summary>
/// A Debug Adapter Protocol server for Vela programs. The adapter launches the program through
/// <c>vela run</c> with statement hooks compiled in; the program connects back over a loopback socket and
/// stops at breakpoints (or statement by statement while stepping), which this server translates into DAP
/// stopped/continued flow. Stops carry a bounded snapshot of the visible variables, which backs the
/// scopes/variables requests and read-only path evaluation; values are never invented while running.
/// </summary>
internal sealed class DapServer : IDisposable
{
    private const int MainThreadId = 1;
    private const int LocalsReference = 1;

    /// <summary>Maximum accepted DAP message body (16 MiB); larger frames are rejected before allocating.</summary>
    internal const int MaxMessageBytes = 16 * 1024 * 1024;

    /// <summary>Longest accepted first line of a connection to the debug port. The one of a program has about 100 characters.</summary>
    internal const int MaxHelloLength = 4096;

    /// <summary>Connections that can wait at the same time without having said who they are.</summary>
    internal const int MaxWaitingConnections = 64;

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly Lock _writeGate = new();
    private readonly Dictionary<string, SortedSet<int>> _breakpoints = new(StringComparer.OrdinalIgnoreCase);
    private int _sequence;
    private bool _disconnectRequested;
    private LaunchConfig? _launch;
    private DebugSession? _session;

    public DapServer(Stream input, Stream output)
    {
        _input = input;
        _output = output;
    }

    private sealed record LaunchConfig(string Program, string[] Args, string? Cwd, bool StopOnEntry, string? VelaPath);

    /// <summary>One variable (or child member/item) in a stopped snapshot sent by the debuggee.</summary>
    internal sealed record DebugVariableSnapshot(string Name, string Type, string Value, IReadOnlyList<DebugVariableSnapshot> Children);

    /// <summary>The result of evaluating a read-only path or literal against a stopped snapshot.</summary>
    internal sealed record DebugEvaluation(string Value, string Type, DebugVariableSnapshot? Node);

    /// <summary>Runs the message loop until the client disconnects or the input closes.</summary>
    /// <returns>Zero on a clean shutdown.</returns>
    public async Task<int> RunAsync()
    {
        try
        {
            while (!_disconnectRequested && await ReadMessageAsync().ConfigureAwait(false) is { } body)
            {
                using var document = JsonDocument.Parse(body);
                await HandleAsync(document.RootElement).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException)
        {
            await Console.Error.WriteLineAsync($"vela-dap: {exception.Message}").ConfigureAwait(false);
            return 1;
        }
        finally
        {
            _session?.Kill();
            _session?.Dispose();
        }

        return 0;
    }

    private async Task HandleAsync(JsonElement message)
    {
        if (!message.TryGetProperty("command", out var commandElement) || commandElement.GetString() is not { } command)
        {
            return;
        }

        var requestSeq = message.TryGetProperty("seq", out var seqElement) && seqElement.TryGetInt32(out var seqValue) ? seqValue : 0;
        try
        {
            await HandleRequestAsync(message, command, requestSeq).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception) when (exception is not ObjectDisposedException)
        {
            // JsonElement reports in this way an argument that is missing, has another type or is not a text of Unicode.
            SendResponse(requestSeq, command, success: false, message: $"The arguments of '{command}' are not valid.");
        }
    }

    private async Task HandleRequestAsync(JsonElement message, string command, int requestSeq)
    {
        var arguments = message.TryGetProperty("arguments", out var argsElement) ? argsElement : default;
        switch (command)
        {
            case "initialize":
                SendResponse(requestSeq, command, success: true, static (writer, _) => WriteCapabilities(writer));
                break;
            case "launch":
                await HandleLaunchAsync(requestSeq, arguments).ConfigureAwait(false);
                break;
            case "setBreakpoints":
                HandleSetBreakpoints(requestSeq, arguments);
                break;
            case "configurationDone":
                await HandleConfigurationDoneAsync(requestSeq).ConfigureAwait(false);
                break;
            case "continue":
                _session?.Resume(step: false);
                SendResponse(requestSeq, command, success: true, static (writer, _) =>
                {
                    writer.WriteStartObject("body");
                    writer.WriteBoolean("allThreadsContinued", true);
                    writer.WriteEndObject();
                });
                break;
            case "next":
            case "stepIn":
                _session?.Resume(step: true);
                SendResponse(requestSeq, command, success: true);
                break;
            case "stepOut":
                // Statement granularity has no call frames yet, so step-out behaves like continue.
                _session?.Resume(step: false);
                SendResponse(requestSeq, command, success: true);
                break;
            case "pause":
                _session?.Pause();
                SendResponse(requestSeq, command, success: true);
                break;
            case "threads":
                SendResponse(requestSeq, command, success: true, static (writer, _) =>
                {
                    writer.WriteStartObject("body");
                    writer.WriteStartArray("threads");
                    writer.WriteStartObject();
                    writer.WriteNumber("id", MainThreadId);
                    writer.WriteString("name", "main");
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
                break;
            case "stackTrace":
                SendResponse(requestSeq, command, success: true, (writer, _) => WriteStackTrace(writer));
                break;
            case "scopes":
                SendResponse(requestSeq, command, success: true, static (writer, _) =>
                {
                    writer.WriteStartObject("body");
                    writer.WriteStartArray("scopes");
                    writer.WriteStartObject();
                    writer.WriteString("name", "Locals");
                    writer.WriteNumber("variablesReference", 1);
                    writer.WriteBoolean("expensive", false);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
                break;
            case "variables":
                HandleVariables(requestSeq, arguments);
                break;
            case "evaluate":
                HandleEvaluate(requestSeq, arguments);
                break;
            case "disconnect":
            case "terminate":
                _session?.Kill();
                SendResponse(requestSeq, command, success: true);
                _disconnectRequested = true;
                break;
            default:
                if (message.TryGetProperty("seq", out _))
                {
                    SendResponse(requestSeq, command, success: false, message: $"Unsupported request '{command}'.");
                }

                break;
        }
    }

    private static void WriteCapabilities(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("body");
        writer.WriteBoolean("supportsConfigurationDoneRequest", true);
        writer.WriteBoolean("supportsEvaluateForHovers", true);
        writer.WriteBoolean("supportsStepBack", false);
        writer.WriteBoolean("supportsSetVariable", false);
        writer.WriteBoolean("supportTerminateDebuggee", true);
        writer.WriteBoolean("supportsGotoTargetsRequest", false);
        writer.WriteEndObject();
    }

    /// <summary>Validates one breakpoint line against a source file's current lines.</summary>
    /// <param name="lines">The file lines, or null when the file cannot be read.</param>
    /// <param name="line">The 1-based requested line.</param>
    /// <param name="message">Why the breakpoint is not verified, when it is not.</param>
    /// <returns>Whether an executable statement can stop on the line.</returns>
    internal static bool IsVerifiedBreakpoint(string[]? lines, int line, out string? message)
    {
        if (lines is null)
        {
            message = "The source file could not be read.";
            return false;
        }

        if (line < 1 || line > lines.Length)
        {
            message = $"Line {line} is outside the file.";
            return false;
        }

        var text = lines[line - 1].Trim();
        if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal) || text is "{" or "}" or "};")
        {
            message = "No statement starts on this line.";
            return false;
        }

        message = null;
        return true;
    }

    private void HandleVariables(int requestSeq, JsonElement arguments)
    {
        var reference = GetInt32(arguments, "variablesReference", LocalsReference);
        var start = Math.Max(0, GetInt32(arguments, "start", 0));
        var count = GetInt32(arguments, "count", 0);
        var variables = _session?.GetVariables(reference) ?? [];
        var page = variables.Skip(start);
        if (count > 0)
        {
            page = page.Take(count);
        }

        var selected = page.ToArray();
        SendResponse(requestSeq, "variables", success: true, (writer, _) =>
        {
            writer.WriteStartObject("body");
            writer.WriteStartArray("variables");
            foreach (var variable in selected)
            {
                WriteVariable(writer, variable);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private void HandleEvaluate(int requestSeq, JsonElement arguments)
    {
        var expression = arguments.TryGetProperty("expression", out var expressionElement) ? expressionElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(expression))
        {
            SendResponse(requestSeq, "evaluate", success: false, message: "Evaluation requires a non-empty 'expression'.");
            return;
        }

        DebugEvaluation? evaluation = null;
        string? error = null;
        if (_session is null || !_session.TryEvaluate(expression, out evaluation, out error))
        {
            SendResponse(requestSeq, "evaluate", success: false, message: error ?? "Evaluation is available only while stopped at a breakpoint or step.");
            return;
        }

        var result = evaluation!;
        var reference = result.Node is null ? 0 : _session.ReferenceFor(result.Node);
        var (named, indexed) = result.Node is null ? (0, 0) : VariableCounts(result.Node);
        SendResponse(requestSeq, "evaluate", success: true, (writer, _) =>
        {
            writer.WriteStartObject("body");
            writer.WriteString("result", result.Value);
            writer.WriteString("type", result.Type);
            writer.WriteNumber("variablesReference", reference);
            writer.WriteNumber("namedVariables", named);
            writer.WriteNumber("indexedVariables", indexed);
            writer.WriteEndObject();
        });
    }

    private void WriteVariable(Utf8JsonWriter writer, DebugVariableSnapshot variable)
    {
        var (named, indexed) = VariableCounts(variable);
        writer.WriteStartObject();
        writer.WriteString("name", variable.Name);
        writer.WriteString("value", variable.Value);
        writer.WriteString("type", variable.Type);
        writer.WriteNumber("variablesReference", _session?.ReferenceFor(variable) ?? 0);
        writer.WriteNumber("namedVariables", named);
        writer.WriteNumber("indexedVariables", indexed);
        writer.WriteEndObject();
    }

    internal static (int Named, int Indexed) VariableCounts(DebugVariableSnapshot variable)
    {
        var indexed = variable.Children.Count(static child => child.Name.StartsWith('['));
        return (variable.Children.Count - indexed, indexed);
    }

    private static int GetInt32(JsonElement arguments, string name, int fallback) =>
        arguments.ValueKind == JsonValueKind.Object
        && arguments.TryGetProperty(name, out var element)
        && element.TryGetInt32(out var value)
            ? value
            : fallback;

    private void HandleSetBreakpoints(int requestSeq, JsonElement arguments)
    {
        var path = arguments.TryGetProperty("source", out var source)
            && source.TryGetProperty("path", out var pathElement)
            ? pathElement.GetString()
            : null;
        var results = new List<(int Line, bool Verified, string? Message)>();
        if (path is not null)
        {
            if (FullPathOrNull(path) is not { } fullPath)
            {
                SendResponse(requestSeq, "setBreakpoints", success: false, message: "The path of the source is not valid.");
                return;
            }

            string[]? lines = null;
            try
            {
                lines = File.ReadAllLines(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                lines = null;
            }

            var accepted = new SortedSet<int>();
            if (arguments.TryGetProperty("breakpoints", out var breakpoints) && breakpoints.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in breakpoints.EnumerateArray())
                {
                    if (!entry.TryGetProperty("line", out var lineElement) || !lineElement.TryGetInt32(out var line))
                    {
                        continue;
                    }

                    var verified = IsVerifiedBreakpoint(lines, line, out var message);
                    results.Add((line, verified, message));
                    if (verified)
                    {
                        accepted.Add(line);
                    }
                }
            }

            if (accepted.Count > 0)
            {
                _breakpoints[fullPath] = accepted;
            }
            else
            {
                _breakpoints.Remove(fullPath);
            }

            _session?.PushBreakpoints(BreakpointKeys());
        }

        SendResponse(requestSeq, "setBreakpoints", success: true, (writer, _) =>
        {
            writer.WriteStartObject("body");
            writer.WriteStartArray("breakpoints");
            foreach (var (line, verified, message) in results)
            {
                writer.WriteStartObject();
                writer.WriteBoolean("verified", verified);
                writer.WriteNumber("line", line);
                if (message is not null)
                {
                    writer.WriteString("message", message);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    /// <summary>Returns the full form of a path of the client, or null when the text cannot be a path.</summary>
    private static string? FullPathOrNull(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return null;
        }
    }

    private List<string> BreakpointKeys()
    {
        var keys = new List<string>();
        foreach (var (file, lines) in _breakpoints)
        {
            foreach (var line in lines)
            {
                keys.Add($"{file}:{line.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        return keys;
    }

    private Task HandleLaunchAsync(int requestSeq, JsonElement arguments)
    {
        if (!arguments.TryGetProperty("program", out var programElement) || programElement.GetString() is not { Length: > 0 } program)
        {
            SendResponse(requestSeq, "launch", success: false, message: "Launch requires a non-empty 'program' path (.vela file or package directory).");
            return Task.CompletedTask;
        }

        var args = new List<string>();
        if (arguments.TryGetProperty("args", out var argsElement) && argsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in argsElement.EnumerateArray())
            {
                if (entry.GetString() is { } value)
                {
                    args.Add(value);
                }
            }
        }

        if (FullPathOrNull(program) is not { } fullPath)
        {
            SendResponse(requestSeq, "launch", success: false, message: "The path in 'program' is not valid.");
            return Task.CompletedTask;
        }

        var cwd = arguments.TryGetProperty("cwd", out var cwdElement) ? cwdElement.GetString() : null;
        var velaPath = arguments.TryGetProperty("velaPath", out var velaElement) ? velaElement.GetString() : null;

        // The system reads these texts until their first null character, so the rest would be lost without a message.
        string?[] texts = [cwd, velaPath, .. args];
        if (texts.Any(static text => text?.Contains('\0') == true))
        {
            SendResponse(requestSeq, "launch", success: false, message: "'cwd', 'velaPath' and 'args' cannot have null characters.");
            return Task.CompletedTask;
        }

        _launch = new LaunchConfig(
            fullPath,
            [.. args],
            cwd,
            arguments.TryGetProperty("stopOnEntry", out var stopElement) && stopElement.ValueKind == JsonValueKind.True,
            velaPath);
        SendResponse(requestSeq, "launch", success: true);
        SendEvent("initialized");
        return Task.CompletedTask;
    }

    private async Task HandleConfigurationDoneAsync(int requestSeq)
    {
        if (_launch is null)
        {
            SendResponse(requestSeq, "configurationDone", success: false, message: "No launch request preceded configurationDone.");
            return;
        }

        try
        {
            _session = new DebugSession(this, _launch, BreakpointKeys());
            await _session.StartAsync().ConfigureAwait(false);
            SendResponse(requestSeq, "configurationDone", success: true);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SendEvent("output", writer =>
            {
                writer.WriteStartObject("body");
                writer.WriteString("category", "stderr");
                writer.WriteString("output", $"vela-dap: {exception.Message}\n");
                writer.WriteEndObject();
            });
            SendResponse(requestSeq, "configurationDone", success: false, message: exception.Message);
            SendEvent("terminated");
        }
    }

    private void WriteStackTrace(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("body");
        writer.WriteStartArray("stackFrames");
        if (_session?.StoppedLocation is { } location && TryParseLocation(location, out var path, out var line, out var column))
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", 1);
            writer.WriteString("name", "<vela statement>");
            writer.WriteStartObject("source");
            writer.WriteString("name", Path.GetFileName(path));
            writer.WriteString("path", path);
            writer.WriteEndObject();
            writer.WriteNumber("line", line);
            writer.WriteNumber("column", column);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteNumber("totalFrames", 1);
        }
        else
        {
            writer.WriteEndArray();
            writer.WriteNumber("totalFrames", 0);
        }

        writer.WriteEndObject();
    }

    internal static IReadOnlyList<DebugVariableSnapshot> ParseVariables(JsonElement stopped)
    {
        if (!stopped.TryGetProperty("variables", out var variables) || variables.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var parsed = new List<DebugVariableSnapshot>();
        foreach (var entry in variables.EnumerateArray())
        {
            parsed.Add(ParseVariable(entry));
        }

        return parsed;
    }

    private static DebugVariableSnapshot ParseVariable(JsonElement entry)
    {
        var children = new List<DebugVariableSnapshot>();
        if (entry.TryGetProperty("children", out var childrenElement) && childrenElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in childrenElement.EnumerateArray())
            {
                children.Add(ParseVariable(child));
            }
        }

        return new DebugVariableSnapshot(
            GetStringOrEmpty(entry, "name"),
            GetStringOrEmpty(entry, "type"),
            GetStringOrEmpty(entry, "value"),
            children);
    }

    private static string GetStringOrEmpty(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var element) && element.GetString() is { } value ? value : string.Empty;

    /// <summary>
    /// Evaluates a literal or a read-only variable path such as <c>user.addresses[0]</c> against a snapshot.
    /// Calls and operators are deliberately rejected so evaluation can never mutate the debuggee.
    /// </summary>
    internal static bool TryEvaluate(
        IReadOnlyList<DebugVariableSnapshot> variables,
        string expression,
        out DebugEvaluation? result,
        out string? error)
    {
        result = null;
        error = null;
        var text = expression.Trim();
        if (text.Length == 0)
        {
            error = "Expression is empty.";
            return false;
        }

        if (text is "true" or "false")
        {
            result = new DebugEvaluation(text, "Bool", null);
            return true;
        }

        if (text == "null")
        {
            result = new DebugEvaluation("null", "?", null);
            return true;
        }

        if (text.StartsWith('"'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.GetString() is not null)
                {
                    // The input already is a valid quoted literal, so it doubles as its own display form.
                    result = new DebugEvaluation(text, "Text", null);
                    return true;
                }
            }
            catch (JsonException)
            {
                // Fall through to the grammar error below.
            }
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            result = new DebugEvaluation(integer.ToString(CultureInfo.InvariantCulture), "Int", null);
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            result = new DebugEvaluation(number.ToString(CultureInfo.InvariantCulture), "Double", null);
            return true;
        }

        var position = 0;
        if (!ReadIdentifier(text, ref position, out var rootName))
        {
            error = "Evaluation supports literals and variable paths such as 'user.addresses[0]'.";
            return false;
        }

        var node = variables.FirstOrDefault(candidate => string.Equals(candidate.Name, rootName, StringComparison.Ordinal));
        if (node is null)
        {
            error = $"No variable named '{rootName}' is visible at this stop.";
            return false;
        }

        while (true)
        {
            SkipSpaces(text, ref position);
            if (position >= text.Length)
            {
                result = new DebugEvaluation(node.Value, node.Type, node);
                return true;
            }

            if (text[position] == '.')
            {
                position++;
                SkipSpaces(text, ref position);
                if (!ReadIdentifier(text, ref position, out var member))
                {
                    error = "Expected a member name after '.'.";
                    return false;
                }

                node = node.Children.FirstOrDefault(candidate => string.Equals(candidate.Name, member, StringComparison.Ordinal));
                if (node is null)
                {
                    error = $"Member '{member}' was not found.";
                    return false;
                }

                continue;
            }

            if (text[position] == '[')
            {
                position++;
                SkipSpaces(text, ref position);
                var start = position;
                while (position < text.Length && char.IsAsciiDigit(text[position]))
                {
                    position++;
                }

                if (start == position || position >= text.Length || text[position] != ']'
                    || !int.TryParse(text.AsSpan(start, position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    error = "Expected a numeric index such as '[0]'.";
                    return false;
                }

                position++;
                var childName = $"[{index.ToString(CultureInfo.InvariantCulture)}]";
                node = node.Children.FirstOrDefault(candidate => string.Equals(candidate.Name, childName, StringComparison.Ordinal))
                    ?? (index < node.Children.Count ? node.Children[index] : null);
                if (node is null)
                {
                    error = $"Index {index} was not found.";
                    return false;
                }

                continue;
            }

            error = "Evaluation supports literals and variable paths only; calls and operators are not executed.";
            return false;
        }
    }

    private static bool ReadIdentifier(string text, ref int position, out string identifier)
    {
        identifier = string.Empty;
        SkipSpaces(text, ref position);
        if (position >= text.Length || !(char.IsAsciiLetter(text[position]) || text[position] == '_'))
        {
            return false;
        }

        var start = position++;
        while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_'))
        {
            position++;
        }

        identifier = text[start..position];
        return true;
    }

    private static void SkipSpaces(string text, ref int position)
    {
        while (position < text.Length && text[position] == ' ')
        {
            position++;
        }
    }

    /// <summary>Validates a debuggee hello line against the per-session token.</summary>
    internal static bool IsValidHello(string hello, string sessionToken)
    {
        try
        {
            using var document = JsonDocument.Parse(hello);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals("hello"u8)
                || !root.TryGetProperty("token", out var tokenElement) || tokenElement.ValueKind != JsonValueKind.String
                || tokenElement.GetString() is not { } presented)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(presented),
                Encoding.UTF8.GetBytes(sessionToken));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Accepts connections until one presents the session token in its first line. Then it closes the port and the others. Any
    /// program of this computer can connect, so the connections wait at the same time and none of them delays the debuggee.
    /// </summary>
    /// <param name="listener">The started listener of the debug port.</param>
    /// <param name="sessionToken">The token of this session.</param>
    /// <param name="helloTimeout">How long a connection can take to send its first line.</param>
    /// <returns>The connection of the debuggee and the reader of its next lines.</returns>
    internal static async Task<(TcpClient Client, StreamReader Reader)> AcceptAuthenticatedAsync(TcpListener listener, string sessionToken, TimeSpan helloTimeout)
    {
        var waiting = new List<(TcpClient Client, Task<StreamReader?> Hello)>();
        var next = AcceptAsync(listener.AcceptTcpClientAsync);
        try
        {
            while (true)
            {
                await Task.WhenAny([next, .. waiting.Select(static connection => connection.Hello)]).ConfigureAwait(false);
                for (var i = waiting.Count - 1; i >= 0; i--)
                {
                    var (client, hello) = waiting[i];
                    if (!hello.IsCompleted)
                    {
                        continue;
                    }

                    waiting.RemoveAt(i);
                    if (await hello.ConfigureAwait(false) is { } reader)
                    {
                        return (client, reader);
                    }

                    client.Dispose();
                }

                if (next.IsCompleted)
                {
                    if (waiting.Count == MaxWaitingConnections)
                    {
                        // The debuggee speaks as soon as it connects, so the oldest silent connection is not the debuggee.
                        waiting[0].Client.Dispose();
                        waiting.RemoveAt(0);
                    }

                    var client = await next.ConfigureAwait(false);
                    waiting.Add((client, ReadHelloAsync(client, sessionToken, helloTimeout)));
                    next = AcceptAsync(listener.AcceptTcpClientAsync);
                }
            }
        }
        finally
        {
            listener.Stop();
            foreach (var (client, _) in waiting)
            {
                client.Dispose();
            }

            // A connection that arrived at the same time belongs to nobody.
            _ = next.ContinueWith(static last => last.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
    }

    /// <summary>Returns the next connection. One that the other side ended before it was accepted is an error of that one only.</summary>
    internal static async Task<TcpClient> AcceptAsync(Func<Task<TcpClient>> accept)
    {
        while (true)
        {
            try
            {
                return await accept().ConfigureAwait(false);
            }
            catch (SocketException exception) when (exception.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
            {
                // Wait for the next one.
            }
        }
    }

    /// <summary>Returns the reader of a connection whose first line has the session token, or null for any other one.</summary>
    private static async Task<StreamReader?> ReadHelloAsync(TcpClient client, string sessionToken, TimeSpan timeout)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeout);
            var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            var line = new char[MaxHelloLength];
            for (var length = 0; length < line.Length; length++)
            {
                // The reader has its own buffer, and keeps there what follows the line.
                if (await reader.ReadAsync(line.AsMemory(length, 1), limit.Token).ConfigureAwait(false) == 0)
                {
                    return null;
                }

                if (line[length] == '\n')
                {
                    return IsValidHello(new string(line, 0, length), sessionToken) ? reader : null;
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            // The connection ended, was closed to make room or said nothing in time.
            return null;
        }
    }

    internal static bool TryParseLocation(string location, out string path, out int line, out int column)
    {
        path = string.Empty;
        line = 0;
        column = 0;
        var lastColon = location.LastIndexOf(':');
        var lineColon = lastColon > 0 ? location.LastIndexOf(':', lastColon - 1) : -1;
        if (lineColon <= 0
            || !int.TryParse(location.AsSpan(lineColon + 1, lastColon - lineColon - 1), NumberStyles.None, CultureInfo.InvariantCulture, out line)
            || !int.TryParse(location.AsSpan(lastColon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out column))
        {
            return false;
        }

        path = location[..lineColon];
        return path.Length > 0 && line > 0 && column > 0;
    }

    internal void SendStopped(string reason) => SendEvent("stopped", writer =>
    {
        writer.WriteStartObject("body");
        writer.WriteString("reason", reason);
        writer.WriteNumber("threadId", MainThreadId);
        writer.WriteBoolean("allThreadsStopped", true);
        writer.WriteEndObject();
    });

    internal void SendOutput(string category, string output) => SendEvent("output", writer =>
    {
        writer.WriteStartObject("body");
        writer.WriteString("category", category);
        writer.WriteString("output", output);
        writer.WriteEndObject();
    });

    internal void SendExited(int exitCode)
    {
        SendEvent("exited", writer =>
        {
            writer.WriteStartObject("body");
            writer.WriteNumber("exitCode", exitCode);
            writer.WriteEndObject();
        });
        SendEvent("terminated");
    }

    internal void SendEvent(string eventName, Action<Utf8JsonWriter>? writeBody = null) =>
        Send((writer, seq) =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("seq", seq);
            writer.WriteString("type", "event");
            writer.WriteString("event", eventName);
            writeBody?.Invoke(writer);
            writer.WriteEndObject();
        });

    private void SendResponse(int requestSeq, string command, bool success, string? message = null) =>
        SendResponse(requestSeq, command, success, null, message);

    private void SendResponse(int requestSeq, string command, bool success, Action<Utf8JsonWriter, object?>? writeBody, string? message = null) =>
        Send((writer, seq) =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("seq", seq);
            writer.WriteString("type", "response");
            writer.WriteNumber("request_seq", requestSeq);
            writer.WriteString("command", command);
            writer.WriteBoolean("success", success);
            if (message is not null)
            {
                writer.WriteString("message", message);
            }

            writeBody?.Invoke(writer, null);
            writer.WriteEndObject();
        });

    private void Send(Action<Utf8JsonWriter, int> write)
    {
        lock (_writeGate)
        {
            var seq = ++_sequence;
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                write(writer, seq);
            }

            var header = Encoding.ASCII.GetBytes($"Content-Length: {buffer.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");
            _output.Write(header, 0, header.Length);
            buffer.WriteTo(_output);
            _output.Flush();
        }
    }

    private async Task<byte[]?> ReadMessageAsync()
    {
        var contentLength = -1;
        var header = new List<byte>();
        var oneByte = new byte[1];
        while (true)
        {
            var read = await _input.ReadAsync(oneByte.AsMemory(0, 1)).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            header.Add(oneByte[0]);
            var count = header.Count;
            if (count >= 4 && header[count - 4] == '\r' && header[count - 3] == '\n' && header[count - 2] == '\r' && header[count - 1] == '\n')
            {
                break;
            }

            if (count > 8192)
            {
                throw new InvalidOperationException("DAP header exceeds 8 KiB.");
            }
        }

        foreach (var line in Encoding.ASCII.GetString([.. header]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && !int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out contentLength))
            {
                throw new InvalidOperationException("DAP message with an invalid Content-Length.");
            }
        }

        if (contentLength < 0)
        {
            throw new InvalidOperationException("DAP message without Content-Length.");
        }

        if (contentLength > MaxMessageBytes)
        {
            throw new InvalidOperationException($"DAP message body of {contentLength} bytes exceeds the {MaxMessageBytes} byte limit.");
        }

        var body = new byte[contentLength];
        await _input.ReadExactlyAsync(body.AsMemory()).ConfigureAwait(false);
        return body;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _session?.Dispose();
        _input.Dispose();
        _output.Dispose();
    }

    /// <summary>One running debuggee: the vela process plus its hook connection.</summary>
    private sealed class DebugSession : IDisposable
    {
        private readonly DapServer _server;
        private readonly LaunchConfig _launch;
        private readonly Lock _debuggeeGate = new();

        // Per-session secret the debuggee must present in its hello line; the listener is loopback,
        // but any local process could otherwise connect first and impersonate the debuggee.
        private readonly string _sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        private TcpListener? _listener;
        private TcpClient? _debuggee;
        private StreamReader? _debuggeeReader;
        private StreamWriter? _debuggeeWriter;
        private System.Diagnostics.Process? _process;
        private List<string> _breakpointKeys;
        private IReadOnlyList<DebugVariableSnapshot> _stoppedVariables = [];
        private readonly Dictionary<int, DebugVariableSnapshot> _variablesByReference = [];
        private readonly Dictionary<DebugVariableSnapshot, int> _referencesByNode = new(ReferenceEqualityComparer.Instance);
        private bool _stopped;
        private bool _pendingBreakpointPush;
        private bool _firstStop = true;

        public DebugSession(DapServer server, LaunchConfig launch, List<string> breakpointKeys)
        {
            _server = server;
            _launch = launch;
            _breakpointKeys = breakpointKeys;
        }

        public string? StoppedLocation { get; private set; }

        public IReadOnlyList<DebugVariableSnapshot> GetVariables(int reference)
        {
            lock (_debuggeeGate)
            {
                if (reference == LocalsReference)
                {
                    return _stoppedVariables;
                }

                return _variablesByReference.TryGetValue(reference, out var node) ? node.Children : [];
            }
        }

        public int ReferenceFor(DebugVariableSnapshot node)
        {
            lock (_debuggeeGate)
            {
                return _referencesByNode.TryGetValue(node, out var reference) ? reference : 0;
            }
        }

        public bool TryEvaluate(string expression, out DebugEvaluation? result, out string? error)
        {
            IReadOnlyList<DebugVariableSnapshot> variables;
            lock (_debuggeeGate)
            {
                if (!_stopped)
                {
                    result = null;
                    error = "Evaluation is available only while stopped at a breakpoint or step.";
                    return false;
                }

                variables = _stoppedVariables;
            }

            return DapServer.TryEvaluate(variables, expression, out result, out error);
        }

        private void SetStoppedVariables(IReadOnlyList<DebugVariableSnapshot> variables)
        {
            _stoppedVariables = variables;
            _variablesByReference.Clear();
            _referencesByNode.Clear();
            var nextReference = LocalsReference + 1;
            foreach (var variable in variables)
            {
                AssignReferences(variable, ref nextReference);
            }
        }

        private void AssignReferences(DebugVariableSnapshot node, ref int nextReference)
        {
            if (node.Children.Count == 0)
            {
                return;
            }

            var reference = nextReference++;
            _variablesByReference[reference] = node;
            _referencesByNode[node] = reference;
            foreach (var child in node.Children)
            {
                AssignReferences(child, ref nextReference);
            }
        }

        public Task StartAsync()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = ResolveVelaPath(_launch.VelaPath),
                WorkingDirectory = _launch.Cwd ?? Path.GetDirectoryName(_launch.Program) ?? Directory.GetCurrentDirectory(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false
            };
            start.ArgumentList.Add("--quiet");
            start.ArgumentList.Add("run");
            start.ArgumentList.Add(_launch.Program);
            if (_launch.Args.Length > 0)
            {
                start.ArgumentList.Add("--");
                foreach (var argument in _launch.Args)
                {
                    start.ArgumentList.Add(argument);
                }
            }

            start.Environment["VELA_DEBUG_PORT"] = port.ToString(CultureInfo.InvariantCulture);
            start.Environment["VELA_DEBUG_TOKEN"] = _sessionToken;
            _process = System.Diagnostics.Process.Start(start)
                ?? throw new InvalidOperationException($"Could not start '{start.FileName}'.");
            _ = ForwardAsync(_process.StandardOutput, "stdout");
            _ = ForwardAsync(_process.StandardError, "stderr");
            _ = AcceptAndServeAsync();
            _ = WatchExitAsync();
            return Task.CompletedTask;
        }

        private static string ResolveVelaPath(string? configured)
        {
            var chosen = string.IsNullOrWhiteSpace(configured) ? Environment.GetEnvironmentVariable("VELA_PATH") : configured;
            if (string.IsNullOrEmpty(chosen))
            {
                chosen = "vela";
            }

            return Path.GetFileName(chosen) != chosen ? chosen : FindProgram(chosen)
                ?? throw new InvalidOperationException($"'{chosen}' is not beside the debug adapter or in the folders of PATH. Set 'velaPath' to the path of the compiler.");
        }

        /// <summary>
        /// Returns the absolute path of a program that is beside this one or in one of the absolute folders of <c>PATH</c>, or null.
        /// </summary>
        private static string? FindProgram(string name)
        {
            // Windows completes a name without an extension with .exe when it starts a program.
            var file = OperatingSystem.IsWindows() && !Path.HasExtension(name) ? name + ".exe" : name;
            return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(Path.IsPathFullyQualified)
                .Prepend(AppContext.BaseDirectory)
                .Select(folder => Path.Combine(folder, file))
                .FirstOrDefault(IsExecutable);
        }

        private static bool IsExecutable(string path) => File.Exists(path)
            && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);

        private async Task AcceptAndServeAsync()
        {
            try
            {
                (_debuggee, var reader) = await AcceptAuthenticatedAsync(_listener!, _sessionToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                _debuggeeReader = reader;
                _debuggeeWriter = new StreamWriter(_debuggee.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                SendConfig();
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (!root.TryGetProperty("type", out var type) || !type.ValueEquals("stopped"u8)
                        || !root.TryGetProperty("location", out var locationElement))
                    {
                        continue;
                    }

                    StoppedLocation = locationElement.GetString();
                    var variables = ParseVariables(root);
                    string reason;
                    lock (_debuggeeGate)
                    {
                        _stopped = true;
                        SetStoppedVariables(variables);
                        var runtimeReason = root.TryGetProperty("reason", out var reasonElement) ? reasonElement.GetString() : null;
                        reason = _firstStop && _launch.StopOnEntry ? "entry" : runtimeReason == "breakpoint" ? "breakpoint" : "step";
                        _firstStop = false;
                    }

                    _server.SendStopped(reason);
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                // The debuggee went away; the exit watcher reports the end of the session.
            }
        }

        private async Task ForwardAsync(StreamReader reader, string category)
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    _server.SendOutput(category, line + "\n");
                }
            }
            catch (IOException)
            {
                // The process ended while its output was being forwarded.
            }
        }

        private async Task WatchExitAsync()
        {
            try
            {
                await _process!.WaitForExitAsync().ConfigureAwait(false);
                _server.SendExited(_process.ExitCode);
            }
            catch (InvalidOperationException)
            {
                // Disposed during disconnect.
            }
        }

        public void Resume(bool step)
        {
            lock (_debuggeeGate)
            {
                if (_debuggeeWriter is null)
                {
                    return;
                }

                if (_stopped)
                {
                    _stopped = false;
                    StoppedLocation = null;
                    SetStoppedVariables([]);
                    _debuggeeWriter.WriteLine(step ? "{\"command\":\"step\"}" : "{\"command\":\"continue\"}");
                    if (_pendingBreakpointPush)
                    {
                        _pendingBreakpointPush = false;
                        SendConfig();
                    }
                }
                else if (step)
                {
                    _debuggeeWriter.WriteLine("{\"command\":\"pause\"}");
                }
            }
        }

        public void Pause()
        {
            lock (_debuggeeGate)
            {
                if (!_stopped)
                {
                    _debuggeeWriter?.WriteLine("{\"command\":\"pause\"}");
                }
            }
        }

        public void PushBreakpoints(List<string> keys)
        {
            lock (_debuggeeGate)
            {
                _breakpointKeys = keys;
                if (_debuggeeWriter is null)
                {
                    return;
                }

                if (_stopped)
                {
                    // The debuggee is blocked reading one command; send the update right after it resumes.
                    _pendingBreakpointPush = true;
                }
                else
                {
                    SendConfig();
                }
            }
        }

        private void SendConfig()
        {
            if (_debuggeeWriter is null)
            {
                return;
            }

            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("breakpoints");
                foreach (var key in _breakpointKeys)
                {
                    writer.WriteStringValue(key);
                }

                writer.WriteEndArray();
                writer.WriteBoolean("stopOnEntry", _launch.StopOnEntry);
                writer.WriteEndObject();
            }

            _debuggeeWriter.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
        }

        public void Kill()
        {
            try
            {
                if (_process is { HasExited: false })
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // The process already exited or cannot be killed from here.
            }
        }

        public void Dispose()
        {
            Kill();
            _listener?.Dispose();
            _debuggeeWriter?.Dispose();
            _debuggeeReader?.Dispose();
            _debuggee?.Dispose();
            _process?.Dispose();
        }
    }
}
