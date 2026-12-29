using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Vela.Http;

/// <summary>
/// The keys that check tokens. The program gives them as text, one on each line, and the server reads them again while it
/// runs, so a key can be replaced without a restart. The lines are either all secrets, <c>id:secret</c>, and the first one
/// also signs tokens, or all public keys, <c>id:algorithm:key</c>, which can only check them.
/// </summary>
internal sealed class JwtKeys
{
    /// <summary>How long a removed key can still be accepted.</summary>
    internal static readonly TimeSpan Refresh = TimeSpan.FromMinutes(1);

    /// <summary>The shortest time between two reads, which a stranger can cause with an unknown key.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    /// <summary>How long the previous keys are used while the new ones cannot be read.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromHours(1);

    /// <summary>The time between two warnings about the same problem.</summary>
    internal static readonly TimeSpan Reminder = TimeSpan.FromMinutes(10);

    private const int MaximumKeys = 16;
    private const int MinimumSecret = 32;
    private const int MinimumRsaBits = 2048;
    private const int MaximumRsaBits = 4096;

    /// <summary>More than the bytes of the longest public key that is accepted.</summary>
    private const int MaximumPublicKey = 1024;

    /// <summary>A longer exponent makes each signature slower and not safer.</summary>
    private const int MaximumExponentBytes = 4;

    private static readonly SearchValues<char> IdCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.");

    private readonly Func<string>? _read;
    private readonly Action<string> _report;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private volatile KeySet _keys;
    private long _lastRead;
    private long _lastSuccess;
    private long? _lastReport;

    /// <summary>Uses one secret that never changes.</summary>
    public JwtKeys(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var key = Secret(secret);
        (_keys, _report, _clock) = (new([new("", key, new SymmetricSecurityKey(key))]), static _ => { }, TimeProvider.System);
    }

    /// <summary>Reads the keys now, and again while the server runs.</summary>
    /// <param name="read">Returns the text with the keys.</param>
    /// <param name="report">Receives the problems of a later read.</param>
    /// <param name="clock">Decides when to read again.</param>
    /// <param name="arePublic">Whether the lines are public keys instead of secrets.</param>
    /// <exception cref="ArgumentException">The text has no valid keys.</exception>
    public JwtKeys(Func<string> read, Action<string> report, TimeProvider clock, bool arePublic)
    {
        (_read, _report, _clock, ArePublic, _keys) = (read, report, clock, arePublic, new([]));
        _keys = Parse(read() ?? "");
        _lastRead = _lastSuccess = clock.GetTimestamp();
    }

    /// <summary>Gets whether the keys can only check tokens.</summary>
    public bool ArePublic { get; }

    /// <summary>Gets the key that signs new tokens, or null when the server has none.</summary>
    public SecurityKey? Signing => !ArePublic && Current(Refresh).All is [var first, ..] ? first : null;

    /// <summary>
    /// Says whether a key accepts the algorithm that a token names. Each kind of key has exactly one, so the token cannot
    /// choose another, such as an HMAC whose secret is the text of a public key. Another program can also mark a header as
    /// critical, which means that a server that does not know it must refuse the token. This one knows none.
    /// Tokens with HS256 keep the behaviour of earlier versions, which ignore that mark. An RSA signature has as many bytes
    /// as its key, also when the first ones are zero. Not every system checks that.
    /// </summary>
    public static bool Accepts(string algorithm, SecurityKey key, SecurityToken token) => key switch
    {
        SymmetricSecurityKey => algorithm == SecurityAlgorithms.HmacSha256,
        RsaSecurityKey => algorithm == SecurityAlgorithms.RsaSha256 && !HasCriticalHeader(token) && HasSignatureOf(key.KeySize, token),
        ECDsaSecurityKey => algorithm == SecurityAlgorithms.EcdsaSha256 && !HasCriticalHeader(token),
        _ => false
    };

    private static bool HasCriticalHeader(SecurityToken token) => token is not JsonWebToken jwt || jwt.TryGetHeaderValue<object>("crit", out _);

    private static bool HasSignatureOf(int bits, SecurityToken token) =>
        token is JsonWebToken jwt && Base64Url.IsValid(jwt.EncodedSignature, out var length) && length == (bits + 7) / 8;

    /// <summary>Returns the keys that can have signed a token.</summary>
    /// <param name="id">The key that the token names. A token without a name is checked with all of them.</param>
    public SecurityKey[] Find(string? id)
    {
        var keys = Current(Refresh);
        if (_read is null || string.IsNullOrEmpty(id))
        {
            return keys.All;
        }

        // Another server can already sign with a key that this one has not read.
        return Match(keys, id) ?? Match(Current(Pause), id) ?? [];

        static SecurityKey[]? Match(KeySet keys, string id)
        {
            foreach (var entry in keys.Entries)
            {
                if (entry.Id == id)
                {
                    return [entry.Key];
                }
            }

            return null;
        }
    }

