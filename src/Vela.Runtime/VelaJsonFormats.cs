using System.Globalization;
using System.Text.Json;

namespace Vela.Runtime;

/// <summary>
/// Reads and writes the JSON of a type. The compiler writes one for each record and enum and combines them with the ones here,
/// so a program needs neither reflection nor a table of types.
/// </summary>
/// <typeparam name="T">The type.</typeparam>
public interface IVelaJson<T>
{
    /// <summary>Writes a value.</summary>
    static abstract void Write(Utf8JsonWriter writer, T value);

    /// <summary>Reads the value where the reader is. When it returns false, <paramref name="input"/> has the reason.</summary>
    static abstract bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out T value);
}

/// <summary>What the methods that read a JSON text share: the options and the first problem.</summary>
/// <param name="ignoresUnknownFields">Whether a field that the record does not have is skipped and not a problem.</param>
public struct VelaJsonInput(bool ignoresUnknownFields)
{
    private const int MaximumNameLength = 64;

    private string _path = string.Empty;
    private string _reason = string.Empty;

    /// <summary>Gets the problem with its place, such as <c>items[2].price: expected a Decimal</c>.</summary>
    internal readonly string Problem => _path.Length == 0 ? _reason : $"{_path}: {_reason}";

    /// <summary>Says that a value has another type or does not fit in it.</summary>
    public bool Expected(string what) => Fail("expected " + what);

    /// <summary>Says what is wrong. It always returns false.</summary>
    public bool Fail(string reason)
    {
        _reason = reason;
        return false;
    }

    /// <summary>Adds the field that contains the problem. It always returns false.</summary>
    public bool In(string field)
    {
        _path = _path.Length == 0 || _path[0] == '[' ? field + _path : $"{field}.{_path}";
        return false;
    }

    /// <summary>Adds the position of the element that contains the problem. It always returns false.</summary>
    public bool In(int index)
    {
        var place = $"[{index.ToString(CultureInfo.InvariantCulture)}]";
        _path = _path.Length == 0 || _path[0] == '[' ? place + _path : $"{place}.{_path}";
        return false;
    }

    /// <summary>Adds the key of a map that contains the problem, or its position. It always returns false.</summary>
    internal bool InKey(string key, int index) => IsPlain(key) ? In(key) : In(index);

    // A name that comes from outside is repeated only when it is short and has nothing special.
    private static bool IsPlain(string name) =>
        name.Length is > 0 and <= MaximumNameLength && name.All(static unit => char.IsLetterOrDigit(unit) || unit is '_' or '-');

    /// <summary>Returns which field has the name where the reader is, or -1. It looks first at the one that should come next.</summary>
    public static int Find(ref Utf8JsonReader reader, JsonEncodedText[] fields, int next)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if ((uint)next < (uint)fields.Length && reader.ValueTextEquals(fields[next].EncodedUtf8Bytes))
        {
            return next;
        }

        for (var index = 0; index < fields.Length; index++)
        {
            if (reader.ValueTextEquals(fields[index].EncodedUtf8Bytes))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Moves after a field that the record does not have, or fails.</summary>
    public bool Skip(ref Utf8JsonReader reader)
    {
        if (ignoresUnknownFields)
        {
            reader.Skip();
            return true;
        }

        var name = reader.GetString()!;
        return Fail(IsPlain(name) ? $"unknown field '{name}'" : "unknown field");
    }

    /// <summary>Says that a field appears twice.</summary>
    public bool Repeated(string field)
    {
        _ = Fail("the field appears twice");
        return In(field);
    }

    /// <summary>Says that a field is missing.</summary>
    public bool Missing(string field)
    {
        _ = Fail("the field is missing");
        return In(field);
    }
}

/// <summary>JSON of <see cref="string"/>.</summary>
public readonly struct VelaJsonText : IVelaJson<string>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, string value) => writer.WriteStringValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out string value)
    {
        value = reader.TokenType == JsonTokenType.String ? reader.GetString()! : null!;
        return value is not null || input.Expected("a Text");
    }
}

