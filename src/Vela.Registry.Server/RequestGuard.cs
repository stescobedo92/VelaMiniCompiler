using System.IO.Enumeration;
using Microsoft.Data.Sqlite;

namespace Vela.Registry.Server;

/// <summary>What an API key may do.</summary>
internal sealed record ApiKeyGrant(IReadOnlyList<string> Scopes, string Pattern)
{
    public const string PushNew = "push-new";
    public const string PushVersion = "push-version";
    public const string Unlist = "unlist";

    public static readonly IReadOnlyList<string> AllScopes = [PushNew, PushVersion, Unlist];

    public bool Allows(string scope, string package) =>
        Scopes.Contains(scope, StringComparer.Ordinal) && FileSystemName.MatchesSimpleExpression(Pattern, package);
}

/// <summary>The authenticated user of one request.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Handle">The user's handle.</param>
/// <param name="IsAdmin">Whether the user administers the registry.</param>
/// <param name="Key">The limits of the API key used, or <see langword="null"/> for a browser session.</param>
internal sealed record Caller(long UserId, string Handle, bool IsAdmin, ApiKeyGrant? Key)
{
    /// <summary>Gets the stored hash of the current session.</summary>
    public byte[]? Session { get; init; }

    /// <summary>Gets the stored hash of the API key used.</summary>
    public byte[]? KeyHash { get; init; }

    /// <summary>Gets the public identifier of the API key used.</summary>
    public string? KeyId { get; init; }

    /// <summary>Gets when the current session last proved that it knows the password.</summary>
    public DateTimeOffset ConfirmedAt { get; init; }

    /// <summary>
    /// Refuses a session or key that ended after the request began. An upload can take minutes, and what an operator does
    /// against a break-in must also stop the one in progress.
    /// </summary>
    public void EnsureStillValid(RegistrySession session)
    {
        if ((KeyHash is not null && !session.Exists("SELECT 1 FROM api_keys WHERE hash = $hash", ("$hash", KeyHash)))
            || (Session is not null && !session.Exists("SELECT 1 FROM sessions WHERE hash = $hash", ("$hash", Session))))
        {
            throw RegistryProblem.Unauthenticated("The session or API key ended while the request was in progress.");
        }
    }

    public void EnsureScope(string scope, string package)
    {
        if (Key is not null && !Key.Allows(scope, package))
        {
            throw RegistryProblem.Forbidden("scope", $"This API key does not allow '{scope}' for '{package}'.");
        }
    }
}

/// <summary>Authenticates requests and applies the cross-site request rules to every cookie-authenticated write.</summary>
internal sealed class RequestGuard(RegistryDatabase database, RegistrySettings settings, TimeProvider clock)
{
    public const string ApiKeyHeader = "X-Vela-ApiKey";
    public const string BrowserHeader = "X-Vela-Request";

    /// <summary>How many sessions an account can have. One more sign-in ends the oldest.</summary>
    public const int MaxSessions = 50;

    /// <summary>How long a session lasts after its last use.</summary>
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(14);

    /// <summary>How long a session lasts after the sign-in, however much it is used.</summary>
    private static readonly TimeSpan MaxSessionAge = TimeSpan.FromDays(30);

    /// <summary>Gets the cookie name. The <c>__Host-</c> prefix makes browsers require Secure, Path=/ and no Domain.</summary>
    private string CookieName { get; } = settings.RequireHttps ? "__Host-vela-session" : "vela-session";

    /// <summary>Requires a browser session and, for unsafe methods, proof that the site itself sent the request.</summary>
    public async Task<Caller> RequireSessionAsync(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            EnsureBrowserWrite(context);
        }

        EnsureSecure(context);
        if (!context.Request.Cookies.TryGetValue(CookieName, out var token) || !Secrets.IsToken(token))
        {
            throw RegistryProblem.Unauthenticated();
        }

