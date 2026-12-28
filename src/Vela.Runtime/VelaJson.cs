using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Vela.Runtime;

/// <summary>Provides JSON operations for the explicitly imported Vela JSON module.</summary>
public static class VelaJson
{
    // Letters of every language stay as they are. The characters that HTML reads (< > & ' ") are still escaped, so the
    // text is safe inside a page.
    private static readonly JavaScriptEncoder Letters = JavaScriptEncoder.Create(UnicodeRanges.All);

    // Like .NET, so that a text that this module writes can also be read.
    private const int MaximumDepth = 64;

    // Every character of a date or an instant can be written with six bytes. A longer text is neither of them.
    internal const int ShortTextLength = 64;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Visits the raw elements of a JSON array in order. Returning false stops before the next element.</summary>
    public static int Each(string text, Func<string, bool> visit, string? location = null)
    {
        ArgumentNullException.ThrowIfNull(visit);
        try
        {
            var bytes = StrictUtf8.GetBytes(text);
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                throw new VelaFormatException("Expected a JSON array.", location);
            }

            var count = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                count++;
                if (!visit(StrictUtf8.GetString(bytes, start, (int)reader.BytesConsumed - start)))
                {
                    return count;
                }
            }

            if (reader.TokenType != JsonTokenType.EndArray || reader.Read())
            {
                throw new VelaFormatException("Expected one complete JSON array.", location);
            }

