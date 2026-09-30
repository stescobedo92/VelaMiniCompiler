using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Vela.Packages.Tuf;

/// <summary>OLPC / securesystemslib canonical JSON: sorted keys, no whitespace, integer numbers, raw UTF-8 strings.</summary>
internal static class TufCanonicalJson
{
    public static byte[] EncodeSignedPortion(ReadOnlySpan<byte> metadataJson)
    {
        using var document = JsonDocument.Parse(metadataJson.ToArray());
        if (!document.RootElement.TryGetProperty("signed", out var signed))
        {
            throw new TufVerificationException("TUF metadata is missing the signed portion.");
        }

        return Encode(signed);
    }

    public static byte[] Encode(JsonElement element)
    {
        using var stream = new MemoryStream();
        try
        {
            WriteElement(stream, element);
        }
        catch (InvalidOperationException ex)
        {
            // System.Text.Json refuses to materialize names or strings that contain unpaired surrogates.
            throw new TufVerificationException("TUF metadata contains a string that is not valid Unicode.", ex);
        }

        return stream.ToArray();
    }

    private static void WriteElement(Stream stream, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(stream, element);
                break;
            case JsonValueKind.Array:
                WriteArray(stream, element);
                break;
            case JsonValueKind.String:
                WriteString(stream, element.GetString() ?? string.Empty);
                break;
            case JsonValueKind.Number:
                WriteNumber(stream, element);
                break;
            case JsonValueKind.True:
                stream.WriteByte((byte)'t');
                stream.WriteByte((byte)'r');
                stream.WriteByte((byte)'u');
                stream.WriteByte((byte)'e');
                break;
            case JsonValueKind.False:
                stream.WriteByte((byte)'f');
                stream.WriteByte((byte)'a');
                stream.WriteByte((byte)'l');
                stream.WriteByte((byte)'s');
                stream.WriteByte((byte)'e');
                break;
            case JsonValueKind.Null:
                stream.WriteByte((byte)'n');
                stream.WriteByte((byte)'u');
                stream.WriteByte((byte)'l');
                stream.WriteByte((byte)'l');
                break;
            default:
                throw new TufVerificationException("Unsupported JSON value in TUF metadata.");
        }
    }

    private static void WriteObject(Stream stream, JsonElement element)
    {
        stream.WriteByte((byte)'{');
        var first = true;
        foreach (var property in element.EnumerateObject().OrderBy(static property => property.Name, StringComparer.Ordinal))
        {
            if (!first)
            {
                stream.WriteByte((byte)',');
            }

            first = false;
            WriteString(stream, property.Name);
            stream.WriteByte((byte)':');
            WriteElement(stream, property.Value);
        }

        stream.WriteByte((byte)'}');
    }

    private static void WriteArray(Stream stream, JsonElement element)
    {
        stream.WriteByte((byte)'[');
        var first = true;
        foreach (var item in element.EnumerateArray())
        {
            if (!first)
            {
                stream.WriteByte((byte)',');
            }

            first = false;
            WriteElement(stream, item);
        }

        stream.WriteByte((byte)']');
    }

    private static void WriteString(Stream stream, string value)
    {
        // Canonical JSON escapes only '"' and '\'; everything else, control characters included, is raw UTF-8.
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        stream.WriteByte((byte)'"');
        stream.Write(Encoding.UTF8.GetBytes(escaped));
        stream.WriteByte((byte)'"');
    }

    private static void WriteNumber(Stream stream, JsonElement element)
    {
        if (element.TryGetInt64(out var integer))
        {
            stream.Write(Encoding.UTF8.GetBytes(integer.ToString(CultureInfo.InvariantCulture)));
            return;
        }

        throw new TufVerificationException("TUF metadata contains non-integer numeric values.");
    }
}
