using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Vela.Runtime;

/// <summary>Scalar and binary operations exposed by opt-in core modules.</summary>
public static class VelaData
{
    private const int MaximumBlock = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Keep the declared type contract at the managed package boundary.</summary>
    public static T ManagedResult<T>(T result, string sourceLocation) =>
        result ?? throw new VelaIoException("A managed method returned null.", sourceLocation);

    /// <summary>Gives the Vela failure for an exception of a managed package, or null for one that nobody can handle.</summary>
    public static VelaRuntimeException? ManagedFailure(string method, Exception error, string sourceLocation) => error switch
    {
        VelaRuntimeException or OutOfMemoryException => null,
        OperationCanceledException => new VelaCancellationException(sourceLocation, error),
        _ => new VelaIoException($"{method} failed: {VelaFailure.Explain(error)}", sourceLocation, error)
    };

    /// <summary>Parse the canonical dashed UUID format.</summary>
    public static Option<Guid> ParseUuid(string value) =>
        Guid.TryParseExact(value, "D", out var id) ? Option.Some(id) : Option.None<Guid>();

    /// <summary>Parse a calendar date without a local time zone.</summary>
    public static Option<DateOnly> ParseDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? Option.Some(date) : Option.None<DateOnly>();

    /// <summary>Format a calendar date independently of the host culture.</summary>
    public static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Adds days to a date.</summary>
    public static DateOnly AddDays(DateOnly date, int days, string sourceLocation)
    {
        try
        {
            return date.AddDays(days);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new VelaOverflowException("Date addition", sourceLocation, error);
        }
    }

    /// <summary>Immutable storage shared by byte slices.</summary>
    public static ReadOnlyMemory<byte> Encode(string value, string sourceLocation)
    {
        try
        {
            return Utf8.GetBytes(value);
        }
        catch (EncoderFallbackException error)
        {
            throw new VelaFormatException("The text is not valid Unicode.", sourceLocation, error);
        }
    }

    /// <summary>Gives part of the bytes without a copy.</summary>
    public static ReadOnlyMemory<byte> Slice(ReadOnlyMemory<byte> bytes, int start, int length, string sourceLocation) =>
        (ulong)(uint)start + (uint)length <= (uint)bytes.Length
            ? bytes.Slice(start, length)
            : throw new VelaIndexOutOfRangeException(start, bytes.Length, sourceLocation);

    /// <summary>Gives one byte.</summary>
    public static int Get(ReadOnlyMemory<byte> bytes, int index, string sourceLocation) =>
        (uint)index < (uint)bytes.Length ? bytes.Span[index] : throw new VelaIndexOutOfRangeException(index, bytes.Length, sourceLocation);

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
    public static Stream OpenStream(string path, bool create, string sourceLocation)
    {
        try
        {
            return new FileStream(path, create ? FileMode.CreateNew : FileMode.Open, create ? FileAccess.ReadWrite : FileAccess.Read,
                create ? FileShare.None : FileShare.Read, 4096, FileOptions.Asynchronous);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Read a bounded block with cancellation, preserving partial reads.</summary>
    public static async Task<ReadOnlyMemory<byte>> ReadAsync(Stream stream, int count, VelaCancellation cancellation, string sourceLocation)
    {
        try
        {
            var buffer = NewBlock(count, sourceLocation);
            return buffer.AsMemory(0, await stream.ReadAsync(buffer.AsMemory(), cancellation.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, error);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Write the full slice with cancellation.</summary>
    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> bytes, VelaCancellation cancellation, string sourceLocation)
    {
        try
        {
            await stream.WriteAsync(bytes, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, error);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Read a bounded block. A zero-length result marks end of stream.</summary>
    public static ReadOnlyMemory<byte> Read(Stream stream, int count, string sourceLocation)
    {
        try
        {
            var buffer = NewBlock(count, sourceLocation);
            return buffer.AsMemory(0, stream.Read(buffer, 0, count));
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Write an immutable byte view to a stream.</summary>
    public static void Write(Stream stream, ReadOnlyMemory<byte> bytes, string sourceLocation)
    {
        try
        {
            stream.Write(bytes.Span);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Gives the number of bytes of a stream.</summary>
    public static long Length(Stream stream, string sourceLocation)
    {
        try
        {
            return stream.Length;
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Goes back to the first byte.</summary>
    public static void Rewind(Stream stream, string sourceLocation)
    {
        try
        {
            stream.Seek(0, SeekOrigin.Begin);
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Closes a stream. This can write the last bytes, so it can fail.</summary>
    public static void Close(Stream stream, string sourceLocation)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private static byte[] NewBlock(int count, string sourceLocation) => count is < 1 or > MaximumBlock
        ? throw new VelaIoException($"A read takes from 1 to {MaximumBlock} bytes.", sourceLocation)
        : new byte[count];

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
    public static long Dot(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right, string sourceLocation)
    {
        if (left.Length != right.Length)
        {
            throw new VelaIoException("dot_bytes requires two inputs of equal length.", sourceLocation);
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
