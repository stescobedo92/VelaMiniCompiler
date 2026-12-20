using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Vela.Runtime;

/// <summary>Scalar and binary operations exposed by opt-in core modules.</summary>
public static class VelaData
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Keep the declared type contract at the managed package boundary.</summary>
    public static T ManagedResult<T>(T result) => result ?? throw new VelaIoException("A managed method returned null.");

    /// <summary>Parse the canonical dashed UUID format.</summary>
    public static Option<Guid> ParseUuid(string value) =>
        Guid.TryParseExact(value, "D", out var id) ? Option.Some(id) : Option.None<Guid>();

    /// <summary>Parse a calendar date without a local time zone.</summary>
    public static Option<DateOnly> ParseDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? Option.Some(date) : Option.None<DateOnly>();

    /// <summary>Format a calendar date independently of the host culture.</summary>
    public static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Immutable storage shared by byte slices.</summary>
    public static ReadOnlyMemory<byte> Encode(string value) => Utf8.GetBytes(value);

    /// <summary>Reject binary values that are not valid UTF-8.</summary>
    public static Option<string> Decode(ReadOnlyMemory<byte> value)
    {
        try
        {
            return Option.Some(Utf8.GetString(value.Span));
        }
        catch (DecoderFallbackException)
        {
            return Option.None<string>();
        }
    }

    /// <summary>Read a bounded block. A zero-length result marks end of stream.</summary>
    public static ReadOnlyMemory<byte> Read(Stream stream, int count)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 16 * 1024 * 1024);
        var buffer = new byte[count];
        return buffer.AsMemory(0, stream.Read(buffer, 0, count));
    }

    /// <summary>Write an immutable byte view to a stream.</summary>
    public static void Write(Stream stream, ReadOnlyMemory<byte> bytes) => stream.Write(bytes.Span);

    /// <summary>Sum unsigned bytes with widened SIMD lanes and a scalar tail.</summary>
    public static long Sum(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        long sum = 0;
        while (Vector.IsHardwareAccelerated && span.Length >= Vector<byte>.Count)
        {
            Vector.Widen(new Vector<byte>(span), out var first, out var second);
            sum += Vector.Sum(first) + Vector.Sum(second);
            span = span[Vector<byte>.Count..];
        }

        foreach (var item in span)
        {
            sum += item;
        }

        return sum;
    }

    /// <summary>Match supported regular expressions with bounded work and no backtracking.</summary>
    public static Option<bool> Matches(string value, string pattern)
    {
        if (pattern.Length > 4096)
        {
            return Option.None<bool>();
        }

        try
        {
            return Option.Some(Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
                TimeSpan.FromMilliseconds(250)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            return Option.None<bool>();
        }
    }

    /// <summary>Read one simple XML element after validating the full bounded document.</summary>
    public static Option<string> XmlText(string document, string name)
    {
        if (document.Length > 1_048_576)
        {
            return Option.None<string>();
        }

        try
        {
            using var text = new StringReader(document);
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_048_576
            });
            string? result = null;
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Name == name)
                {
                    if (result is not null)
                    {
                        return Option.None<string>();
                    }

                    result = reader.ReadElementContentAsString();
                }
                else if (!reader.Read())
                {
                    break;
                }
            }

            return result is null ? Option.None<string>() : Option.Some(result);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return Option.None<string>();
        }
    }
}
