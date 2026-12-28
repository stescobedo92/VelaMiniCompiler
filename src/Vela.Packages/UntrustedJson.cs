using System.Text.Json;

namespace Vela.Packages;

/// <summary>Reads JSON that a registry, or somebody between it and this computer, wrote.</summary>
internal static class UntrustedJson
{
    /// <summary>
    /// Reads the body of an answer as UTF-8, which is what JSON uses (RFC 8259), unless it starts with the mark of another
    /// Unicode encoding. The character set that the registry declares is not used: .NET throws
    /// <see cref="InvalidOperationException"/> when it does not know its name.
    /// </summary>
    internal static Task<string> ReadTextAsync(HttpContent content, CancellationToken cancellationToken)
    {
        content.Headers.ContentType = null;
        return content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>
    /// Whether the network or the registry is the cause of <paramref name="exception"/>, thrown while a body arrives. A body
    /// that does not decompress gives the second one with gzip and deflate, and the third one with Brotli.
    /// </summary>
    internal static bool IsBadAnswer(Exception exception) =>
        exception is HttpRequestException or HttpIOException or InvalidDataException
            or (InvalidOperationException and not ObjectDisposedException);

    /// <summary>
    /// Parses <paramref name="json"/> and decodes all its text. <see cref="JsonDocument"/> leaves that for later, and an escape
    /// such as <c>\ud800</c>, which is half of a character, would then fail far from here with another exception.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON, or it has half of a character.</exception>
    internal static JsonDocument Parse(string json, JsonDocumentOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(json, options);

            // The parser reads the text itself, so only an escape can hide half of a character. Metadata has no escapes, and
            // its strings are not decoded twice.
            if (json.Contains(@"\u", StringComparison.Ordinal))
            {
                DecodeText(document.RootElement);
            }

            return document;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // The first one is for an escape, and the second one for the text itself.
            document?.Dispose();
            throw new JsonException("The JSON has half of a character.", exception);
        }
    }

    // JsonDocument refuses more than 64 levels, so the recursion is bounded.
    private static void DecodeText(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    _ = property.Name;
                    DecodeText(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    DecodeText(item);
                }

                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }
}
