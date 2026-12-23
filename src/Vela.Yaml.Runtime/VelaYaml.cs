using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vela.Runtime;

namespace Vela.Yaml;

public static class VelaYaml
{
    public static Option<string> Get(string yaml, string key) => Read(yaml, [key], nested: false);

    public static Option<string> GetPath(string yaml, string path) =>
        path.Length is 0 or > 4096 ? Option.None<string>() : Read(yaml, path.Split('.'), nested: true);

    /// <summary>Reads a text with one document as a value, with the reader that the compiler wrote for its type.</summary>
    public static Option<T> Deserialize<T>(string yaml, Func<JsonElement, T> read) =>
        ReadAll(yaml, read, 1) is [var value] ? Option.Some(value) : Option.None<T>();

    /// <summary>Reads each document of a text. One that is not valid rejects all of them.</summary>
    public static Option<VelaVector<T>> DeserializeAll<T>(string yaml, Func<JsonElement, T> read) =>
        ReadAll(yaml, read, int.MaxValue) is { } values ? Option.Some(new VelaVector<T>(values)) : Option.None<VelaVector<T>>();

    private static List<T>? ReadAll<T>(string yaml, Func<JsonElement, T> read, int maximum)
    {
        ArgumentNullException.ThrowIfNull(read);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        using var reader = new YamlReader([], nested: true, writer);
        if (!reader.Load(yaml) || reader.Documents > maximum)
        {
            return null;
        }

        var values = new List<T>(reader.Documents);
        try
        {
            for (var index = 0; index < reader.Documents; index++)
            {
                buffer.ResetWrittenCount();
                writer.Reset();
                if (!reader.Read(index))
                {
                    return null;
                }

                writer.Flush();
                using var document = JsonDocument.Parse(buffer.WrittenMemory);
                values.Add(read(document.RootElement));
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return values;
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

    // A path is valid only in a valid document, so all of it is read even after the value is found.
    private static Option<string> Read(string yaml, string[] path, bool nested)
    {
        if (path.Length > 32 || (nested && path.Any(string.IsNullOrEmpty)))
        {
            return Option.None<string>();
        }

        using var reader = new YamlReader(path, nested, null);
        return reader.Load(yaml) && reader.Documents == 1 && reader.Read(0) && reader.Hit is { } value ? Option.Some(value) : Option.None<string>();
    }
}