/// <summary>JSON of <see cref="bool"/>.</summary>
public readonly struct VelaJsonBool : IVelaJson<bool>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, bool value) => writer.WriteBooleanValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out bool value)
    {
        value = reader.TokenType == JsonTokenType.True;
        return value || reader.TokenType == JsonTokenType.False || input.Expected("a Bool");
    }
}

/// <summary>JSON of <see cref="int"/>.</summary>
public readonly struct VelaJsonInt : IVelaJson<int>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, int value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out int value)
    {
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out value)) || input.Expected("an Int");
    }
}

/// <summary>JSON of <see cref="uint"/>.</summary>
public readonly struct VelaJsonUInt : IVelaJson<uint>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, uint value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out uint value)
    {
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetUInt32(out value)) || input.Expected("a UInt");
    }
}

/// <summary>JSON of <see cref="long"/>.</summary>
public readonly struct VelaJsonLong : IVelaJson<long>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, long value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out long value)
    {
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out value)) || input.Expected("a Long");
    }
}

/// <summary>JSON of <see cref="float"/>.</summary>
public readonly struct VelaJsonFloat : IVelaJson<float>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, float value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out float value)
    {
        // .NET reads a number that is too large as infinity.
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetSingle(out value) && float.IsFinite(value)) || input.Expected("a Float");
    }
}

/// <summary>JSON of <see cref="double"/>.</summary>
public readonly struct VelaJsonDouble : IVelaJson<double>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, double value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out double value)
    {
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out value) && double.IsFinite(value)) || input.Expected("a Double");
    }
}

/// <summary>JSON of <see cref="decimal"/>.</summary>
public readonly struct VelaJsonDecimal : IVelaJson<decimal>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, decimal value) => writer.WriteNumberValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out decimal value)
    {
        value = 0;
        return (reader.TokenType == JsonTokenType.Number && reader.TryGetDecimal(out value)) || input.Expected("a Decimal");
    }
}

/// <summary>JSON of <see cref="Guid"/>.</summary>
public readonly struct VelaJsonUuid : IVelaJson<Guid>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, Guid value) => writer.WriteStringValue(value);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out Guid value)
    {
        value = default;
        return (reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out value)) || input.Expected("a Uuid");
    }
}

/// <summary>JSON of <see cref="DateOnly"/>, as <c>2026-12-23</c>.</summary>
public readonly struct VelaJsonDate : IVelaJson<DateOnly>
{
    private const string Format = "yyyy-MM-dd";

    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, DateOnly value)
    {
        Span<char> text = stackalloc char[Format.Length];
        _ = value.TryFormat(text, out var length, Format, CultureInfo.InvariantCulture);
        writer.WriteStringValue(text[..length]);
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out DateOnly value)
    {
        Span<char> text = stackalloc char[VelaJson.ShortTextLength];
        value = default;
        return (VelaJson.TryCopy(ref reader, text, out var length)
            && DateOnly.TryParseExact(text[..length], Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
            || input.Expected("a Date such as 2026-12-23");
    }
}

/// <summary>JSON of <see cref="VelaInstant"/>, as the text of ISO 8601.</summary>
public readonly struct VelaJsonInstant : IVelaJson<VelaInstant>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, VelaInstant value)
    {
        Span<char> text = stackalloc char[VelaInstant.MaximumLength];
        _ = value.TryFormat(text, out var length);
        writer.WriteStringValue(text[..length]);
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out VelaInstant value)
    {
        Span<char> text = stackalloc char[VelaJson.ShortTextLength];
        var parsed = VelaJson.TryCopy(ref reader, text, out var length) ? VelaInstant.Parse(text[..length]) : default;
        value = parsed.ValueOrDefault;
        return parsed.HasValue || input.Expected("an Instant such as 2026-12-23T10:00:00Z");
    }
}

/// <summary>JSON of the bytes of a value, in Base64.</summary>
public readonly struct VelaJsonBytes : IVelaJson<ReadOnlyMemory<byte>>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, ReadOnlyMemory<byte> value) => writer.WriteBase64StringValue(value.Span);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out ReadOnlyMemory<byte> value)
    {
        byte[]? bytes = null;
        var isRead = reader.TokenType == JsonTokenType.String && reader.TryGetBytesFromBase64(out bytes);
        value = bytes;
        return isRead || input.Expected("a Text in Base64");
    }
}

