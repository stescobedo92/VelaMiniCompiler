using System.Text.Json;

namespace Vela.Packages;

/// <summary>Reads JSON that a registry, or somebody between it and this computer, wrote.</summary>
internal static class UntrustedJson
{
    /// <summary>
    /// Parses <paramref name="json"/> and decodes all its text. <see cref="JsonDocument"/> leaves that for later, and an escape
    /// such as <c>\ud800</c>, which is half of a character, would then fail far from here with another exception.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON, or an escape is half of a character.</exception>
    internal static JsonDocument Parse(string json, JsonDocumentOptions options = default)
    {
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(json, options);

            // Only an escape can write half of a character. Metadata has none, so its strings are not decoded twice.
            if (json.Contains(@"\u", StringComparison.Ordinal))
            {
                DecodeText(document.RootElement);
            }

            return document;
        }
        catch (InvalidOperationException exception)
        {
            document?.Dispose();
            throw new JsonException("The JSON has an escape that is half of a character.", exception);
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