    private KeySet Current(TimeSpan age)
    {
        if (_read is null || _clock.GetElapsedTime(Volatile.Read(ref _lastRead)) < age)
        {
            return _keys;
        }

        // The requests that arrive during a read wait for it. Otherwise they could accept a removed key or refuse a new one.
        lock (_gate)
        {
            if (_clock.GetElapsedTime(_lastRead) < age)
            {
                return _keys;
            }

            string? text = null;
            try
            {
                text = _read() ?? "";
                _keys = Parse(text);
                _lastSuccess = _clock.GetTimestamp();
                _lastReport = null;
            }
            catch (Exception exception)
            {
                Keep(text, exception);
            }

            Volatile.Write(ref _lastRead, _clock.GetTimestamp());
            return _keys;
        }
    }

    /// <summary>
    /// Chooses the previous keys that stay in use after a failed read, so a short failure does not sign out the users. A key
    /// that somebody removed or changed always stops working, also when another line of the text has a mistake.
    /// </summary>
    private void Keep(string? text, Exception exception)
    {
        if (_clock.GetElapsedTime(_lastSuccess) >= Grace)
        {
            _keys = new([]);
        }
        else if (text is not null)
        {
            _keys = new(Array.FindAll(_keys.Entries, key => Contains(text, key)));
        }

        if (_lastReport is { } last && _clock.GetElapsedTime(last) < Reminder)
        {
            return;
        }

        // The message of the system can contain the secrets, so only its type is shown.
        _lastReport = _clock.GetTimestamp();
        _report($"The JWT keys were not read again. The server uses {_keys.Entries.Length} of the previous ones, for one hour at most: {(exception is KeyFormatException ? exception.Message : exception.GetType().Name)}");

        static bool Contains(string text, Entry key)
        {
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                var entry = line.Trim();
                var end = entry.IndexOf(':');
                if (end > 0 && key.IsWrittenAs(entry[..end], Encoding.UTF8.GetBytes(entry[(end + 1)..].Trim().ToString())))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private KeySet Parse(string text)
    {
        var form = ArePublic ? "id:algorithm:key" : "id:secret";
        var keys = new List<Entry>();
        var number = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            number++;
            var entry = line.Trim();
            if (entry.IsEmpty)
            {
                continue;
            }

            // The messages say the line, and never what it contains.
            var end = entry.IndexOf(':');
            var id = end is > 0 and <= 64 ? entry[..end].ToString() : "";
            if (id.Length == 0 || id.AsSpan().ContainsAnyExcept(IdCharacters))
            {
                throw new KeyFormatException($"Line {number} of the JWT keys needs the form \"{form}\", with an id of letters, digits, '-', '_' or '.'.");
            }

            if (keys.Exists(key => key.Id == id))
            {
                throw new KeyFormatException($"Line {number} of the JWT keys repeats an id.");
            }

            if (keys.Count == MaximumKeys)
            {
                throw new KeyFormatException($"A server accepts up to {MaximumKeys} JWT keys.");
            }

            // An unchanged key stays the same object, so a read does not create it again.
            var value = entry[(end + 1)..].Trim();
            var written = Encoding.UTF8.GetBytes(value.ToString());
            keys.Add(Array.Find(_keys.Entries, key => key.IsWrittenAs(id, written))
                ?? new(id, written, ArePublic ? ReadPublicKey(value, id, number) : ReadSecret(value, written, id, number)));
        }

        return keys.Count > 0 ? new([.. keys]) : throw new KeyFormatException($"The JWT keys are empty. Write one \"{form}\" on each line.");
    }

    private static SymmetricSecurityKey ReadSecret(ReadOnlySpan<char> value, byte[] secret, string id, int number)
    {
        if (IsPublicKey(value))
        {
            throw new KeyFormatException($"Line {number} of the JWT keys is a public key, which cannot be a secret. Use http.use_jwt_public_keys.");
        }

        return secret.Length >= MinimumSecret ? new SymmetricSecurityKey(secret) { KeyId = id }
            : throw new KeyFormatException($"Line {number} of the JWT keys needs a random secret of at least {MinimumSecret} bytes.");
    }

    private static AsymmetricSecurityKey ReadPublicKey(ReadOnlySpan<char> value, string id, int number)
    {
        var end = value.IndexOf(':');
        var algorithm = end < 0 ? "" : value[..end].TrimEnd();
        if (algorithm is not ("RS256" or "ES256"))
        {
            throw new KeyFormatException($"Line {number} of the JWT keys needs the algorithm RS256 or ES256 between the id and the public key.");
        }

        Span<byte> buffer = stackalloc byte[MaximumPublicKey];
        if (Convert.TryFromBase64Chars(value[(end + 1)..], buffer, out var length))
        {
            try
            {
                AsymmetricSecurityKey? key = algorithm is "RS256" ? Rsa(buffer[..length]) : Ecdsa(buffer[..length]);
                if (key is not null)
                {
                    key.KeyId = id;
                    return key;
                }
            }
            catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
            {
                // The text is another kind of key, or not a key. The message below says what the line needs.
            }
        }

        throw new KeyFormatException(algorithm is "RS256"
            ? $"Line {number} of the JWT keys needs an RSA public key of {MinimumRsaBits} to {MaximumRsaBits} bits with a short exponent, such as 65537, in Base64 and without the lines BEGIN and END."
            : $"Line {number} of the JWT keys needs a public key of the curve P-256, in Base64 and without the lines BEGIN and END.");
    }

    private static RsaSecurityKey? Rsa(ReadOnlySpan<byte> source)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(source, out var read);
        var key = rsa.ExportParameters(false);
        return read == source.Length && rsa.KeySize is >= MinimumRsaBits and <= MaximumRsaBits && key.Exponent!.Length <= MaximumExponentBytes
            ? new RsaSecurityKey(key) : null;
    }

