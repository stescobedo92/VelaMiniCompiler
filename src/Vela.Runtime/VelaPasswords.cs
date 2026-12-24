using System.Globalization;
using System.Security.Cryptography;

namespace Vela.Runtime;

/// <summary>The answer of <see cref="VelaPasswords.Verify"/>.</summary>
/// <param name="Valid">Whether the password is the one of the stored text.</param>
/// <param name="NeedsRehash">Whether the password is valid and its stored text costs less than a new one.</param>
public readonly record struct VelaPasswordCheck(bool Valid, bool NeedsRehash)
{
    /// <inheritdoc />
    public override string ToString() => $"PasswordCheck(valid: {(Valid ? "true" : "false")}, needs_rehash: {(NeedsRehash ? "true" : "false")})";
}

/// <summary>
/// Stores passwords with PBKDF2-HMAC-SHA-256. The stored text is <c>$pbkdf2-sha256$i=600000$salt$hash</c>, the format of the
/// PHC strings: standard Base64 without padding, for a salt of 16 bytes and a hash of 32.
/// </summary>
public static class VelaPasswords
{
    /// <summary>The number of iterations that the OWASP Password Storage Cheat Sheet recommends for this function.</summary>
    internal const int Iterations = 600_000;

    /// <summary>A stored text can come from an attacker. A larger cost would keep the program busy for a long time.</summary>
    internal const int MaximumIterations = 10 * Iterations;

    private const string Prefix = "$pbkdf2-sha256$i=";
    private const int SaltSize = 16;
    private const int MaximumSaltSize = 64;
    private const int HashSize = 32;

    /// <summary>Gives the text to store for a password. Two calls give two different texts.</summary>
    public static string Hash(string password, string sourceLocation)
    {
        Span<byte> salt = stackalloc byte[SaltSize];
        RandomNumberGenerator.Fill(salt);
        return Hash(password, salt, Iterations, sourceLocation);
    }

    internal static string Hash(string password, ReadOnlySpan<byte> salt, int iterations, string sourceLocation)
    {
        Span<byte> hash = stackalloc byte[HashSize];
        using (var bytes = new VelaUtf8Buffer(password, stackalloc byte[256], sourceLocation))
        {
            Rfc2898DeriveBytes.Pbkdf2(bytes.Bytes, salt, hash, iterations, HashAlgorithmName.SHA256);
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}{iterations}${Convert.ToBase64String(salt).AsSpan().TrimEnd('=')}${Convert.ToBase64String(hash).AsSpan().TrimEnd('=')}");
    }

    /// <summary>Compares a password with a stored text. A text that this class did not write is not valid.</summary>
    public static VelaPasswordCheck Verify(string password, string stored, string sourceLocation)
    {
        Span<byte> salt = stackalloc byte[MaximumSaltSize];
        Span<byte> expected = stackalloc byte[HashSize];
        if (!TryRead(stored, salt, expected, out var saltSize, out var iterations))
        {
            return default;
        }

        Span<byte> actual = stackalloc byte[HashSize];
        using (var bytes = new VelaUtf8Buffer(password, stackalloc byte[256], sourceLocation))
        {
            Rfc2898DeriveBytes.Pbkdf2(bytes.Bytes, salt[..saltSize], actual, iterations, HashAlgorithmName.SHA256);
        }

        return CryptographicOperations.FixedTimeEquals(actual, expected) ? new(true, iterations < Iterations) : default;
    }

    private static bool TryRead(ReadOnlySpan<char> stored, Span<byte> salt, Span<byte> hash, out int saltSize, out int iterations)
    {
        saltSize = iterations = 0;
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        stored = stored[Prefix.Length..];
        var endOfCost = stored.IndexOf('$');
        var endOfSalt = stored.LastIndexOf('$');
        return endOfCost > 0 && endOfSalt > endOfCost
            && int.TryParse(stored[..endOfCost], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            && iterations is > 0 and <= MaximumIterations
            && TryDecode(stored[(endOfCost + 1)..endOfSalt], salt, out saltSize) && saltSize >= SaltSize
            && TryDecode(stored[(endOfSalt + 1)..], hash, out var hashSize) && hashSize == HashSize;
    }

    /// <summary>Reads Base64 without padding, which .NET does not accept.</summary>
    private static bool TryDecode(ReadOnlySpan<char> text, Span<byte> bytes, out int count)
    {
        Span<char> padded = stackalloc char[88];
        count = 0;
        if (text.Length > padded.Length - 2)
        {
            return false;
        }

        text.CopyTo(padded);
        var length = (text.Length + 3) / 4 * 4;
        padded[text.Length..length].Fill('=');
        return Convert.TryFromBase64Chars(padded[..length], bytes, out count);
    }
}
