using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Runtime;

/// <summary>A key of 32 bytes for AES-256-GCM. It never shows its value by itself.</summary>
public sealed class VelaCryptoKey : IEquatable<VelaCryptoKey>
{
    internal const int Size = 32;

    private readonly byte[] _bytes;

    private VelaCryptoKey(byte[] bytes) => _bytes = bytes;

    internal ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>Creates a random key.</summary>
    public static VelaCryptoKey Create() => new(RandomNumberGenerator.GetBytes(Size));

    /// <summary>Reads a key that <see cref="ToBase64"/> wrote.</summary>
    /// <exception cref="VelaFormatException">The text is not the Base64 of 32 bytes. The message does not contain it.</exception>
    public static VelaCryptoKey FromBase64(string text, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = new byte[Size];
        return Convert.TryFromBase64String(text, bytes, out var count) && count == Size
            ? new VelaCryptoKey(bytes)
            : throw new VelaFormatException("A key is the Base64 text of 32 bytes, such as the one that crypto.key_to_base64 gives.", sourceLocation);
    }

    /// <summary>Gives the key as text, for the place that keeps the secrets of the program.</summary>
    public string ToBase64() => Convert.ToBase64String(_bytes);

    /// <summary>Compares two keys in constant time.</summary>
    public bool Equals(VelaCryptoKey? other) => other is not null && CryptographicOperations.FixedTimeEquals(_bytes, other._bytes);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as VelaCryptoKey);

    /// <summary>Gives the same number for every key, because a number of its own would say something about it.</summary>
    public override int GetHashCode() => Size;

    /// <inheritdoc />
    public override string ToString() => "CryptoKey(***)";
}

public static partial class VelaCrypto
{
    // The format of the encrypted bytes. It cannot change: the programs keep them. Another one needs another version.
    //   1 byte    version, always 1
    //   12 bytes  nonce, random
    //   n bytes   ciphertext, as long as the plaintext
    //   16 bytes  tag
    // The additional data are the version byte and the UTF-8 bytes of the context. The text form is Base64url without padding.
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 1 + NonceSize;
    private const int Overhead = HeaderSize + TagSize;

    private const int StackSize = 512;

    /// <summary>Creates cryptographically secure random bytes.</summary>
    public static ReadOnlyMemory<byte> RandomBytes(int count, string sourceLocation) => count is < 1 or > 1_048_576
        ? throw new VelaFormatException("Crypto random byte count must be between 1 and 1048576.", sourceLocation)
        : RandomNumberGenerator.GetBytes(count);

    /// <summary>Creates a random text of 256 bits with 43 characters that a URL, a cookie and a file name accept.</summary>
    public static string RandomToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>Computes a SHA-256 digest.</summary>
    public static ReadOnlyMemory<byte> Sha256Bytes(ReadOnlyMemory<byte> data) => SHA256.HashData(data.Span);

    /// <summary>Computes a SHA-512 digest.</summary>
    public static ReadOnlyMemory<byte> Sha512Bytes(ReadOnlyMemory<byte> data) => SHA512.HashData(data.Span);

    /// <summary>Computes an HMAC-SHA-256.</summary>
    public static ReadOnlyMemory<byte> HmacSha256Bytes(ReadOnlyMemory<byte> key, ReadOnlyMemory<byte> data) => HMACSHA256.HashData(key.Span, data.Span);