    /// <summary>Reads a key of the curve P-256. The security key uses the object after this method, so only a refused one is closed.</summary>
    private static ECDsaSecurityKey? Ecdsa(ReadOnlySpan<byte> source)
    {
        var ecdsa = ECDsa.Create();
        var isAccepted = false;
        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(source, out var read);
            var curve = ecdsa.ExportParameters(false).Curve;
            isAccepted = read == source.Length && curve.IsNamed && curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value;
            return isAccepted ? new ECDsaSecurityKey(ecdsa) : null;
        }
        finally
        {
            if (!isAccepted)
            {
                ecdsa.Dispose();
            }
        }
    }

    /// <summary>
    /// Says whether a secret is the text of a public key: a PEM, or Base64 that can follow an id and an algorithm. Everybody can
    /// know it, so as a secret it would let anybody sign tokens.
    /// </summary>
    private static bool IsPublicKey(ReadOnlySpan<char> secret)
    {
        if (secret.Contains("-----BEGIN ", StringComparison.Ordinal))
        {
            return secret.Contains("PUBLIC KEY-----", StringComparison.Ordinal) || secret.Contains("CERTIFICATE-----", StringComparison.Ordinal);
        }

        var text = secret[(secret.LastIndexOf(':') + 1)..];
        var bytes = new byte[text.Length];
        const byte Sequence = 0x30;
        if (!Convert.TryFromBase64Chars(text, bytes, out var length) || length == 0 || bytes[0] != Sequence)
        {
            return false;
        }

        try
        {
            PublicKey.CreateFromSubjectPublicKeyInfo(bytes.AsSpan(0, length), out _);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] Secret(string secret)
    {
        if (IsPublicKey(secret))
        {
            throw new ArgumentException("The signing secret is a public key, so anybody could sign tokens. Use http.use_jwt_public_keys.", nameof(secret));
        }

        var bytes = Encoding.UTF8.GetBytes(secret);
        return bytes.Length >= MinimumSecret ? bytes
            : throw new ArgumentException($"Use a random signing secret of at least {MinimumSecret} bytes.", nameof(secret));
    }

    /// <summary>One line of the text.</summary>
    /// <param name="Id">The name of the key.</param>
    /// <param name="Written">What the line has after the name, which says whether a later text still has this key.</param>
    /// <param name="Key">The key that the library uses.</param>
    private sealed record Entry(string Id, byte[] Written, SecurityKey Key)
    {
        public bool IsWrittenAs(ReadOnlySpan<char> id, byte[] written) =>
            id.SequenceEqual(Id) && CryptographicOperations.FixedTimeEquals(written, Written);
    }

    /// <summary>The keys of one read, which never change.</summary>
    private sealed class KeySet(Entry[] entries)
    {
        public Entry[] Entries { get; } = entries;

        public SecurityKey[] All { get; } = Array.ConvertAll(entries, static entry => entry.Key);
    }

    private sealed class KeyFormatException(string message) : ArgumentException(message);
}
