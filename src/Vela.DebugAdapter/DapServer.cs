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
/// stopped/continued flow. Variable inspection is not part of this first version: scopes report empty and
/// evaluate is rejected, so the adapter never invents values it cannot see.
/// </summary>
internal sealed class DapServer : IDisposable
{
    private const int MainThreadId = 1;

    /// <summary>Maximum accepted DAP message body (16 MiB); larger frames are rejected before allocating.</summary>
    internal const int MaxMessageBytes = 16 * 1024 * 1024;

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
                SendResponse(requestSeq, command, success: true, static (writer, _) =>
                {
                    writer.WriteStartObject("body");
                    writer.WriteStartArray("variables");
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
                break;
            case "evaluate":
                SendResponse(requestSeq, command, success: false, message: "Evaluation is not supported by vela-dap yet.");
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

    private void HandleSetBreakpoints(int requestSeq, JsonElement arguments)
    {
        var path = arguments.TryGetProperty("source", out var source)
            && source.TryGetProperty("path", out var pathElement)
            ? pathElement.GetString()
            : null;
        var results = new List<(int Line, bool Verified, string? Message)>();
        if (path is not null)
        {
            var fullPath = Path.GetFullPath(path);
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

        _launch = new LaunchConfig(
            Path.GetFullPath(program),
            [.. args],
            arguments.TryGetProperty("cwd", out var cwdElement) ? cwdElement.GetString() : null,
            arguments.TryGetProperty("stopOnEntry", out var stopElement) && stopElement.ValueKind == JsonValueKind.True,
            arguments.TryGetProperty("velaPath", out var velaElement) ? velaElement.GetString() : null);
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

    /// <summary>Validates a debuggee hello line against the per-session token.</summary>
    internal static bool IsValidHello(string hello, string sessionToken)
    {
        try
        {
            using var document = JsonDocument.Parse(hello);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || !type.ValueEquals("hello"u8)
                || !root.TryGetProperty("token", out var tokenElement) || tokenElement.GetString() is not { } presented)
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
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured;
            }

            if (Environment.GetEnvironmentVariable("VELA_PATH") is { Length: > 0 } fromEnvironment)
            {
                return fromEnvironment;
            }

            var executable = OperatingSystem.IsWindows() ? "vela.exe" : "vela";
            var adjacent = Path.Combine(AppContext.BaseDirectory, executable);
            return File.Exists(adjacent) ? adjacent : executable;
        }

        private async Task AcceptAndServeAsync()
        {
            try
            {
                if (!await AcceptAuthenticatedAsync().ConfigureAwait(false))
                {
                    return;
                }

                SendConfig();
                var reader = _debuggeeReader!;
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
                    string reason;
                    lock (_debuggeeGate)
                    {
                        _stopped = true;
                        var runtimeReason = root.TryGetProperty("reason", out var reasonElement) ? reasonElement.GetString() : null;
                        reason = _firstStop && _launch.StopOnEntry ? "entry" : runtimeReason == "breakpoint" ? "breakpoint" : "step";
                        _firstStop = false;
                    }

                    _server.SendStopped(reason);
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or JsonException or ObjectDisposedException or OperationCanceledException)
            {
                // The debuggee went away; the exit watcher reports the end of the session.
            }
        }

        /// <summary>Accepts connections until one presents the session token in its hello line.</summary>
        /// <returns>Whether an authenticated debuggee connected.</returns>
        private async Task<bool> AcceptAuthenticatedAsync()
        {
            while (true)
            {
                var candidate = await _listener!.AcceptTcpClientAsync().ConfigureAwait(false);
                var stream = candidate.GetStream();
                var reader = new StreamReader(stream, Encoding.UTF8);
                string? hello;
                using (var helloTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    try
                    {
                        hello = await reader.ReadLineAsync(helloTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // A connection that never says hello must not hold the session hostage.
                        hello = null;
                    }
                }

                if (hello is not null && IsValidHello(hello))
                {
                    _debuggee = candidate;
                    _debuggeeReader = reader;
                    _debuggeeWriter = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    return true;
                }

                reader.Dispose();
                candidate.Dispose();
            }
        }

        private bool IsValidHello(string hello) => DapServer.IsValidHello(hello, _sessionToken);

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
