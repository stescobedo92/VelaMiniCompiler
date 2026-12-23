using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>One kind of guess that is counted, and how many wrong ones it allows before it has to wait.</summary>
internal readonly record struct FailureCounter(string Key, int Limit)
{
    private const int Strict = 10;

    // Ten times what one person gets wrong, and still far too few to search for a password from many networks.
    private const int FromAllNetworks = 100;

    /// <summary>
    /// The password of a sign-in from one network. The key is the text that was typed, never the account that it belongs to:
    /// a handle and an email that block each other would reveal that they are the same person, and an unknown one that never
    /// blocks would reveal that it is unknown.
    /// </summary>
    public static FailureCounter SignIn(string login, ulong network) =>
        new(string.Create(CultureInfo.InvariantCulture, $"n{network:x} {login}"), Strict);

    /// <summary>The same password from every network. Somebody who only wants to lock an account needs ten networks for it.</summary>
    public static FailureCounter SignInAnywhere(string login) => new("a " + login, FromAllNetworks);

    /// <summary>The password typed by somebody who is signed in; a stranger cannot reach it.</summary>
    public static FailureCounter Password(long account) => new(string.Create(CultureInfo.InvariantCulture, $"p{account}"), Strict);

    /// <summary>A two-factor code. Only somebody who knows the password reaches it, and six digits need the strict limit.</summary>
    public static FailureCounter Code(long account) => new(string.Create(CultureInfo.InvariantCulture, $"c{account}"), Strict);
}

/// <summary>Counts failed passwords and codes, on top of the limit of requests per client.</summary>
internal sealed class FailureThrottle(TimeProvider clock)
{
    internal const int MaxEntries = 20_000;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Failures, DateTimeOffset Until)> _entries = new(StringComparer.Ordinal);

    public void EnsureAllowed(FailureCounter counter)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(counter.Key, out var entry) && entry.Failures >= counter.Limit && entry.Until > now)
            {
                var wait = entry.Until - now;
                throw new RegistryProblem(
                    StatusCodes.Status429TooManyRequests, "rate_limited",
                    string.Create(CultureInfo.InvariantCulture, $"Too many failed attempts. Try again in {Math.Ceiling(wait.TotalMinutes)} minutes."))
                {
                    RetryAfter = wait
                };
            }
        }
    }

    public void Fail(FailureCounter counter)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(counter.Key, out var entry) && entry.Until > now)
            {
                _entries[counter.Key] = (entry.Failures + 1, entry.Until);
                return;
            }

            if (_entries.Count >= MaxEntries)
            {
                MakeRoom(now);
            }

            _entries[counter.Key] = (1, now + Window);
        }
    }

    public void Succeed(FailureCounter counter)
    {
        lock (_gate)
        {
            _entries.Remove(counter.Key);
        }
    }

    /// <summary>
    /// Forgets expired entries and, if that is not enough, the ones with the fewest failures: inventing names to fill the
    /// table must not reset the counter of the account under attack.
    /// </summary>
    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (entry.Until <= now)
            {
                _entries.Remove(key);
            }
        }

        if (_entries.Count >= MaxEntries)
        {
            foreach (var (key, _) in _entries.OrderBy(static item => item.Value.Failures).Take(MaxEntries / 2).ToArray())
            {
                _entries.Remove(key);
            }
        }
    }
}
