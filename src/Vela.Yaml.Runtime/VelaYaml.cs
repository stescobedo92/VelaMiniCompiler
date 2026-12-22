using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Vela.Runtime;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Vela.Yaml;

public static partial class VelaYaml
{
    public static Option<string> Get(string yaml, string key) => Read(yaml, [key], nested: false);

    public static Option<string> GetPath(string yaml, string path) =>
        path.Length is 0 or > 4096 ? Option.None<string>() : Read(yaml, path.Split('.'), nested: true);

    /// <summary>Decode a single JSON-schema YAML document with compiler-generated type metadata.</summary>
    public static Option<T> Deserialize<T>(string yaml, Func<JsonElement, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        if (!Parse(yaml, [], true, writer, out _))
        {
            return Option.None<T>();
        }

        writer.Flush();
        try
        {
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            return Option.Some(read(document.RootElement));
        }
        catch (JsonException)
        {
            return Option.None<T>();
        }
    }

    public static T ReadScalar<T>(JsonElement element, JsonSerializerContext context)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            JsonSerializer.Deserialize(element, typeof(T), context) is not T value ||
            value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f))
        {
            throw new JsonException();
        }

        return value;
    }

    public static string Text(JsonElement element, bool required, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } value ||
            value.Length > maxLength || required && string.IsNullOrWhiteSpace(value))
        {
            throw new JsonException();
        }

        return value;
    }

    public static Option<T> Optional<T>(JsonElement element, Func<JsonElement, T> read) =>
        element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? Option.None<T>() : Option.Some(read(element));

    public static IEnumerable<T> Sequence<T>(JsonElement element, Func<JsonElement, T> read) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().Select(read) : throw new JsonException();

    public static VelaHashMap<string, T> Map<T>(JsonElement element, Func<JsonElement, T> read)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }

        var result = new VelaHashMap<string, T>();
        foreach (var property in element.EnumerateObject())
        {
            result[property.Name] = read(property.Value);
        }

        return result;
    }

    public sealed class Fields
    {
        private readonly Dictionary<string, JsonElement> _items = new(StringComparer.Ordinal);
        internal Fields(JsonElement element)
        {
            foreach (var item in element.EnumerateObject())
            {
                _items.Add(item.Name, item.Value);
            }
        }

        public JsonElement Take(string name) => _items.Remove(name, out var value) ? value : default;
        internal bool HasUnknownFields => _items.Count != 0;
    }

    public static T Record<T>(JsonElement element, Func<Fields, T> read)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }

        var fields = new Fields(element);
        var value = read(fields);
        return fields.HasUnknownFields ? throw new JsonException() : value;
    }

    [GeneratedRegex(@"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex JsonNumber();

    private static void WriteScalar(Utf8JsonWriter writer, Scalar scalar)
    {
        var value = scalar.Value;
        if (scalar.Style == ScalarStyle.Plain)
        {
            switch (value)
            {
                case "": case "~": case "null": case "Null": case "NULL": writer.WriteNullValue(); return;
                case "true": case "True": case "TRUE": writer.WriteBooleanValue(true); return;
                case "false": case "False": case "FALSE": writer.WriteBooleanValue(false); return;
            }

            if (JsonNumber().IsMatch(value))
            {
                writer.WriteRawValue(value);
                return;
            }
        }

        writer.WriteStringValue(value);
    }

    private static Option<string> Read(string yaml, string[] path, bool nested) =>
        Parse(yaml, path, nested, null, out var value) && value is not null ? Option.Some(value) : Option.None<string>();

    // Validate to end-of-stream even after a path hit. Reject tags, aliases and duplicate keys at every depth.
    private static bool Parse(string yaml, string[] path, bool nested, Utf8JsonWriter? writer, out string? hit)
    {
        hit = null;
        if (yaml.Length > 1_048_576 || path.Length > 32 || (nested && path.Any(string.IsNullOrEmpty)))
        {
            return false;
        }

        using var reader = new StringReader(yaml);
        var parser = new Parser(reader);
        string? result = null;
        try
        {
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            if ((writer is null && !parser.Accept<MappingStart>(out _)) || !ReadNode(0, writer is null))
            {
                return false;
            }

            parser.Consume<DocumentEnd>();
            parser.Consume<StreamEnd>();
            hit = result;
            return true;
        }
        catch (YamlException)
        {
            return false;
        }

        bool ReadNode(int depth, bool matches)
        {
            if (depth > 32 || parser.Current is not NodeEvent node || !node.Anchor.IsEmpty || !node.Tag.IsEmpty)
            {
                return false;
            }

            if (parser.TryConsume<Scalar>(out var scalar))
            {
                if (writer is not null)
                {
                    WriteScalar(writer, scalar);
                }

                if (matches && depth == path.Length)
                {
                    result = scalar.Value;
                }

                return true;
            }

            if (depth != 0 && !nested)
            {
                return false;
            }

            if (parser.TryConsume<MappingStart>(out _))
            {
                writer?.WriteStartObject();
                var keys = new HashSet<string>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = parser.Consume<Scalar>();
                    if (!key.Anchor.IsEmpty || !key.Tag.IsEmpty || !keys.Add(key.Value))
                    {
                        return false;
                    }

                    writer?.WritePropertyName(key.Value);
                    if (!ReadNode(depth + 1, matches && depth < path.Length && key.Value == path[depth]))
                    {
                        return false;
                    }
                }

                writer?.WriteEndObject();
                return true;
            }

            if (!parser.TryConsume<SequenceStart>(out _))
            {
                return false;
            }

            writer?.WriteStartArray();
            var index = 0;
            while (!parser.TryConsume<SequenceEnd>(out _))
            {
                if (!ReadNode(depth + 1, matches && depth < path.Length && index.ToString(CultureInfo.InvariantCulture) == path[depth]))
                {
                    return false;
                }

                index++;
            }

            writer?.WriteEndArray();

            return true;
        }
    }
}