        var now = clock.GetUtcNow();
        var hash = Secrets.Hash(token);
        var found = database.Read(session => session.First(
            """
            SELECT u.id, u.handle, u.is_admin, s.expires_at, s.confirmed_at, s.created_at FROM sessions s JOIN users u ON u.id = s.user_id
            WHERE s.hash = $hash AND s.expires_at > $now AND u.disabled_at IS NULL
            """,
            static row => (Id: row.GetInt64(0), Handle: row.GetString(1), Admin: row.GetBoolean(2), Expires: row.Time(3), Confirmed: row.Time(4),
                Created: row.Time(5)),
            ("$hash", hash), ("$now", now)));
        if (found.Handle is null)
        {
            throw RegistryProblem.Unauthenticated();
        }

        // The session slides forward with at most one write a day, and one more when it reaches its maximum age.
        var (expires, last) = (now + SessionLifetime, found.Created + MaxSessionAge);
        expires = expires < last ? expires : last;
        if (expires - found.Expires > TimeSpan.FromDays(1) || (expires == last && found.Expires < last))
        {
            var renewed = await database.WriteAsync(
                session => session.Execute("UPDATE sessions SET expires_at = $expires WHERE hash = $hash", ("$expires", expires), ("$hash", hash)),
                context.RequestAborted).ConfigureAwait(false);
            if (renewed == 0)
            {
                // It ended after the read above.
                throw RegistryProblem.Unauthenticated();
            }

            WriteCookie(context, token);
        }