    /// <summary>Compares an HMAC-SHA-256 in constant time with hexadecimal text, in upper or lower case.</summary>
    /// <exception cref="VelaFormatException">The key is empty: anybody can sign with that key.</exception>
    public static bool VerifyHmacSha256(ReadOnlyMemory<byte> key, ReadOnlyMemory<byte> body, string expected, string sourceLocation)
    {
        if (key.IsEmpty)
        {
            throw new VelaFormatException("The key of a signature cannot be empty.", sourceLocation);
        }

        Span<byte> signature = stackalloc byte[HMACSHA256.HashSizeInBytes];
        if (expected.Length != 2 * signature.Length || Convert.FromHexString(expected, signature, out _, out _) != OperationStatus.Done)
        {
            return false;
        }

        Span<byte> actual = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key.Span, body.Span, actual);
        return CryptographicOperations.FixedTimeEquals(actual, signature);
    }

    /// <summary>Encrypts text with AES-256-GCM and a random nonce. Only the same key and the same context open it.</summary>
    public static string Encrypt(VelaCryptoKey key, string text, string context, string sourceLocation)
    {
        using var plain = new VelaUtf8Buffer(text, stackalloc byte[StackSize], sourceLocation);
        var size = plain.Bytes.Length + Overhead;
        byte[]? rented = null;
        var output = size <= StackSize ? stackalloc byte[StackSize] : rented = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Seal(key, plain.Bytes, context, output[..size], AesGcm.IsSupported, sourceLocation);
            return Base64Url.EncodeToString(output[..size]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Encrypts bytes like <see cref="Encrypt"/>.</summary>
    public static ReadOnlyMemory<byte> EncryptBytes(VelaCryptoKey key, ReadOnlyMemory<byte> data, string context, string sourceLocation)
    {
        var output = new byte[data.Length + Overhead];
        Seal(key, data.Span, context, output, AesGcm.IsSupported, sourceLocation);
        return output;
    }

    /// <summary>Opens a text of <see cref="Encrypt"/>. Gives None for another key, another context or a changed text.</summary>
    public static Option<string> Decrypt(VelaCryptoKey key, string sealedText, string context, string sourceLocation)
    {
        var size = Base64Url.GetMaxDecodedLength(sealedText.Length);
        byte[]? rentedInput = null;
        byte[]? rentedOutput = null;
        var input = size <= StackSize ? stackalloc byte[StackSize] : rentedInput = ArrayPool<byte>.Shared.Rent(size);
        var output = size <= StackSize ? stackalloc byte[StackSize] : rentedOutput = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            var isBase64 = Base64Url.DecodeFromChars(sealedText, input, out _, out var count) == OperationStatus.Done;
            input = input[..(isBase64 ? count : 0)];
            output = output[..Math.Max(0, input.Length - Overhead)];
            return Open(key, input, context, output, AesGcm.IsSupported, sourceLocation)
                ? Option.Some(VelaUtf8Buffer.Strict.GetString(output))
                : Option.None<string>();
        }
        catch (DecoderFallbackException)
        {
            // The program encrypted bytes that are not text.
            return Option.None<string>();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(output);
            if (rentedInput is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedInput);
                ArrayPool<byte>.Shared.Return(rentedOutput!);
            }
        }
    }

    /// <summary>Opens the bytes of <see cref="EncryptBytes"/>. Gives None for another key, another context or changed bytes.</summary>
    public static Option<ReadOnlyMemory<byte>> DecryptBytes(VelaCryptoKey key, ReadOnlyMemory<byte> sealedBytes, string context, string sourceLocation)
    {
        var output = new byte[Math.Max(0, sealedBytes.Length - Overhead)];
        return Open(key, sealedBytes.Span, context, output, AesGcm.IsSupported, sourceLocation)
            ? Option.Some<ReadOnlyMemory<byte>>(output)
            : Option.None<ReadOnlyMemory<byte>>();
    }

    private static void Seal(VelaCryptoKey key, ReadOnlySpan<byte> plain, string context, Span<byte> output, bool isSupported, string sourceLocation)
    {
        Span<byte> nonce = stackalloc byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);
        Seal(key, nonce, plain, context, output, isSupported, sourceLocation);
    }

    /// <summary>Encrypts with a given nonce, which only the test of the format may choose.</summary>
    internal static void Seal(
        VelaCryptoKey key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plain, string context, Span<byte> output, bool isSupported, string sourceLocation)
    {
        using var aes = CreateAes(key, isSupported, sourceLocation);
        using var additional = new VelaUtf8Buffer(context, stackalloc byte[256], sourceLocation, [Version]);
        output[0] = Version;
        nonce.CopyTo(output[1..]);
        aes.Encrypt(nonce, plain, output[HeaderSize..^TagSize], output[^TagSize..], additional.Bytes);
    }

    internal static bool Open(
        VelaCryptoKey key, ReadOnlySpan<byte> input, string context, Span<byte> output, bool isSupported, string sourceLocation)
    {
        using var aes = CreateAes(key, isSupported, sourceLocation);
        using var additional = new VelaUtf8Buffer(context, stackalloc byte[256], sourceLocation, [Version]);
        if (input.Length < Overhead || input[0] != Version)
        {
            return false;
        }

        try
        {
            aes.Decrypt(input[1..HeaderSize], input[HeaderSize..^TagSize], input[^TagSize..], output, additional.Bytes);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }
    }

    private static AesGcm CreateAes(VelaCryptoKey key, bool isSupported, string sourceLocation) => isSupported
        ? new AesGcm(key.Bytes, TagSize)
        : throw new VelaIoException("This system has no AES-GCM, so this program cannot encrypt or decrypt here.", sourceLocation);
}
