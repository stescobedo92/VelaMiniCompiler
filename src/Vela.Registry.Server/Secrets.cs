using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Registry.Server;

/// <summary>Random tokens and their stored form. Only hashes reach the database.</summary>
internal static class Secrets
{
    public const string ApiKeyPrefix = "vela_";

    private const int TokenBytes = 32;

    /// <summary>Creates a URL-safe token with 256 random bits.</summary>
    public static string CreateToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>Returns whether <paramref name="text"/> has the length of a token, before it is hashed and looked up.</summary>
    public static bool IsToken(string? text) => text is { Length: 43 };

    /// <summary>
    /// Hashes a token for storage and lookup. A fast hash is right for 256 random bits, which nobody can enumerate; and
    /// since lookups compare digests, the time they take says nothing about the token.
    /// </summary>
    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}

/// <summary>RFC 6238 time-based codes (SHA-1, six digits, 30 seconds), the profile authenticator apps support.</summary>
internal static class OneTimeCodes
{
    public const int SecretBytes = 20;
    private const int StepSeconds = 30;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>
    /// Returns the time step that <paramref name="code"/> belongs to, or zero. Steps up to <paramref name="lastStep"/>
    /// were used before and are refused, so an observed code cannot be replayed.
    /// </summary>
    public static long Verify(ReadOnlySpan<byte> secret, string code, long lastStep, DateTimeOffset now)
    {
        var digits = code.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (digits.Length != 6 || digits.AsSpan().ContainsAnyExceptInRange('0', '9'))
        {
            return 0;
        }

        var current = now.ToUnixTimeSeconds() / StepSeconds;
        var expected = Encoding.ASCII.GetBytes(digits);
        long matched = 0;
        // One step of clock difference is accepted in each direction. Every candidate is always compared.
        for (var step = current - 1; step <= current + 1; step++)
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(secret, step)), expected) && step > lastStep)
            {
                matched = step;
            }
        }

        return matched;
    }

    public static string Compute(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
#pragma warning disable CA5350 // RFC 6238 authenticators use HMAC-SHA-1, which collisions in SHA-1 do not affect.
        HMACSHA1.HashData(secret, counter, hash);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0F;
        var value = (BinaryPrimitives.ReadUInt32BigEndian(hash[offset..]) & 0x7FFF_FFFF) % 1_000_000;
        return value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string EncodeBase32(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                text.Append(Alphabet[(buffer >> bits) & 31]);
            }

            buffer &= (1 << bits) - 1;
        }

        return bits == 0 ? text.ToString() : text.Append(Alphabet[(buffer << (5 - bits)) & 31]).ToString();
    }

    /// <summary>Creates a code such as <c>k7mqp-2xw4r</c> with 50 random bits.</summary>
    public static string CreateRecoveryCode()
    {
        var text = RandomNumberGenerator.GetString(Alphabet, 10).ToLowerInvariant();
        return $"{text[..5]}-{text[5..]}";
    }

    public static string NormalizeRecoveryCode(string code) =>
        code.Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
}

/// <summary>Counts failed passwords and codes per account, on top of the limit per address.</summary>
internal sealed class FailureThrottle(TimeProvider clock)
{
    private const int MaxFailures = 10;
    private const int MaxAccounts = 10_000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Failures, DateTimeOffset Until)> _accounts = new(StringComparer.Ordinal);

    public void EnsureAllowed(string account)
    {
        lock (_gate)
        {
            if (_accounts.TryGetValue(account, out var entry) && entry.Failures >= MaxFailures && entry.Until > clock.GetUtcNow())
            {
                throw new RegistryProblem(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many failed attempts. Try again in 15 minutes.");
            }
        }
    }

    public void Fail(string account)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_accounts.Count >= MaxAccounts)
            {
                foreach (var stale in _accounts.Where(entry => entry.Value.Until <= now).Select(static entry => entry.Key).ToArray())
                {
                    _accounts.Remove(stale);
                }

                if (_accounts.Count >= MaxAccounts)
                {
                    _accounts.Clear();
                }
            }

            _accounts[account] = _accounts.TryGetValue(account, out var entry) && entry.Until > now
                ? (entry.Failures + 1, entry.Until)
                : (1, now + Window);
        }
    }

    public void Succeed(string account)
    {
        lock (_gate)
        {
            _accounts.Remove(account);
        }
    }
}
