using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Vela.Http;

/// <summary>
/// The keys that check tokens. The first one also signs them. The program gives them as text, one <c>id:secret</c> on each
/// line, and the server reads them again while it runs, so a key can be replaced without a restart.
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
    private static readonly SearchValues<char> IdCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.");

    private readonly Func<string>? _read;
    private readonly Action<string> _report;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private volatile SymmetricSecurityKey[] _keys;
    private long _lastRead;
    private long _lastSuccess;
    private long? _lastReport;

    /// <summary>Uses one secret that never changes.</summary>
    public JwtKeys(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        (_keys, _report, _clock) = ([new SymmetricSecurityKey(Secret(secret))], static _ => { }, TimeProvider.System);
    }

    /// <summary>Reads the keys now, and again while the server runs.</summary>
    /// <exception cref="ArgumentException">The text has no valid keys.</exception>
    public JwtKeys(Func<string> read, Action<string> report, TimeProvider clock)
    {
        (_read, _report, _clock) = (read, report, clock);
        _keys = Parse(read() ?? "");
        _lastRead = _lastSuccess = clock.GetTimestamp();
    }

    /// <summary>Gets the key that signs new tokens.</summary>
    public SymmetricSecurityKey Signing => Current(Refresh) is [var first, ..] ? first
        : throw new InvalidOperationException("The server has no JWT keys, so it cannot give tokens.");

    /// <summary>Returns the keys that can have signed a token.</summary>
    /// <param name="id">The key that the token names. A token without a name is checked with all of them.</param>
    public SecurityKey[] Find(string? id)
    {
        var keys = Current(Refresh);
        if (_read is null || string.IsNullOrEmpty(id))
        {
            return keys;
        }

        // Another server can already sign with a key that this one has not read.
        return Match(keys, id) ?? Match(Current(Pause), id) ?? [];

        static SecurityKey[]? Match(SymmetricSecurityKey[] keys, string id)
        {
            foreach (var key in keys)
            {
                if (key.KeyId == id)
                {
                    return [key];
                }
            }

            return null;
        }
    }

    private SymmetricSecurityKey[] Current(TimeSpan age)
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
            _keys = [];
        }
        else if (text is not null)
        {
            _keys = Array.FindAll(_keys, key => Contains(text, key));
        }

        if (_lastReport is { } last && _clock.GetElapsedTime(last) < Reminder)
        {
            return;
        }

        // The message of the system can contain the secrets, so only its type is shown.
        _lastReport = _clock.GetTimestamp();
        _report($"The JWT keys were not read again. The server uses {_keys.Length} of the previous ones, for one hour at most: {(exception is KeyFormatException ? exception.Message : exception.GetType().Name)}");

        static bool Contains(string text, SymmetricSecurityKey key)
        {
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                var entry = line.Trim();
                var end = entry.IndexOf(':');
                if (end > 0 && entry[..end].SequenceEqual(key.KeyId)
                    && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(entry[(end + 1)..].Trim().ToString()), key.Key))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static SymmetricSecurityKey[] Parse(string text)
    {
        var keys = new List<SymmetricSecurityKey>();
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
                throw new KeyFormatException($"Line {number} of the JWT keys needs the form \"id:secret\", with an id of letters, digits, '-', '_' or '.'.");
            }

            if (keys.Exists(key => key.KeyId == id))
            {
                throw new KeyFormatException($"Line {number} of the JWT keys repeats an id.");
            }

            if (keys.Count == MaximumKeys)
            {
                throw new KeyFormatException($"A server accepts up to {MaximumKeys} JWT keys.");
            }

            var secret = Encoding.UTF8.GetBytes(entry[(end + 1)..].Trim().ToString());
            if (secret.Length < MinimumSecret)
            {
                throw new KeyFormatException($"Line {number} of the JWT keys needs a random secret of at least {MinimumSecret} bytes.");
            }

            keys.Add(new SymmetricSecurityKey(secret) { KeyId = id });
        }

        return keys.Count > 0 ? [.. keys] : throw new KeyFormatException("The JWT keys are empty. Write one \"id:secret\" on each line.");
    }

    private static byte[] Secret(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        return bytes.Length >= MinimumSecret ? bytes
            : throw new ArgumentException($"Use a random signing secret of at least {MinimumSecret} bytes.", nameof(secret));
    }

    private sealed class KeyFormatException(string message) : ArgumentException(message);
}
