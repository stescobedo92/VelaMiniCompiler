using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Vela.Runtime;

/// <summary>Provides JSON operations for the explicitly imported Vela JSON module.</summary>
public static class VelaJson
{
    // Letters of every language stay as they are. The characters that HTML reads (< > & ' ") are still escaped, so the
    // text is safe inside a page.
    private static readonly JavaScriptEncoder Letters = JavaScriptEncoder.Create(UnicodeRanges.All);

    /// <summary>Serializes a record using compiler-generated metadata, including when trimmed.</summary>
    /// <param name="value">The record or list.</param>
    /// <param name="context">The metadata that the compiler generated for the type.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <exception cref="VelaFormatException">The value has something that JSON cannot contain, such as an infinite number.</exception>
    public static string Serialize<T>(T value, JsonSerializerContext context, string? sourceLocation = null)
    {
        // The generated code is used only with the default options. The encoder is therefore given to the writer.
        var text = JsonText.Take();
        try
        {
            JsonSerializer.Serialize(text.Writer, value, typeof(T), context);
            return text.Finish();
        }
        catch (Exception error) when (IsWrongInput(error))
        {
            throw new VelaFormatException($"The value cannot be written as JSON: {VelaFailure.Explain(error)}", sourceLocation, error);
        }
    }

    /// <summary>Copies the options of a generated context so that the letters of a field name stay as they are too.</summary>
    /// <param name="options">The options of the generated context.</param>
    public static JsonSerializerOptions KeepLetters(JsonSerializerOptions options) => new(options) { Encoder = Letters };

    /// <summary>Reads zero or one row. A shape mismatch is an error, distinct from an empty result.</summary>
    public static Option<T> SingleRow<T>(string rows, JsonSerializerContext context, Func<T, bool> validate)
        where T : class
    {
        using var document = JsonDocument.Parse(rows);
        var array = document.RootElement;
        if (array.GetArrayLength() == 0)
        {
            return Option.None<T>();
        }

        if (array.GetArrayLength() != 1 || JsonSerializer.Deserialize(array[0], typeof(T), context) is not T row || !validate(row))
        {
            throw new VelaIoException("Expected exactly one row matching the requested record.");
        }

        return Option.Some(row);
    }

    /// <summary>Returns None for malformed, missing, duplicate or incorrectly typed fields.</summary>
    public static Option<T> Deserialize<T>(string json, JsonSerializerContext context, Func<T, bool> validate)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(validate);
        try
        {
            return JsonSerializer.Deserialize(json, typeof(T), context) is T dto && validate(dto)
                ? Option.Some(dto) : Option.None<T>();
        }
        catch (Exception error) when (IsWrongInput(error))
        {
            return Option.None<T>();
        }
    }

    /// <summary>Returns one valid JSON string literal without using reflection.</summary>
    /// <param name="value">The text.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public static string Quote(string value, string? sourceLocation = null)
    {
        try
        {
            return $"\"{JsonEncodedText.Encode(value, Letters)}\"";
        }
        catch (ArgumentException error)
        {
            throw new VelaFormatException("The text is not valid Unicode.", sourceLocation, error);
        }
    }

    /// <summary>Returns whether the input is a complete JSON value.</summary>
    public static bool IsValid(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return true;
        }
        catch (Exception error) when (IsWrongInput(error))
        {
            return false;
        }
    }

    /// <summary>Returns canonical compact JSON or raises a source-aware format error.</summary>
    public static string Compact(string value, string sourceLocation) => Write(value, indented: false, sourceLocation);

    /// <summary>Returns indented JSON or raises a source-aware format error.</summary>
    public static string Pretty(string value, string sourceLocation) => Write(value, indented: true, sourceLocation);

    /// <summary>Returns a string property from a JSON object when present and string-valued.</summary>
    public static Option<string> TryGetText(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.String
            ? Option.Some(element.GetString() ?? string.Empty)
            : Option.None<string>();
    }

    /// <summary>Returns an Int property from a JSON object when present and representable.</summary>
    public static Option<int> TryGetInt(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out var number)
            ? Option.Some(number)
            : Option.None<int>();
    }

    /// <summary>Returns a Boolean property from a JSON object when present and Boolean-valued.</summary>
    public static Option<bool> TryGetBool(string value, string property, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(property, out var element)
            && element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Option.Some(element.GetBoolean())
            : Option.None<bool>();
    }

    /// <summary>.NET reports a text with half of a character, and a number that JSON does not have, as a wrong argument.</summary>
    private static bool IsWrongInput(Exception error) => error is JsonException or ArgumentException;

    private static JsonDocument Parse(string value, string sourceLocation)
    {
        try
        {
            return JsonDocument.Parse(value);
        }
        catch (Exception exception) when (IsWrongInput(exception))
        {
            throw new VelaFormatException("Invalid JSON input.", sourceLocation, exception);
        }
    }

    private static string Write(string value, bool indented, string sourceLocation)
    {
        using var document = Parse(value, sourceLocation);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Letters, Indented = indented });
        document.RootElement.WriteTo(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The writer that a thread uses again, so that a text does not need a new buffer.</summary>
    private sealed class JsonText
    {
        private const int MaximumKeptBytes = 64 * 1024;

        [ThreadStatic]
        private static JsonText? _free;

        private readonly ArrayBufferWriter<byte> _buffer = new(256);

        private JsonText() => Writer = new Utf8JsonWriter(_buffer, new JsonWriterOptions { Encoder = Letters, SkipValidation = true });

        internal Utf8JsonWriter Writer { get; }

        internal static JsonText Take()
        {
            var text = _free ?? new JsonText();
            _free = null;
            return text;
        }

        /// <summary>Gives the text and returns the writer to the thread. After a failure the writer is not used again.</summary>
        internal string Finish()
        {
            Writer.Flush();
            var text = Encoding.UTF8.GetString(_buffer.WrittenSpan);
            if (_buffer.Capacity <= MaximumKeptBytes)
            {
                _buffer.ResetWrittenCount();
                Writer.Reset();
                _free = this;
            }

            return text;
        }
    }
}