        return Identify(context, new Caller(found.Id, found.Handle, found.Admin, null) { Session = hash, ConfirmedAt = found.Confirmed });
    }

    public async Task<Caller> RequireAdminAsync(HttpContext context)
    {
        var caller = await RequireSessionAsync(context).ConfigureAwait(false);
        return caller.IsAdmin ? caller : throw RegistryProblem.Forbidden("forbidden", "Only registry administrators can do this.");
    }

    /// <summary>
    /// Requires an API key or a browser session. A request with the key header needs no cross-site proof: another site
    /// cannot send that header, because this API allows no cross-origin requests.
    /// </summary>
    public async Task<Caller> RequireKeyOrSessionAsync(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue(ApiKeyHeader, out var values))
        {
            return await RequireSessionAsync(context).ConfigureAwait(false);
        }

        EnsureSecure(context);
        if (values.Count != 1 || values[0] is not { } key
            || !key.StartsWith(Secrets.ApiKeyPrefix, StringComparison.Ordinal) || !Secrets.IsToken(key[Secrets.ApiKeyPrefix.Length..]))
        {
            throw InvalidKey();
        }

        var now = clock.GetUtcNow();
        var hash = Secrets.Hash(key);
        var found = database.Read(session => session.First(
            """
            SELECT u.id, u.handle, u.is_admin, k.scopes, k.pattern, k.last_used_at, k.id FROM api_keys k JOIN users u ON u.id = k.user_id
            WHERE k.hash = $hash AND k.expires_at > $now AND u.disabled_at IS NULL
            """,
            static row => (Caller: new Caller(row.GetInt64(0), row.GetString(1), row.GetBoolean(2), new ApiKeyGrant(row.Items(3), row.GetString(4))) { KeyId = row.GetString(6) },
                LastUsed: row.OptionalTime(5)),
            ("$hash", hash), ("$now", now)));
        if (found.Caller is null)
        {
            throw InvalidKey();
        }

        if (found.LastUsed is not { } lastUsed || now - lastUsed > TimeSpan.FromMinutes(5))
        {
            await database.WriteAsync(
                session => session.Execute("UPDATE api_keys SET last_used_at = $now WHERE hash = $hash", ("$now", now), ("$hash", hash)),
                context.RequestAborted).ConfigureAwait(false);
        }

        return Identify(context, found.Caller with { KeyHash = hash });
    }

    /// <summary>Requires the site's own origin and the header that only its code sends (sign-in has no session to check yet).</summary>
    public void EnsureBrowserWrite(HttpContext context)
    {
        var headers = context.Request.Headers;
        if (headers.Origin.Count != 1 || headers.Origin[0] is not { } origin || !settings.AllowedOrigins.Contains(origin)
            || headers[BrowserHeader] is not ["1"])
        {
            throw RegistryProblem.Forbidden("csrf_rejected", $"Send this request from the registry site, with the header '{BrowserHeader}: 1'.");
        }

        EnsureSecure(context);
    }

    /// <summary>
    /// Creates a session row and its cookie, unless the credentials changed after <paramref name="account"/> proved them. The
    /// session that the request already had ends, because its cookie is replaced and signing out would no longer end it.
    /// </summary>
    /// <returns>The identifier and the account of each session that ended.</returns>
    public async Task<List<(string Id, string Handle)>> SignInAsync(HttpContext context, ProvenAccount account)
    {
        const string Returning = $"RETURNING {AccountService.SessionId}, (SELECT handle FROM users WHERE id = user_id)";
        var token = Secrets.CreateToken();
        var previous = SessionHash(context);
        var now = clock.GetUtcNow();
        var ended = await database.WriteAsync(session =>
        {
            var closed = previous is null ? [] : session.All($"DELETE FROM sessions WHERE hash = $hash {Returning}", Session, ("$hash", previous));
            closed.AddRange(session.All(
                $"DELETE FROM sessions WHERE hash IN (SELECT hash FROM sessions WHERE user_id = $user ORDER BY created_at DESC LIMIT -1 OFFSET $kept) {Returning}",
                Session,
                ("$user", account.Id), ("$kept", MaxSessions - 1)));
            if (session.Execute(
                """
                INSERT INTO sessions(hash, user_id, created_at, confirmed_at, expires_at)
                SELECT $hash, id, $now, $now, $expires FROM users WHERE id = $user AND credentials_version = $version AND disabled_at IS NULL
                """,
                ("$hash", Secrets.Hash(token)), ("$user", account.Id), ("$version", account.CredentialsVersion), ("$now", now),
                ("$expires", now + SessionLifetime)) == 0)
            {
                var problem = RegistryProblem.WrongSignIn();
                problem.Account = account.Handle;
                throw problem;
            }

            return closed;
        }, context.RequestAborted).ConfigureAwait(false);
        WriteCookie(context, token);
        return ended;

        static (string Id, string Handle) Session(SqliteDataReader row) => (row.GetString(0), row.GetString(1));
    }

    /// <summary>Ends the session of the request, if it has one.</summary>
    /// <returns>The account that signed out, or <see langword="null"/>.</returns>
    public async Task<string?> SignOutAsync(HttpContext context)
    {
        EnsureBrowserWrite(context);
        string? account = null;
        if (SessionHash(context) is { } hash)
        {
            account = await database.WriteAsync(
                session =>
                {
                    var handle = session.First(
                        "SELECT u.handle FROM sessions s JOIN users u ON u.id = s.user_id WHERE s.hash = $hash", static row => row.GetString(0), ("$hash", hash));
                    session.Execute("DELETE FROM sessions WHERE hash = $hash", ("$hash", hash));
                    return handle;
                },
                context.RequestAborted).ConfigureAwait(false);
        }

        context.Response.Cookies.Delete(CookieName, CookieOptions());
        return account;
    }

    /// <summary>Sends the token of a session that was just created or got a new one, if there is one.</summary>
    public void WriteCookie(HttpContext context, string? token)
    {
        if (token is null)
        {
            return;
        }

        var options = CookieOptions();
        options.MaxAge = SessionLifetime;
        // The same request can renew the session and then replace its token. Only the last one counts.
        context.Response.Headers.SetCookie = default;
        context.Response.Cookies.Append(CookieName, token, options);
    }

    /// <summary>Gets the stored form of the session token in the request, which may have ended.</summary>
    private byte[]? SessionHash(HttpContext context) =>
        context.Request.Cookies.TryGetValue(CookieName, out var token) && Secrets.IsToken(token) ? Secrets.Hash(token) : null;

    /// <summary>Lets the security log name the caller of the request.</summary>
    private static Caller Identify(HttpContext context, Caller caller)
    {
        context.Features.Set(caller);
        return caller;
    }

    private void EnsureSecure(HttpContext context)
    {
        if (settings.RequireHttps && !context.Request.IsHttps)
        {
            throw RegistryProblem.Forbidden(
                "https_required", "Credentials are accepted only over HTTPS. Behind a proxy, check Registry__TrustedProxies and X-Forwarded-Proto.");
        }
    }

    private CookieOptions CookieOptions() =>
        new() { HttpOnly = true, Secure = settings.RequireHttps, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true };

    private static RegistryProblem InvalidKey() => RegistryProblem.Unauthenticated("The API key is not valid or has expired.");
}