/// <summary>JSON of <see cref="VelaSecret"/>, which is read, such as the password of a request, and written as asterisks.</summary>
public readonly struct VelaJsonSecret : IVelaJson<VelaSecret>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, VelaSecret value) => writer.WriteStringValue(VelaSecret.Mask);

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out VelaSecret value)
    {
        value = reader.TokenType == JsonTokenType.String ? new VelaSecret(reader.GetString()!) : null!;
        return value is not null || input.Expected("a Text");
    }
}

#pragma warning disable CA1000 // The interface has static members, so that a format needs no object.

/// <summary>JSON of an optional value: <c>null</c> when it has none.</summary>
public readonly struct VelaJsonOption<T, TFormat> : IVelaJson<Option<T>>
    where TFormat : struct, IVelaJson<T>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, Option<T> value)
    {
        if (value.HasValue)
        {
            TFormat.Write(writer, value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out Option<T> value)
    {
        value = default;
        if (reader.TokenType == JsonTokenType.Null)
        {
            return true;
        }

        if (!TFormat.Read(ref reader, ref input, out var content))
        {
            return false;
        }

        value = new Option<T>(content);
        return true;
    }
}

/// <summary>JSON of a list.</summary>
public readonly struct VelaJsonList<T, TFormat> : IVelaJson<VelaVector<T>>
    where TFormat : struct, IVelaJson<T>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, VelaVector<T> value)
    {
        VelaJson.RequireDepth(writer);
        writer.WriteStartArray();
        foreach (var item in value)
        {
            TFormat.Write(writer, item);
        }

        writer.WriteEndArray();
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out VelaVector<T> value)
    {
        value = null!;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return input.Expected("a list");
        }

        var list = new VelaVector<T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (!TFormat.Read(ref reader, ref input, out var item))
            {
                return input.In(list.Count);
            }

            list.Append(item);
        }

        value = list;
        return true;
    }
}

/// <summary>JSON of an array, which is the same as the one of a list.</summary>
public readonly struct VelaJsonArray<T, TFormat> : IVelaJson<VelaArray<T>>
    where TFormat : struct, IVelaJson<T>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, VelaArray<T> value)
    {
        VelaJson.RequireDepth(writer);
        writer.WriteStartArray();
        foreach (var item in value)
        {
            TFormat.Write(writer, item);
        }

        writer.WriteEndArray();
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out VelaArray<T> value)
    {
        var isRead = VelaJsonList<T, TFormat>.Read(ref reader, ref input, out var list);
        value = isRead ? new VelaArray<T>(list) : null!;
        return isRead;
    }
}

/// <summary>JSON of a map with texts as keys, which is an object with any fields.</summary>
public readonly struct VelaJsonMap<T, TFormat> : IVelaJson<VelaHashMap<string, T>>
    where TFormat : struct, IVelaJson<T>
{
    /// <inheritdoc />
    public static void Write(Utf8JsonWriter writer, VelaHashMap<string, T> value)
    {
        VelaJson.RequireDepth(writer);
        writer.WriteStartObject();
        foreach (var (key, item) in value)
        {
            writer.WritePropertyName(key);
            TFormat.Write(writer, item);
        }

        writer.WriteEndObject();
    }

    /// <inheritdoc />
    public static bool Read(ref Utf8JsonReader reader, ref VelaJsonInput input, out VelaHashMap<string, T> value)
    {
        value = null!;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return input.Expected("an object");
        }

        var map = new VelaHashMap<string, T>();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var key = reader.GetString()!;
            if (map.Contains(key))
            {
                _ = input.Fail("the key appears twice");
                return input.InKey(key, map.Count);
            }

            _ = reader.Read();
            if (!TFormat.Read(ref reader, ref input, out var item))
            {
                return input.InKey(key, map.Count);
            }

            map.Set(key, item);
        }

        value = map;
        return true;
    }
}

#pragma warning restore CA1000
