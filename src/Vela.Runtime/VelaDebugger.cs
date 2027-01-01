using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Vela.Runtime;

/// <summary>One visible binding captured for a debug stop. The getter is only invoked while stopped.</summary>
/// <param name="Name">The Vela binding name.</param>
/// <param name="Type">The declared Vela type.</param>
/// <param name="GetValue">Reads the current value without side effects.</param>
public sealed record VelaDebugVariable(string Name, string Type, Func<object?> GetValue);

/// <summary>
/// Statement-level debug hook used by <c>vela-dap</c>. Code compiled with the debug-hooks option calls
/// <see cref="Statement(string)"/> before every statement; when the <c>VELA_DEBUG_PORT</c> environment variable is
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

    private const int MaxSnapshotChildren = 50;
    private const int MaxSnapshotDepth = 3;
    private const int MaxDisplayLength = 512;

    /// <summary>Reports that the statement at <paramref name="sourceLocation"/> is about to execute.</summary>
    /// <param name="sourceLocation">The <c>file:line:column</c> location emitted by the compiler.</param>
    public static void Statement(string sourceLocation) => Statement(sourceLocation, []);

    /// <summary>
    /// Reports that the statement at <paramref name="sourceLocation"/> is about to execute, together with the
    /// bindings visible there. Variable getters run only when execution actually stops.
    /// </summary>
    /// <param name="sourceLocation">The <c>file:line:column</c> location emitted by the compiler.</param>
    /// <param name="variables">The visible bindings at the statement.</param>
    public static void Statement(string sourceLocation, params VelaDebugVariable[] variables)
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

                // The person sees what the program printed until here.
                VelaConsole.Settle();
                Send(BuildStoppedJson(sourceLocation, reason, variables));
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

    private static string BuildStoppedJson(string sourceLocation, string reason, VelaDebugVariable[] variables)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "stopped");
            writer.WriteString("location", sourceLocation);
            writer.WriteString("reason", reason);
            writer.WriteStartArray("variables");
            foreach (var variable in variables)
            {
                object? value;
                string? failure = null;
                try
                {
                    value = variable.GetValue();
                }
                catch (Exception exception)
                {
                    value = null;
                    failure = exception.GetType().Name;
                }

                var node = failure is null
                    ? CreateNode(variable.Name, variable.Type, value, depth: 0, [])
                    : new DebugValueNode(variable.Name, variable.Type, $"<unavailable: {failure}>", []);
                WriteNode(writer, node);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteNode(Utf8JsonWriter writer, DebugValueNode node)
    {
        writer.WriteStartObject();
        writer.WriteString("name", node.Name);
        writer.WriteString("type", node.Type);
        writer.WriteString("value", node.Value);
        writer.WriteStartArray("children");
        foreach (var child in node.Children)
        {
            WriteNode(writer, child);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private sealed record DebugValueNode(string Name, string Type, string Value, List<DebugValueNode> Children);

    private static DebugValueNode CreateNode(string name, string declaredType, object? value, int depth, HashSet<object> path)
    {
        if (value is null)
        {
            return new DebugValueNode(name, declaredType, "null", []);
        }

        var runtimeType = value.GetType();
        var displayType = depth == 0 ? declaredType : FriendlyType(runtimeType);
        if (IsScalar(value))
        {
            return new DebugValueNode(name, displayType, FormatScalar(value), []);
        }

        if (!runtimeType.IsValueType && !path.Add(value))
        {
            return new DebugValueNode(name, displayType, Truncate(SafeToString(value)) + " (cycle)", []);
        }

        try
        {
            var children = depth >= MaxSnapshotDepth ? [] : CreateChildren(value, runtimeType, depth, path);
            var display = value switch
            {
                ITuple tuple => "(" + string.Join(", ", children.Count > 0
                    ? children.Select(static child => child.Value)
                    : Enumerable.Range(0, tuple.Length).Select(index => FormatScalarOrToString(tuple[index]))) + ")",
                IEnumerable sequence => FormatSequenceDisplay(value, runtimeType, sequence, children),
                _ => SafeToString(value)
            };
            return new DebugValueNode(name, displayType, Truncate(display), children);
        }
        finally
        {
            if (!runtimeType.IsValueType)
            {
                path.Remove(value);
            }
        }
    }

    private static List<DebugValueNode> CreateChildren(object value, Type runtimeType, int depth, HashSet<object> path)
    {
        var children = new List<DebugValueNode>();
        if (value is ITuple tuple)
        {
            for (var index = 0; index < tuple.Length && children.Count < MaxSnapshotChildren; index++)
            {
                var item = tuple[index];
                children.Add(CreateNode($"[{index.ToString(CultureInfo.InvariantCulture)}]", item?.GetType() is { } itemType ? FriendlyType(itemType) : "?", item, depth + 1, path));
            }

            return children;
        }

        if (value is IEnumerable sequence)
        {
            var index = 0;
            try
            {
                foreach (var item in sequence)
                {
                    if (children.Count >= MaxSnapshotChildren)
                    {
                        children.Add(new DebugValueNode("…", string.Empty, $"<truncated after {MaxSnapshotChildren} items>", []));
                        break;
                    }

                    children.Add(CreateNode($"[{index.ToString(CultureInfo.InvariantCulture)}]", item?.GetType() is { } itemType ? FriendlyType(itemType) : "?", item, depth + 1, path));
                    index++;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
            {
                children.Add(new DebugValueNode("<error>", string.Empty, $"<enumeration failed: {exception.GetType().Name}>", []));
            }

            return children;
        }

        if (typeof(Delegate).IsAssignableFrom(runtimeType))
        {
            return children;
        }

        ExpandObjectMembers(value, runtimeType, depth, path, children);
        return children;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Debug-only member expansion; trimmed members simply do not expand.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "Debug-only member expansion; trimmed members simply do not expand.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Debug-only member expansion; trimmed members simply do not expand.")]
    private static void ExpandObjectMembers(object value, Type runtimeType, int depth, HashSet<object> path, List<DebugValueNode> children)
    {
        PropertyInfo[] properties;
        FieldInfo[] fields;
        try
        {
            properties = runtimeType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            fields = runtimeType.GetFields(BindingFlags.Public | BindingFlags.Instance);
        }
        catch (Exception exception) when (exception is NotSupportedException or TypeLoadException)
        {
            return;
        }

        foreach (var property in properties.OrderBy(static property => property.Name, StringComparer.Ordinal))
        {
            if (children.Count >= MaxSnapshotChildren || !property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            object? memberValue;
            try
            {
                memberValue = property.GetValue(value);
            }
            catch (Exception exception)
            {
                var failure = (exception as TargetInvocationException)?.InnerException ?? exception;
                children.Add(new DebugValueNode(property.Name, FriendlyType(property.PropertyType), $"<unavailable: {failure.GetType().Name}>", []));
                continue;
            }

            children.Add(CreateNode(property.Name, FriendlyType(property.PropertyType), memberValue, depth + 1, path));
        }

        foreach (var field in fields.OrderBy(static field => field.Name, StringComparer.Ordinal))
        {
            if (children.Count >= MaxSnapshotChildren
                || field.Name.StartsWith("__vela", StringComparison.Ordinal)
                || field.Name.StartsWith('<'))
            {
                continue;
            }

            object? memberValue;
            try
            {
                memberValue = field.GetValue(value);
            }
            catch (Exception exception)
            {
                var failure = (exception as TargetInvocationException)?.InnerException ?? exception;
                children.Add(new DebugValueNode(field.Name, FriendlyType(field.FieldType), $"<unavailable: {failure.GetType().Name}>", []));
                continue;
            }

            children.Add(CreateNode(field.Name, FriendlyType(field.FieldType), memberValue, depth + 1, path));
        }
    }

    private static bool IsScalar(object value) => value is string or char or bool
        or sbyte or byte or short or ushort or int or uint or long or ulong
        or float or double or decimal or Guid or DateTime or DateTimeOffset or TimeSpan or Enum;

    private static string FormatScalar(object value) => value switch
    {
        string text => "\"" + EscapeDisplayText(text) + "\"",
        char character => "'" + EscapeDisplayText(character.ToString()) + "'",
        bool boolean => boolean ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => SafeToString(value)
    };

    private static string FormatScalarOrToString(object? value) => value is null ? "null" : IsScalar(value) ? FormatScalar(value) : SafeToString(value);

    private static string FormatSequenceDisplay(object value, Type runtimeType, IEnumerable sequence, List<DebugValueNode> children)
    {
        var count = (value as ICollection)?.Count;
        var preview = string.Join(", ", children.Take(5).Select(static child => child.Value));
        var suffix = count is { } known ? $" ({known.ToString(CultureInfo.InvariantCulture)} items)" : string.Empty;
        return FriendlyType(runtimeType) + suffix + " [" + preview + (children.Count > 5 ? ", …" : string.Empty) + "]";
    }

    private static string SafeToString(object value)
    {
        try
        {
            return value.ToString() ?? FriendlyType(value.GetType());
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return FriendlyType(value.GetType());
        }
    }

    internal static string FriendlyType(Type type)
    {
        if (type.IsArray)
        {
            return FriendlyType(type.GetElementType()!) + "[]";
        }

        var nullable = Nullable.GetUnderlyingType(type);
        if (nullable is not null)
        {
            return FriendlyType(nullable) + "?";
        }

        var name = VelaTypeName.Of(type);
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick < 0)
        {
            return name;
        }

        var arguments = string.Join(", ", type.GetGenericArguments().Select(FriendlyType));
        return name[..tick] + "<" + arguments + ">";
    }

    private static string EscapeDisplayText(string text)
    {
        var builder = new StringBuilder(Math.Min(text.Length, MaxDisplayLength));
        foreach (var character in text)
        {
            if (builder.Length >= MaxDisplayLength)
            {
                builder.Append('…');
                break;
            }

            builder.Append(character switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) => "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
                _ => character.ToString()
            });
        }

        return builder.ToString();
    }

    private static string Truncate(string text) =>
        text.Length <= MaxDisplayLength ? text : text[..MaxDisplayLength] + "…";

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
