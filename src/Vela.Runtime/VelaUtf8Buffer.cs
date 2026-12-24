using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Runtime;

/// <summary>
/// The UTF-8 bytes of a text, in the buffer of the caller when they fit there and in a pooled one otherwise. The text can
/// be a password, so <see cref="Dispose"/> clears the bytes.
/// </summary>
internal readonly ref struct VelaUtf8Buffer
{
    internal static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly byte[]? _rented;
    private readonly Span<byte> _bytes;

    /// <summary>Encodes <paramref name="text"/> after the bytes of <paramref name="prefix"/>.</summary>
    /// <exception cref="VelaFormatException">The text has half of a character.</exception>
    public VelaUtf8Buffer(ReadOnlySpan<char> text, Span<byte> buffer, string sourceLocation, ReadOnlySpan<byte> prefix = default)
    {
        try
        {
            if (text.Length > (buffer.Length - prefix.Length) / 3)
            {
                var count = Strict.GetByteCount(text) + prefix.Length;
                if (count > buffer.Length)
                {
                    buffer = _rented = ArrayPool<byte>.Shared.Rent(count);
                }
            }

            prefix.CopyTo(buffer);
            _bytes = buffer[..(prefix.Length + Strict.GetBytes(text, buffer[prefix.Length..]))];
        }
        catch (EncoderFallbackException)
        {
            // The .NET exception contains the character, which can be part of a password.
            if (_rented is not null)
            {
                ArrayPool<byte>.Shared.Return(_rented, clearArray: true);
            }

            throw new VelaFormatException("The text is not valid Unicode.", sourceLocation);
        }
    }

    public ReadOnlySpan<byte> Bytes => _bytes;

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_bytes);
        if (_rented is not null)
        {
            ArrayPool<byte>.Shared.Return(_rented);
        }
    }
}
