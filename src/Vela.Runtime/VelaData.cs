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

    /// <summary>Decode a complete hexadecimal string, rejecting odd lengths and invalid digits.</summary>
    public static Option<ReadOnlyMemory<byte>> FromHex(string text)
    {
        try
        {
            return Option.Some<ReadOnlyMemory<byte>>(Convert.FromHexString(text));
        }
        catch (FormatException)
        {
            return Option.None<ReadOnlyMemory<byte>>();
        }
    }

    /// <summary>Use asynchronous file handles and retain create-new semantics for writers.</summary>
    public static Stream OpenStream(string path, bool create) =>
        new FileStream(path, create ? FileMode.CreateNew : FileMode.Open, create ? FileAccess.ReadWrite : FileAccess.Read,
            create ? FileShare.None : FileShare.Read, 4096, FileOptions.Asynchronous);

    /// <summary>Read a bounded block with cancellation, preserving partial reads.</summary>
    public static async Task<ReadOnlyMemory<byte>> ReadAsync(Stream stream, int count, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 16 * 1024 * 1024);
        token.ThrowIfCancellationRequested();
        var buffer = new byte[count];
        var read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
        return buffer.AsMemory(0, read);
    }

    /// <summary>Write the full slice with cancellation.</summary>
    public static Task WriteAsync(Stream stream, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.WriteAsync(bytes, token).AsTask();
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

    /// <summary>Byte dot product. Products fit in 16 bits, sums need wider lanes.</summary>
    public static long Dot(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
    {
        if (left.Length != right.Length)
        {
            throw new VelaIoException("dot_bytes requires two inputs of equal length.");
        }

        long sum = 0;
        var i = 0;
        for (; Vector.IsHardwareAccelerated && i <= left.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            Vector.Widen(new Vector<byte>(left.Span[i..]), out var a, out var b);
            Vector.Widen(new Vector<byte>(right.Span[i..]), out var c, out var d);
            sum += Total(a * c) + Total(b * d);
        }

        for (; i < left.Length; i++)
        {
            sum += left.Span[i] * right.Span[i];
        }

        return sum;

        static long Total(Vector<ushort> products)
        {
            Vector.Widen(products, out var low, out var high);
            return Vector.Sum(low) + Vector.Sum(high);
        }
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
    public static Option<string> XmlText(string document, string name, string? attribute = null)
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
            var found = false;
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Name == name)
                {
                    if (found)
                    {
                        return Option.None<string>();
                    }

                    found = true;
                    if (attribute is null)
                    {
                        result = reader.ReadElementContentAsString();
                    }
                    else
                    {
                        result = reader.GetAttribute(attribute);
                        reader.Read();
                    }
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