            return count;
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException)
        {
            throw new VelaFormatException("Invalid JSON array.", location, error);
        }
    }

    /// <summary>Prepares the names of the fields of a record, or of the cases of an enum.</summary>
    public static JsonEncodedText[] Names(params ReadOnlySpan<string> names)
    {
        var encoded = new JsonEncodedText[names.Length];
        for (var index = 0; index < names.Length; index++)
        {
            encoded[index] = JsonEncodedText.Encode(names[index], Letters);
        }

        return encoded;
    }

    /// <summary>Writes a value with the code that the compiler wrote for its type.</summary>
    /// <param name="value">The value.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <exception cref="VelaFormatException">The value has something that JSON cannot contain, such as an infinite number.</exception>
    public static string Serialize<T, TFormat>(T value, string? sourceLocation = null)
        where TFormat : struct, IVelaJson<T> => WriteValue<T, TFormat>(value, sourceLocation).Finish();

    /// <summary>Serializes directly to owned UTF-8, safe to keep after the next use of the thread's writer.</summary>
    public static byte[] SerializeUtf8<T, TFormat>(T value, string? sourceLocation = null)
        where TFormat : struct, IVelaJson<T> => WriteValue<T, TFormat>(value, sourceLocation).FinishUtf8();

    private static JsonText WriteValue<T, TFormat>(T value, string? sourceLocation)
        where TFormat : struct, IVelaJson<T>
    {
        var text = JsonText.Take();
        try
        {
            TFormat.Write(text.Writer, value);
            text.Writer.Flush();
            return text;
        }
        catch (Exception error)
        {
            text.Discard();
            if (!IsWrongInput(error))
            {
                throw;
            }

            throw new VelaFormatException($"The value cannot be written as JSON: {VelaFailure.Explain(error)}", sourceLocation, error);
        }
    }

    /// <summary>Returns None for malformed, missing, repeated, unknown or incorrectly typed fields.</summary>
    public static Option<T> Deserialize<T, TFormat>(string json)
        where TFormat : struct, IVelaJson<T>
    {
        var input = new VelaJsonInput(ignoresUnknownFields: false);
        return TryRead<T, TFormat>(json, ref input, out var value) ? new Option<T>(value) : default;
    }

    /// <summary>Returns the value, or the first problem with its place, such as <c>items[2].price: expected a Decimal</c>.</summary>
    /// <param name="json">The text.</param>
    /// <param name="isPartial">Whether the fields that a record does not have are ignored.</param>
    public static Result<T, string> Read<T, TFormat>(string json, bool isPartial)
        where TFormat : struct, IVelaJson<T>
    {
        var input = new VelaJsonInput(isPartial);
        return TryRead<T, TFormat>(json, ref input, out var value) ? Result.Ok<T, string>(value) : Result.Fail<T, string>(input.Problem);
    }

    /// <summary>Reads an already validated UTF-8 body with the same field checks and diagnostics as a text.</summary>
    public static Result<T, string> ReadUtf8<T, TFormat>(ReadOnlySpan<byte> json, bool isPartial)
        where TFormat : struct, IVelaJson<T>
    {
        var input = new VelaJsonInput(isPartial);
        return TryRead<T, TFormat>(json, ref input, out var value) ? Result.Ok<T, string>(value) : Result.Fail<T, string>(input.Problem);
    }

    /// <summary>Reads a value that is alone in some JSON.</summary>
    public static bool TryRead<T, TFormat>(ReadOnlySpan<byte> json, out T value)
        where TFormat : struct, IVelaJson<T>
    {
        var input = new VelaJsonInput(ignoresUnknownFields: false);
        return TryRead<T, TFormat>(json, ref input, out value);
    }

    /// <summary>Reads the name of one of the cases of an enum.</summary>
    public static bool ReadName(ref Utf8JsonReader reader, ref VelaJsonInput input, JsonEncodedText[] names, out int index)
    {
        ArgumentNullException.ThrowIfNull(names);
        index = reader.TokenType == JsonTokenType.String ? VelaJsonInput.Find(ref reader, names, 0) : -1;
        const int MaximumNames = 12;
        return index >= 0 || input.Expected(names.Length > MaximumNames
            ? "the name of a case"
            : "one of " + string.Join(", ", names.Select(static name => name.Value)));
    }

    /// <summary>Fails before a value inside too many other ones uses all the memory of the thread.</summary>
    /// <exception cref="JsonException">There are too many levels.</exception>
    public static void RequireDepth(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (writer.CurrentDepth >= MaximumDepth)
        {
            throw new JsonException($"it has more than {MaximumDepth} levels.");
        }
    }

    internal static bool TryCopy(ref Utf8JsonReader reader, scoped Span<char> text, out int length)
    {
        var isShort = reader.TokenType == JsonTokenType.String && !reader.HasValueSequence && reader.ValueSpan.Length <= text.Length;
        length = isShort ? reader.CopyString(text) : 0;
        return isShort;
    }

    private static bool TryRead<T, TFormat>(string json, ref VelaJsonInput input, out T value)
        where TFormat : struct, IVelaJson<T>
    {
        byte[] bytes = [];
        var length = 0;
        try
        {
            var size = FindSize(json);
            if (size > Array.MaxLength)
            {
                value = default!;
                return input.Fail("the text is too long");
            }

            bytes = ArrayPool<byte>.Shared.Rent(size);

            // A failed conversion can leave a partial prefix without returning a byte count.
            length = bytes.Length;
            length = StrictUtf8.GetBytes(json, bytes);
            return TryRead<T, TFormat>(bytes.AsSpan(0, length), ref input, out value);
        }
        catch (EncoderFallbackException)
        {
            value = default!;
            return input.Fail("the text is not valid Unicode");
        }
        finally
        {
            // The next user of the array must not see a password.
            bytes.AsSpan(0, length).Clear();
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    /// <summary>Returns a number of bytes that is enough for a text.</summary>
    private static int FindSize(string json)
    {
        // Three bytes for each character are quick to compute, but an array does not have room for them when the text is enormous.
        if (json.Length < Array.MaxLength / 3)
        {
            return StrictUtf8.GetMaxByteCount(json.Length);
        }

        try
        {
            return StrictUtf8.GetByteCount(json);
        }
        catch (ArgumentException error) when (error is not EncoderFallbackException)
        {
            // .NET does not count more than 2 GB.
            return int.MaxValue;
        }
    }

    private static bool TryRead<T, TFormat>(ReadOnlySpan<byte> json, ref VelaJsonInput input, out T value)
        where TFormat : struct, IVelaJson<T>
    {
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = MaximumDepth });
            _ = reader.Read();

            // Reading again finds anything that is after the value.
            return TFormat.Read(ref reader, ref input, out value) && !reader.Read();
        }
        catch (JsonException error)
        {
            value = default!;
            return input.Fail(string.Create(
                CultureInfo.InvariantCulture, $"the text is not valid JSON at line {error.LineNumber + 1}, byte {error.BytePositionInLine + 1}"));
        }
        catch (InvalidOperationException)
        {
            // This is how .NET reports half of a character inside a text.
            value = default!;
            return input.Fail("the text is not valid Unicode");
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

    /// <summary>Returns whether the input is a complete JSON value whose texts are valid Unicode.</summary>
    public static bool IsValid(string value)
    {
        var input = new VelaJsonInput(ignoresUnknownFields: false);
        return TryRead<bool, AnyValue>(value, ref input, out _);
    }

    /// <summary>Returns canonical compact JSON or raises a source-aware format error.</summary>
    public static string Compact(string value, string sourceLocation) => Write(value, indented: false, sourceLocation);

    /// <summary>Returns indented JSON or raises a source-aware format error.</summary>
    public static string Pretty(string value, string sourceLocation) => Write(value, indented: true, sourceLocation);

    /// <summary>Returns a string property from a JSON object when present and string-valued.</summary>
    public static Option<string> TryGetText(string value, string property, string sourceLocation) =>
        TryGet(value, property, sourceLocation, static element => element.ValueKind == JsonValueKind.String
            ? Option.Some(element.GetString()!)
            : Option.None<string>());

    /// <summary>Returns an Int property from a JSON object when present and representable.</summary>
    public static Option<int> TryGetInt(string value, string property, string sourceLocation) =>
        TryGet(value, property, sourceLocation, static element => element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number)
            ? Option.Some(number)
            : Option.None<int>());

    /// <summary>Returns a Boolean property from a JSON object when present and Boolean-valued.</summary>
    public static Option<bool> TryGetBool(string value, string property, string sourceLocation) =>
        TryGet(value, property, sourceLocation, static element => element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Option.Some(element.GetBoolean())
            : Option.None<bool>());

    /// <summary>.NET reports a text with half of a character, and a number that JSON does not have, as a wrong argument.</summary>
    private static bool IsWrongInput(Exception error) => error is JsonException or ArgumentException;

    private static Option<T> TryGet<T>(string value, string property, string sourceLocation, Func<JsonElement, Option<T>> read) =>
        Use(value, sourceLocation, (property, read), static (root, state) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(state.property, out var element) ? state.read(element) : Option.None<T>());

    private static string Write(string value, bool indented, string sourceLocation) => Use(value, sourceLocation, indented, static (root, indented) =>
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Letters, Indented = indented });
        root.WriteTo(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    });

    private static T Use<TState, T>(string value, string sourceLocation, TState state, Func<JsonElement, TState, T> use)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return use(document.RootElement, state);
        }
        catch (Exception error) when (error is InvalidOperationException || IsWrongInput(error))
        {
            // .NET finds an escape with half of a character when it uses the text, and reports it as an operation that is not valid.
            throw new VelaFormatException("Invalid JSON input.", sourceLocation, error);
        }
    }

    /// <summary>A value of any type, which is only read to find what is wrong in it.</summary>
    private readonly struct AnyValue : IVelaJson<bool>
    {
        public static void Write(Utf8JsonWriter writer, bool value) => throw new NotSupportedException();

        public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out bool value)
        {
            value = true;
            do
            {
                // Half of a character is an escape from \ud800 to \udfff.
                if (reader.ValueIsEscaped && (reader.ValueSpan.IndexOf("\\ud"u8) >= 0 || reader.ValueSpan.IndexOf("\\uD"u8) >= 0))
                {
                    _ = reader.GetString();
                }
            }
            while (reader.Read());

            return true;
        }
    }

    /// <summary>The writer that a thread uses again, so that a text does not need a new buffer.</summary>
    private sealed class JsonText : IBufferWriter<byte>
    {
        private const int MinimumBytes = 1024;
        private const int MaximumKeptBytes = 64 * 1024;

        [ThreadStatic]
        private static JsonText? _free;

        private byte[] _bytes = [];
        private int _length;

        private JsonText() => Writer = new Utf8JsonWriter(this, new JsonWriterOptions { Encoder = Letters, SkipValidation = true });

        internal Utf8JsonWriter Writer { get; }

        internal static JsonText Take()
        {
            var text = _free ?? new JsonText();
            _free = null;
            return text;
        }

        public void Advance(int count) => _length += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Reserve(sizeHint);
            return _bytes.AsMemory(_length);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Reserve(sizeHint);
            return _bytes.AsSpan(_length);
        }

        /// <summary>Gives the text and returns the writer to the thread. After a failure the writer is not used again.</summary>
        internal string Finish()
        {
            var text = Encoding.UTF8.GetString(_bytes, 0, _length);
            Release();
            return text;
        }

        internal byte[] FinishUtf8()
        {
            var bytes = _bytes.AsSpan(0, _length).ToArray();
            Release();
            return bytes;
        }

        internal void Discard()
        {
            // A failed writer can have pending bytes beyond the last Advance.
            if (_bytes.Length > 0)
            {
                Writer.Reset();
                ArrayPool<byte>.Shared.Return(_bytes, clearArray: true);
                _bytes = [];
            }
        }

        private void Release()
        {
            // The next user of the array must not see what the text says.
            _bytes.AsSpan(0, _length).Clear();
            _length = 0;
            if (_bytes.Length > MaximumKeptBytes)
            {
                ArrayPool<byte>.Shared.Return(_bytes);
                _bytes = [];
            }

            Writer.Reset();
            _free = this;
        }

        private void Reserve(int count)
        {
            count = Math.Max(count, 1);
            if (_bytes.Length - _length >= count)
            {
                return;
            }

            var larger = ArrayPool<byte>.Shared.Rent(checked((int)Math.Max(Math.Min(_bytes.Length * 2L, Array.MaxLength), Math.Max(_length + (long)count, MinimumBytes))));
            var written = _bytes.AsSpan(0, _length);
            written.CopyTo(larger);
            if (_bytes.Length > 0)
            {
                written.Clear();
                ArrayPool<byte>.Shared.Return(_bytes);
            }

            _bytes = larger;
        }
    }
}
