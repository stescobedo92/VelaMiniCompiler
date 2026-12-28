using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Vela.Registry.Server;

/// <summary>An account that proved its password and, if it has one, its second factor.</summary>
/// <param name="Id">The account.</param>
/// <param name="Handle">The account's handle.</param>
/// <param name="CredentialsVersion">The version of what it proved. Once it changes, the proof is worth nothing.</param>
internal readonly record struct ProvenAccount(long Id, string Handle, long CredentialsVersion);

/// <summary>Accounts, passwords, two-factor authentication and API keys.</summary>
internal sealed class AccountService(
    RegistryDatabase database, RegistrySettings settings, IDataProtectionProvider protection, FailureThrottle throttle, TimeProvider clock)
{
    public const int MinPasswordLength = 10;
    private const int MaxPasswordLength = 256;
    private const int MinDistinctCharacters = 5;

    // Two letters are in many words that have nothing to do with the account.
    private const int MinKnownWordLength = 3;
    private const int MaxEmailLength = 254;
    private const int MaxApiKeys = 50;
    private const int RecoveryCodeCount = 10;

    // A code with spaces around each hyphen fits.
    private const int MaxCodeLength = 64;

    /// <summary>How long a session may create API keys after its password was typed.</summary>
    private static readonly TimeSpan RecentSignIn = TimeSpan.FromMinutes(10);

    // Names a session with the first 64 bits of its hash, which say nothing about the token.
    internal const string SessionId = "lower(hex(substr(hash, 1, 8)))";

    private static readonly string[] ReservedHandles = ["admin", "administrator", "api", "registry", "root", "security", "support", "system", "vela"];
    private static readonly object HasherUser = new();

    // PBKDF2-HMAC-SHA-512 with the work factor OWASP recommends; older hashes are upgraded at the next sign-in.
    private static readonly PasswordHasher<object> Hasher =
        new(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));

    // Checked for unknown accounts, so that the answer takes as long as for a wrong password.
    private static readonly Lazy<string> AbsentPasswordHash = new(static () => Hasher.HashPassword(HasherUser, Secrets.CreateToken()));

    private readonly IPersistedDataProtector _totpProtector = (IPersistedDataProtector)protection.CreateProtector("Vela.Registry.Totp.v1");

    private sealed record Account(long Id, string Handle, string PasswordHash, string? TotpSecret, bool TotpEnabled, long LastStep, bool Disabled, long CredentialsVersion);

    public async Task<ProvenAccount> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        if (!settings.RegistrationOpen)
        {
            throw RegistryProblem.Forbidden("registration_closed", "This registry does not accept new accounts.");
        }

        var id = await CreateAsync(request.Handle, request.Email, request.Password, isAdmin: false, cancellationToken).ConfigureAwait(false);
        return new ProvenAccount(id, NormalizeHandle(request.Handle), CredentialsVersion: 0);
    }

    public async Task<long> CreateAsync(string? handleText, string? emailText, string? password, bool isAdmin, CancellationToken cancellationToken)
    {
        var handle = NormalizeHandle(handleText);
        if (!IsHandle(handle) || (!isAdmin && ReservedHandles.Contains(handle, StringComparer.Ordinal)))
        {
            throw RegistryProblem.Invalid(
                "A handle has 2 to 39 lower-case letters, digits or single hyphens, starts with a letter and does not end with a hyphen.", "handle", "invalid_handle");
        }

        var email = (emailText ?? string.Empty).Trim().ToLowerInvariant();
        if (email.Length > MaxEmailLength || !MailAddress.TryCreate(email, out var address) || address.Address != email || !address.Host.Contains('.', StringComparison.Ordinal))
        {
            throw RegistryProblem.Invalid("The email address is not valid.", "email", "invalid_email");
        }

        EnsurePassword(password, "password", handle, email);
        var hash = Hasher.HashPassword(HasherUser, password!);
        return await database.WriteAsync(session =>
        {
            if (session.Exists("SELECT 1 FROM users WHERE handle = $handle", ("$handle", handle)))
            {
                throw RegistryProblem.Conflict("handle_taken", "That handle is already in use.", "handle");
            }

            if (session.Exists("SELECT 1 FROM users WHERE email = $email", ("$email", email)))
            {
                throw RegistryProblem.Conflict("account_unavailable", "The account could not be created with these details.");
            }

            var now = clock.GetUtcNow();
            if (isAdmin)
            {
                PackageRemover.Record(session, now, "create-admin", handle, string.Empty);
            }

            return session.Insert(
                "INSERT INTO users(handle, email, password_hash, is_admin, created_at) VALUES($handle, $email, $hash, $admin, $now)",
                ("$handle", handle), ("$email", email), ("$hash", hash), ("$admin", isAdmin), ("$now", now));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks a sign-in. Unknown accounts and wrong passwords are indistinguishable.</summary>
    public async Task<ProvenAccount> SignInAsync(LoginRequest request, ulong network, CancellationToken cancellationToken)
    {
        var login = (request.Login ?? string.Empty).Trim().ToLowerInvariant();
        login = login.Length > MaxEmailLength ? login[..MaxEmailLength] : login;
        var account = login.Length == 0 ? null : Find("handle = $value OR email = $value", login);
        var counter = FailureCounter.SignIn(login, network);
        try
        {
            await VerifyPasswordAsync(account, request.Password, null, counter, FailureCounter.SignInAnywhere(login), cancellationToken).ConfigureAwait(false);
            if (account!.TotpEnabled)
            {
                if (string.IsNullOrWhiteSpace(request.Code))
                {
                    throw new RegistryProblem(StatusCodes.Status401Unauthorized, "two_factor_required", "Enter the code of your authenticator app.", "code");
                }

                await VerifyCodeAsync(account, request.Code, StatusCodes.Status401Unauthorized, cancellationToken).ConfigureAwait(false);
            }

            throttle.Succeed(counter);
            return account.Disabled
                ? throw RegistryProblem.Forbidden("account_disabled", "The operator of this registry disabled this account.")
                : new ProvenAccount(account.Id, account.Handle, account.CredentialsVersion);
        }
        catch (RegistryProblem problem) when (account is not null)
        {
            problem.Account = account.Handle;
            throw;
        }
    }

    public MeResponse Me(long userId) => database.Read(session => session.First(
        "SELECT handle, display_name, email, bio, website, is_admin, totp_enabled FROM users WHERE id = $id",
        static row => new MeResponse(row.GetString(0), row.Text(1), row.GetString(2), row.Text(3), row.Text(4), row.GetBoolean(5), row.GetBoolean(6)),
        ("$id", userId))) ?? throw RegistryProblem.Unauthenticated();

    public async Task UpdateProfileAsync(Caller caller, ProfileRequest request, CancellationToken cancellationToken)
    {
        var website = Trim(request.Website, 300, "website");
        if (website is not null && (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)))
        {
            throw RegistryProblem.Invalid("The website must be an http or https address.", "website");
        }

        var displayName = Trim(request.DisplayName, 100, "displayName");
        var bio = Trim(request.Bio, 1000, "bio");
        await database.WriteAsync(
            session =>
            {
                caller.EnsureStillValid(session);
                session.Execute(
                    "UPDATE users SET display_name = $name, bio = $bio, website = $website WHERE id = $id",
                    ("$name", displayName), ("$bio", bio), ("$website", website), ("$id", caller.UserId));
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the password, ends every other session of the account and, unless refused, deletes its API keys.</summary>
    /// <returns>The new token of the caller's session.</returns>
    public async Task<string> ChangePasswordAsync(Caller caller, PasswordRequest request, CancellationToken cancellationToken)
    {
        var account = Find("id = $value", caller.UserId)!;
        await VerifyPasswordAsync(account, request.CurrentPassword, "currentPassword", FailureCounter.Password(account.Id), null, cancellationToken)
            .ConfigureAwait(false);
        EnsurePassword(request.NewPassword, "newPassword", account.Handle, Me(account.Id).Email);
        var hash = Hasher.HashPassword(HasherUser, request.NewPassword!);
        return await database.WriteAsync(session =>
        {
            var token = ReplaceSessions(session, caller, confirmed: true);
            session.Execute("UPDATE users SET password_hash = $hash WHERE id = $id", ("$hash", hash), ("$id", account.Id));
            if (request.RevokeApiKeys is not false)
            {
                session.Execute("DELETE FROM api_keys WHERE user_id = $id", ("$id", account.Id));
            }

            return token;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets a password without the current one; for the administration command. It is what ends a break-in, so nothing that
    /// was signed in or could publish before is left, and what is in progress is refused when it ends.
    /// </summary>
    public async Task ResetPasswordAsync(string handle, string? password, bool disableTwoFactor, CancellationToken cancellationToken)
    {
        var account = Find("handle = $value", NormalizeHandle(handle))
            ?? throw RegistryProblem.NotFound($"There is no account '{handle}'.");
        EnsurePassword(password, "password", account.Handle, Me(account.Id).Email);
        var hash = Hasher.HashPassword(HasherUser, password!);
        await database.WriteAsync(session =>
        {
            session.Execute(
                "UPDATE users SET password_hash = $hash, credentials_version = credentials_version + 1 WHERE id = $id", ("$hash", hash), ("$id", account.Id));
            session.Execute("DELETE FROM sessions WHERE user_id = $id", ("$id", account.Id));
            session.Execute("DELETE FROM api_keys WHERE user_id = $id", ("$id", account.Id));
            if (disableTwoFactor)
            {
                RemoveTwoFactor(session, account.Id);
            }

            PackageRemover.Record(
                session, clock.GetUtcNow(), "reset-password", account.Handle, disableTwoFactor ? "two-factor authentication was removed" : string.Empty);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates a new secret. Two-factor authentication starts only once a code proves that the app has it.</summary>
    public async Task<TwoFactorSetup> SetupTwoFactorAsync(Caller caller, CancellationToken cancellationToken)
    {
        var secret = RandomNumberGenerator.GetBytes(OneTimeCodes.SecretBytes);
        var stored = Convert.ToBase64String(_totpProtector.Protect(secret));
        await database.WriteAsync(session =>
        {
            caller.EnsureStillValid(session);
            if (session.Execute(
                "UPDATE users SET totp_secret = $secret, totp_last_step = 0 WHERE id = $id AND totp_enabled = 0", ("$secret", stored), ("$id", caller.UserId)) == 0)
            {
                throw RegistryProblem.Conflict("conflict", "Two-factor authentication is already enabled.");
            }
        }, cancellationToken).ConfigureAwait(false);
        var text = OneTimeCodes.EncodeBase32(secret);
        var issuer = Uri.EscapeDataString(settings.Name);
        return new TwoFactorSetup(
            text, $"otpauth://totp/{issuer}:{Uri.EscapeDataString(caller.Handle)}?secret={text}&issuer={issuer}&algorithm=SHA1&digits=6&period=30");
    }

    /// <summary>
    /// Starts two-factor authentication and ends every other session of the account. A session left open or stolen needs the
    /// password for it, because whoever does it can keep everybody else out.
    /// </summary>
    /// <returns>The recovery codes, and the new token of the caller's session.</returns>
    public async Task<(RecoveryCodes Codes, string Token)> EnableTwoFactorAsync(Caller caller, EnableTwoFactorRequest request, CancellationToken cancellationToken)
    {
        var account = Find("id = $value", caller.UserId)!;
        if (account.TotpEnabled || account.TotpSecret is null)
        {
            throw RegistryProblem.Conflict("conflict", account.TotpEnabled ? "Two-factor authentication is already enabled." : "Start the setup first.");
        }

        var confirmed = await ConfirmAsync(caller, request.Password, cancellationToken).ConfigureAwait(false);
        await VerifyCodeAsync(account, request.Code, StatusCodes.Status400BadRequest, cancellationToken).ConfigureAwait(false);
        var codes = new string[RecoveryCodeCount];
        for (var index = 0; index < codes.Length; index++)
        {
            codes[index] = OneTimeCodes.CreateRecoveryCode();
        }

        var token = await database.WriteAsync(session =>
        {
            var renewed = ReplaceSessions(session, caller, confirmed);

            // The code proved this secret. Another setup may have replaced it since then.
            if (session.Execute(
                "UPDATE users SET totp_enabled = 1 WHERE id = $id AND totp_enabled = 0 AND totp_secret = $secret",
                ("$id", account.Id), ("$secret", account.TotpSecret)) == 0)
            {
                throw RegistryProblem.Conflict("conflict", "The setup changed in the meantime. Start it again.");
            }

            session.Execute("DELETE FROM recovery_codes WHERE user_id = $id", ("$id", account.Id));
            foreach (var code in codes)
            {
                session.Execute(
                    "INSERT INTO recovery_codes(user_id, hash) VALUES($id, $hash)",
                    ("$id", account.Id), ("$hash", Secrets.Hash(OneTimeCodes.NormalizeRecoveryCode(code))));
            }

            return renewed;
        }, cancellationToken).ConfigureAwait(false);
        return (new RecoveryCodes(codes), token);
    }

    /// <summary>Ends two-factor authentication and every other session of the account.</summary>
    /// <returns>The new token of the caller's session.</returns>
    public async Task<string> DisableTwoFactorAsync(Caller caller, DisableTwoFactorRequest request, CancellationToken cancellationToken)
    {
        var account = Find("id = $value", caller.UserId)!;
        await VerifyPasswordAsync(account, request.Password, "password", FailureCounter.Password(account.Id), null, cancellationToken).ConfigureAwait(false);
        if (account.TotpEnabled)
        {
            await VerifyCodeAsync(account, request.Code, StatusCodes.Status400BadRequest, cancellationToken).ConfigureAwait(false);
        }

        return await database.WriteAsync(session =>
        {
            RemoveTwoFactor(session, account.Id);
            return ReplaceSessions(session, caller, confirmed: true);
        }, cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<ApiKeyResponse> ApiKeys(long userId) => database.Read(session => session.All(
        "SELECT id, name, scopes, pattern, created_at, expires_at, last_used_at FROM api_keys WHERE user_id = $id ORDER BY created_at DESC, id",
        static row => new ApiKeyResponse(row.GetString(0), row.GetString(1), row.Items(2), row.GetString(3), row.Time(4), row.Time(5), row.OptionalTime(6)),
        ("$id", userId)));

    /// <summary>Creates a key. It outlives the session, so a session left open or stolen needs the password for it.</summary>
    /// <returns>The key, and the new token of the caller's session when the password was typed.</returns>
    public async Task<(CreatedApiKey Key, string? Token)> CreateApiKeyAsync(Caller caller, ApiKeyRequest request, CancellationToken cancellationToken)
    {
        var userId = caller.UserId;
        var name = Trim(request.Name, 100, "name") ?? throw RegistryProblem.Invalid("Give the key a name.", "name");
        var scopes = ApiKeyGrant.AllScopes.Where(scope => request.Scopes?.Contains(scope, StringComparer.Ordinal) == true).ToArray();
        if (scopes.Length == 0 || request.Scopes!.Any(static scope => !ApiKeyGrant.AllScopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw RegistryProblem.Invalid("Choose at least one of: " + string.Join(", ", ApiKeyGrant.AllScopes) + ".", "scopes");
        }

        var pattern = Trim(request.Pattern, 128, "pattern")?.ToLowerInvariant();
        if (pattern is null || !pattern.All(static character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '*'))
        {
            throw RegistryProblem.Invalid("The pattern is a package id that may contain '*', for example 'acme.*'.", "pattern");
        }

        if (request.ExpiresInDays is not (>= 1 and <= 365))
        {
            throw RegistryProblem.Invalid("A key is valid for 1 to 365 days.", "expiresInDays");
        }

        var confirmed = await ConfirmAsync(caller, request.Password, cancellationToken).ConfigureAwait(false);
        var secret = Secrets.ApiKeyPrefix + Secrets.CreateToken();
        var now = clock.GetUtcNow();
        var created = new CreatedApiKey(
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), name, scopes, pattern, now, now.AddDays(request.ExpiresInDays.Value), null, secret);
        var token = await database.WriteAsync(session =>
        {
            caller.EnsureStillValid(session);
            if (session.Number("SELECT count(*) FROM api_keys WHERE user_id = $id", ("$id", userId)) >= MaxApiKeys)
            {
                throw RegistryProblem.Conflict("conflict", $"An account can have {MaxApiKeys} API keys. Delete one you no longer use.");
            }

            session.Execute(
                """
                INSERT INTO api_keys(id, user_id, name, hash, scopes, pattern, created_at, expires_at)
                VALUES($id, $user, $name, $hash, $scopes, $pattern, $now, $expires)
                """,
                ("$id", created.Id), ("$user", userId), ("$name", name), ("$hash", Secrets.Hash(secret)), ("$scopes", RegistryRows.Join(scopes)),
                ("$pattern", pattern), ("$now", now), ("$expires", created.ExpiresAt));
            return confirmed ? RenewSession(session, caller, confirmed) : null;
        }, cancellationToken).ConfigureAwait(false);
        return (created, token);
    }

    public Task DeleteApiKeyAsync(Caller caller, string id, CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        caller.EnsureStillValid(session);
        if (session.Execute("DELETE FROM api_keys WHERE id = $id AND user_id = $user", ("$id", id), ("$user", caller.UserId)) == 0)
        {
            throw RegistryProblem.NotFound("There is no such API key.");
        }
    }, cancellationToken);

    /// <summary>The open sessions of the caller's account, from the newest sign-in to the oldest.</summary>
    public IReadOnlyList<SessionResponse> Sessions(Caller caller) => database.Read(session => session.All(
        $"SELECT {SessionId}, created_at, expires_at, hash = $current FROM sessions WHERE user_id = $user AND expires_at > $now ORDER BY created_at DESC, hash",
        static row => new SessionResponse(row.GetString(0), row.Time(1), row.Time(2), row.GetBoolean(3)),
        ("$current", caller.Session), ("$user", caller.UserId), ("$now", clock.GetUtcNow())));

    /// <summary>Ends one session of the caller's account. A session left open or stolen needs the password to close the others.</summary>
    /// <returns>The new token of the caller's session when the password was typed, unless that session is the one that ended.</returns>
    public async Task<string?> EndSessionAsync(Caller caller, string id, ConfirmationRequest request, CancellationToken cancellationToken)
    {
        var confirmed = await ConfirmAsync(caller, request.Password, cancellationToken).ConfigureAwait(false);
        return await database.WriteAsync(session =>
        {
            caller.EnsureStillValid(session);
            if (session.Execute($"DELETE FROM sessions WHERE user_id = $user AND {SessionId} = $id", ("$user", caller.UserId), ("$id", id)) == 0)
            {
                throw RegistryProblem.NotFound("There is no such session.");
            }

            return confirmed && session.Exists("SELECT 1 FROM sessions WHERE hash = $hash", ("$hash", caller.Session)) ? RenewSession(session, caller, confirmed) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public OwnerProfile Owner(string handle) => database.Read(session => session.First(
        """
        SELECT u.handle, u.display_name, u.bio, u.website, u.created_at,
            (SELECT count(*) FROM owners o JOIN packages p ON p.id = o.package_id WHERE o.user_id = u.id AND p.latest_id IS NOT NULL),
            (SELECT coalesce(sum(p.downloads), 0) FROM owners o JOIN packages p ON p.id = o.package_id WHERE o.user_id = u.id)
        FROM users u WHERE u.handle = $handle AND u.disabled_at IS NULL
        """,
        static row => new OwnerProfile(row.GetString(0), row.Text(1), row.Text(2), row.Text(3), row.Time(4), row.GetInt64(5), row.GetInt64(6)),
        ("$handle", handle.ToLowerInvariant()))) ?? throw RegistryProblem.NotFound($"There is no owner '{handle}'.");

    internal static string? Trim(string? text, int maxLength, string field)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= maxLength && !text.Any(static character => char.IsControl(character) && character is not ('\n' or '\r' or '\t'))
            ? text
            : throw RegistryProblem.Invalid($"Use at most {maxLength} characters, without control characters.", field);
    }

    private static bool IsHandle(string handle) =>
        handle.Length is >= 2 and <= 39 && char.IsAsciiLetterLower(handle[0]) && handle[^1] != '-'
        && handle.All(static character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-')
        && !handle.Contains("--", StringComparison.Ordinal);

    private void EnsurePassword(string? password, string field, string handle, string email)
    {
        if (password is not { Length: >= MinPasswordLength and <= MaxPasswordLength }
            || RemoveKnownWords(password, handle, email) is not { Length: >= MinPasswordLength } rest
            || rest.Distinct().Count() < MinDistinctCharacters)
        {
            throw RegistryProblem.Invalid(
                $"Use a password of {MinPasswordLength} to {MaxPasswordLength} characters, with at least {MinDistinctCharacters} different ones. "
                + "Your handle, your email, the name of this registry and words such as 'vela' and 'package' do not count.",
                field, "weak_password");
        }

        if (CommonPasswords.Contains(password))
        {
            throw RegistryProblem.Invalid("This is one of the most used passwords, which are tried first. Choose another one.", field, "weak_password");
        }
    }

    /// <summary>Leaves the part of a password that somebody who knows the account and the registry does not know.</summary>
    private string RemoveKnownWords(string password, string handle, string email)
    {
        string[] words = [email, email[..email.IndexOf('@', StringComparison.Ordinal)], handle, .. settings.Name.Split(' '), "vela", "registry", "packages", "package"];
        foreach (var word in words.Where(static word => word.Length >= MinKnownWordLength).OrderByDescending(static word => word.Length))
        {
            password = password.Replace(word, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        return password;
    }

    /// <summary>Requires the password, unless this session proved it a moment ago.</summary>
    /// <returns>Whether the password was typed. The change that needed it must then call <see cref="RenewSession"/>.</returns>
    private async Task<bool> ConfirmAsync(Caller caller, string? password, CancellationToken cancellationToken)
    {
        if (clock.GetUtcNow() - caller.ConfirmedAt < RecentSignIn)
        {
            return false;
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new RegistryProblem(
                StatusCodes.Status403Forbidden, "password_required",
                $"Enter your password again: more than {RecentSignIn.TotalMinutes:0} minutes passed since you signed in.", "password");
        }

        await VerifyPasswordAsync(Find("id = $value", caller.UserId), password, "password", FailureCounter.Password(caller.UserId), null, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Gives the session a new token. Somebody else may have the old one, and what the password just opened must not be open
    /// for them.
    /// </summary>
    /// <param name="session">The transaction of the change.</param>
    /// <param name="caller">Who makes the change.</param>
    /// <param name="confirmed">Whether the password was typed for it.</param>
    /// <returns>The new token.</returns>
    private string RenewSession(RegistrySession session, Caller caller, bool confirmed)
    {
        var token = Secrets.CreateToken();
        session.Execute(
            "UPDATE sessions SET hash = $new, confirmed_at = $confirmed WHERE hash = $old",
            ("$new", Secrets.Hash(token)), ("$confirmed", confirmed ? clock.GetUtcNow() : caller.ConfirmedAt), ("$old", caller.Session));
        return token;
    }

    /// <summary>
    /// Ends what the previous credentials opened: the sign-ins in progress and every session. The caller's one continues with
    /// a new token, because somebody else may have the old one.
    /// </summary>
    /// <param name="session">The transaction that changes the credentials.</param>
    /// <param name="caller">Who changes them.</param>
    /// <param name="confirmed">Whether the password was typed for it.</param>
    /// <returns>The new token.</returns>
    private string ReplaceSessions(RegistrySession session, Caller caller, bool confirmed)
    {
        caller.EnsureStillValid(session);
        var token = RenewSession(session, caller, confirmed);
        session.Execute("DELETE FROM sessions WHERE user_id = $id AND hash <> $new", ("$id", caller.UserId), ("$new", Secrets.Hash(token)));
        session.Execute("UPDATE users SET credentials_version = credentials_version + 1 WHERE id = $id", ("$id", caller.UserId));
        return token;
    }

    private static string NormalizeHandle(string? handle) => (handle ?? string.Empty).Trim().ToLowerInvariant();

    private static void RemoveTwoFactor(RegistrySession session, long userId)
    {
        session.Execute("UPDATE users SET totp_enabled = 0, totp_secret = NULL, totp_last_step = 0 WHERE id = $id", ("$id", userId));
        session.Execute("DELETE FROM recovery_codes WHERE user_id = $id", ("$id", userId));
    }

    // The condition is one of three constants in this class.
    private Account? Find(string condition, object value) => database.Read(session => session.First(
        "SELECT id, handle, password_hash, totp_secret, totp_enabled, totp_last_step, disabled_at IS NOT NULL, credentials_version FROM users WHERE " + condition,
        static row => new Account(
            row.GetInt64(0), row.GetString(1), row.GetString(2), row.Text(3), row.GetBoolean(4), row.GetInt64(5), row.GetBoolean(6), row.GetInt64(7)),
        ("$value", value)));

    /// <summary>Checks a password: for a sign-in, or for the form field that a signed-in user filled in.</summary>
    private async Task VerifyPasswordAsync(
        Account? account, string? password, string? field, FailureCounter counter, FailureCounter? wider, CancellationToken cancellationToken)
    {
        throttle.EnsureAllowed(counter);
        if (wider is { } limit)
        {
            throttle.EnsureAllowed(limit);
        }

        // The length limit bounds the work an attacker can request with one very long password.
        var candidate = password is { Length: > 0 and <= MaxPasswordLength } ? password : "?";
        var result = Hasher.VerifyHashedPassword(HasherUser, account?.PasswordHash ?? AbsentPasswordHash.Value, candidate);
        if (account is null || result == PasswordVerificationResult.Failed)
        {
            throttle.Fail(counter);
            if (wider is { } failed)
            {
                throttle.Fail(failed);
            }

            throw field is null ? RegistryProblem.WrongSignIn() : RegistryProblem.Invalid("The password is not correct.", field, "invalid_credentials");
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            var upgraded = Hasher.HashPassword(HasherUser, candidate);
            await database.WriteAsync(
                session => session.Execute(
                    "UPDATE users SET password_hash = $hash WHERE id = $id AND password_hash = $old",
                    ("$hash", upgraded), ("$id", account.Id), ("$old", account.PasswordHash)),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Accepts a current authenticator code or consumes one recovery code.</summary>
    private async Task VerifyCodeAsync(Account account, string? code, int failureStatus, CancellationToken cancellationToken)
    {
        var counter = FailureCounter.Code(account.Id);
        throttle.EnsureAllowed(counter);
        code = code is { Length: <= MaxCodeLength } ? code : string.Empty;
        var (step, secret) = VerifyTotp(account, code);

        // Both updates are conditional, so of two simultaneous requests with the same code only one succeeds.
        var accepted = await database.WriteAsync(
            session =>
            {
                if (step == 0)
                {
                    return account.TotpEnabled && session.Execute(
                        "DELETE FROM recovery_codes WHERE user_id = $id AND hash = $hash",
                        ("$id", account.Id), ("$hash", Secrets.Hash(OneTimeCodes.NormalizeRecoveryCode(code)))) == 1;
                }

                return session.Execute(
                    "UPDATE users SET totp_last_step = $step, totp_secret = iif(totp_secret = $old, $new, totp_secret) WHERE id = $id AND totp_last_step < $step",
                    ("$step", step), ("$new", secret), ("$id", account.Id), ("$old", account.TotpSecret)) == 1;
            },
            cancellationToken).ConfigureAwait(false);
        if (!accepted)
        {
            throttle.Fail(counter);
            throw new RegistryProblem(failureStatus, "invalid_code", "The code is not correct or was already used.", "code");
        }

        throttle.Succeed(counter);
    }

    /// <summary>
    /// Finds the time step of an authenticator code, and encrypts the secret again when its key is no longer the current one. A
    /// setup in progress keeps its secret as it is, because the end of the setup looks for it.
    /// </summary>
    /// <returns>The step, or zero when the code is not valid, and the secret to store.</returns>
    private (long Step, string? Secret) VerifyTotp(Account account, string code)
    {
        if (account.TotpSecret is not { } stored)
        {
            return default;
        }

        var secret = _totpProtector.DangerousUnprotect(
            Convert.FromBase64String(stored), ignoreRevocationErrors: false, out var requiresMigration, out _);
        var step = OneTimeCodes.Verify(secret, code, account.LastStep, clock.GetUtcNow());
        return (step, step > 0 && requiresMigration && account.TotpEnabled ? Convert.ToBase64String(_totpProtector.Protect(secret)) : stored);
    }
}
