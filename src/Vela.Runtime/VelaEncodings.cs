using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace Vela.Runtime;

/// <summary>Changes bytes to text and back.</summary>
public static class VelaBytes
{
    /// <summary>Joins two values in a new one.</summary>
    public static ReadOnlyMemory<byte> Concat(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right, string sourceLocation)
    {
        if (left.Length > Array.MaxLength - right.Length)
        {
            throw new VelaOverflowException("bytes concatenation", sourceLocation);
        }

        var bytes = GC.AllocateUninitializedArray<byte>(left.Length + right.Length);
        left.Span.CopyTo(bytes);
        right.Span.CopyTo(bytes.AsSpan(left.Length));
        return bytes;
    }

    /// <summary>Reads standard Base64 with its padding. Spaces and line breaks do not count.</summary>
    public static Option<ReadOnlyMemory<byte>> FromBase64(string text)
    {
        // The exact size of a text without spaces. Another one needs a copy.
        var size = (text.Length / 4 * 3) - (text.EndsWith("==", StringComparison.Ordinal) ? 2 : text.EndsWith('=') ? 1 : 0);
        var bytes = new byte[Math.Max(0, size)];
        return Convert.TryFromBase64String(text, bytes, out var count)
            ? Option.Some<ReadOnlyMemory<byte>>(count == bytes.Length ? bytes : bytes.AsSpan(0, count).ToArray())
            : Option.None<ReadOnlyMemory<byte>>();
    }

    /// <summary>Writes Base64 with the characters that a URL and a file name accept, without padding.</summary>
    public static string ToBase64Url(ReadOnlyMemory<byte> bytes) => Base64Url.EncodeToString(bytes.Span);

    /// <summary>Reads the Base64 of a URL, with or without padding.</summary>
    public static Option<ReadOnlyMemory<byte>> FromBase64Url(string text)
    {
        var bytes = new byte[Base64Url.GetMaxDecodedLength(text.Length)];
        return Base64Url.DecodeFromChars(text, bytes, out _, out var count) == OperationStatus.Done
            ? Option.Some<ReadOnlyMemory<byte>>(bytes.AsMemory(0, count))
            : Option.None<ReadOnlyMemory<byte>>();
    }
}

public static partial class VelaEncoding
{
    // Letters of every language stay as they are. The characters that HTML reads are written as entities.
    private static readonly HtmlEncoder Html = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>Writes a text as one part of a URL: a value of the query or a segment of the path.</summary>
    public static string UrlEncode(string value) => Uri.EscapeDataString(value);

    /// <summary>Reads a text that <see cref="UrlEncode"/> wrote. A plus sign stays as it is.</summary>
    /// <exception cref="VelaFormatException">A percent sign has no two hexadecimal digits, or the bytes are not UTF-8.</exception>
    public static string UrlDecode(string value, string sourceLocation)
    {
        var next = value.IndexOf('%', StringComparison.Ordinal);
        if (next < 0)
        {
            return value;
        }

        var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(value));
        try
        {
            var count = 0;
            var rest = value.AsSpan();
            while (next >= 0)
            {
                count += StrictUtf8.GetBytes(rest[..next], bytes.AsSpan(count));
                if (rest.Length < next + 3
                    || Convert.FromHexString(rest.Slice(next + 1, 2), bytes.AsSpan(count, 1), out _, out _) != OperationStatus.Done)
                {
                    throw new VelaFormatException("A percent sign needs two hexadecimal digits after it.", sourceLocation);
                }

                count++;
                rest = rest[(next + 3)..];
                next = rest.IndexOf('%');
            }

            count += StrictUtf8.GetBytes(rest, bytes.AsSpan(count));
            return StrictUtf8.GetString(bytes, 0, count);
        }
        catch (Exception error) when (error is DecoderFallbackException or EncoderFallbackException)
        {
            throw WrongText(error, sourceLocation);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    /// <summary>Writes a text so that HTML shows it and never reads it as a tag, an entity or the end of an attribute.</summary>
    public static string HtmlEncode(string value) => Html.Encode(value);
}
