using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Vela.Runtime;

/// <summary>
/// Statement-level debug hook used by <c>vela-dap</c>. Code compiled with the debug-hooks option calls
/// <see cref="Statement"/> before every statement; when the <c>VELA_DEBUG_PORT</c> environment variable is
/// absent the hook returns immediately. When present, the first call connects to the debug adapter over a
/// loopback socket, proves the session with the <c>VELA_DEBUG_TOKEN</c> secret, receives the breakpoint set,
/// and from then on stops execution at breakpoints (or at every statement while stepping) until the adapter
/// replies with continue or step. Any protocol failure disables the hook so a broken debug session can
/// never hang or crash the program being debugged.
/// </summary>
public static class VelaDebugger
{
    private static readonly Lock Gate = new();
    private static TcpClient? _client;
    private static StreamReader? _reader;
    private static StreamWriter? _writer;
    private static HashSet<string> _breakpoints = new(StringComparer.OrdinalIgnoreCase);
    private static bool _initialized;
    private static bool _disabled;
    private static bool _stepping;

    /// <summary>Reports that the statement at <paramref name="sourceLocation"/> is about to execute.</summary>
    /// <param name="sourceLocation">The <c>file:line:column</c> location emitted by the compiler.</param>
    public static void Statement(string sourceLocation)
    {
        if (_disabled)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                if (_disabled)
                {
                    return;
                }

                if (!_initialized && !TryConnect())
                {
                    _disabled = true;
                    return;
                }

                PollAdapterMessages();
                var isBreakpoint = _breakpoints.Contains(KeyOf(sourceLocation));
                if (!_stepping && !isBreakpoint)
                {
                    return;
                }

                var reason = isBreakpoint ? "breakpoint" : "step";
                Send("{\"type\":\"stopped\",\"location\":\"" + Escape(sourceLocation) + "\",\"reason\":\"" + reason + "\"}");
                WaitForCommand();
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or JsonException or InvalidOperationException or ObjectDisposedException)
        {
            Disable();
        }
    }

    [MemberNotNullWhen(true, nameof(_client), nameof(_reader), nameof(_writer))]
    private static bool TryConnect()
    {
        _initialized = true;
        var portText = Environment.GetEnvironmentVariable("VELA_DEBUG_PORT");
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            return false;
        }

        _client = new TcpClient();
        try
        {
            // A filtered or wrong endpoint must not stall the first statement indefinitely.
            if (!_client.ConnectAsync("127.0.0.1", port).Wait(TimeSpan.FromSeconds(5)))
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is AggregateException or SocketException or IOException)
        {
            return false;
        }

        var stream = _client.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var token = Environment.GetEnvironmentVariable("VELA_DEBUG_TOKEN");
        var tokenJson = string.IsNullOrEmpty(token) ? string.Empty : ",\"token\":\"" + Escape(token) + "\"";
        Send("{\"type\":\"hello\",\"pid\":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + tokenJson + "}");

        // The handshake is time-bounded; the session that follows deliberately is not,
        // because a program stopped at a breakpoint waits for the user, not the clock.
        stream.ReadTimeout = 10_000;
        var config = _reader.ReadLine() ?? throw new InvalidOperationException("The debug adapter closed the connection.");
        stream.ReadTimeout = Timeout.Infinite;
        ApplyConfig(config);
        return true;
    }

    private static void PollAdapterMessages()
    {
        if (_client is null || _reader is null || _client.Available == 0)
        {
            return;
        }

        var line = _reader.ReadLine();
        if (line is null)
        {
            Disable();
            return;
        }

        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.TryGetProperty("command", out var command) && command.ValueEquals("pause"u8))
        {
            _stepping = true;
            return;
        }

        if (root.TryGetProperty("breakpoints", out _))
        {
            ApplyConfig(line);
        }
    }

    private static void WaitForCommand()
    {
        var line = _reader!.ReadLine() ?? throw new InvalidOperationException("The debug adapter closed the connection.");
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (!root.TryGetProperty("command", out var command))
        {
            if (root.TryGetProperty("breakpoints", out _))
            {
                ApplyConfig(line);
            }

            _stepping = false;
            return;
        }

        _stepping = command.ValueEquals("step"u8);
        if (command.ValueEquals("disconnect"u8))
        {
            Disable();
        }
    }

    private static void ApplyConfig(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("breakpoints", out var breakpoints) && breakpoints.ValueKind == JsonValueKind.Array)
        {
            var updated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in breakpoints.EnumerateArray())
            {
                if (entry.GetString() is { } key && key.Length > 0)
                {
                    updated.Add(key);
                }
            }

            _breakpoints = updated;
        }

        if (root.TryGetProperty("stopOnEntry", out var stopOnEntry) && stopOnEntry.ValueKind == JsonValueKind.True)
        {
            _stepping = true;
        }
    }

    private static void Send(string json) => _writer!.WriteLine(json);

    private static string KeyOf(string sourceLocation)
    {
        var lastColon = sourceLocation.LastIndexOf(':');
        return lastColon > 0 ? sourceLocation[..lastColon] : sourceLocation;
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static void Disable()
    {
        _disabled = true;
        try
        {
            _writer?.Dispose();
            _reader?.Dispose();
            _client?.Dispose();
        }
        catch (IOException)
        {
            // Disabling must never throw into the program being debugged.
        }
        catch (SocketException)
        {
        }
    }
}
