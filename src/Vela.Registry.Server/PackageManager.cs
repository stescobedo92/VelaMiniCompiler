using Vela.Packages;

namespace Vela.Registry.Server;

/// <summary>Changes that owners and administrators make to published packages. Every check runs inside the write transaction.</summary>
internal sealed class PackageManager(RegistryDatabase database, TargetsPublisher targets, TimeProvider clock)
{
    /// <summary>How many reports an account can have, and how many the registry keeps: at most 60 MB of text.</summary>
    internal const int MaxReportsPerAccount = 50;
    internal const int MaxReports = 5_000;

    /// <summary>How long a report waits for an administrator.</summary>
    internal static readonly TimeSpan ReportLifetime = TimeSpan.FromDays(180);

    private static readonly string[] DeprecationReasons = ["legacy", "critical-bugs", "other"];
    private static readonly string[] ReportReasons = ["malware", "vulnerability", "copyright", "impersonation", "other"];

    public static void EnsureOwner(RegistrySession session, Caller caller, long package, string name)
    {
        if (!session.Exists("SELECT 1 FROM owners WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", caller.UserId)))
        {
            throw RegistryProblem.Forbidden("not_owner", $"'{name}' belongs to another owner.");
        }
    }

    /// <summary>Lets only the owner of the longest reserved prefix create new ids below it.</summary>
    public static void EnsurePrefixAllows(RegistrySession session, Caller caller, string name)
    {
        if (FindPrefixOwner(session, name) is { } owner && owner != caller.UserId)
        {
            throw RegistryProblem.Forbidden("prefix_reserved", $"The prefix of '{name}' is reserved for another owner.");
        }
    }

    /// <summary>
    /// Refuses a new id that a person can take for another one, because only their separators differ: one that exists, or one
    /// below the reserved prefix of another owner. The owner of a prefix can use any id below it.
    /// </summary>
    public static void EnsureNotConfusable(RegistrySession session, Caller caller, string name)
    {
        if (FindPrefixOwner(session, name) == caller.UserId)
        {
            return;
        }

        var folded = SimilarNames.Fold(name);
        for (var length = folded.Length; length > 0; length = folded.LastIndexOf('.', length - 1))
        {
            var owned = session.First<long?>(
                "SELECT max(user_id = $user) FROM prefixes WHERE folded = $prefix", static row => row.IsDBNull(0) ? null : row.GetInt64(0),
                ("$user", caller.UserId), ("$prefix", folded[..length]));
            if (owned == 1)
            {
                return;
            }

            if (owned == 0)
            {
                throw RegistryProblem.Forbidden("prefix_reserved", $"The prefix of '{name}' is reserved for another owner, also with other separators.");
            }
        }

        if (session.First("SELECT name FROM packages WHERE folded = $folded", static row => row.GetString(0), ("$folded", folded)) is { } other)
        {
            throw RegistryProblem.Conflict("name_too_similar", $"'{name}' differs from the package '{other}' only in its separators. Choose another name.");
        }
    }

    /// <summary>Lists or unlists a version and signs the change, which clients learn from the targets metadata.</summary>
    public Task SetListedAsync(Caller caller, string id, string version, ListingRequest request, CancellationToken cancellationToken)
    {
        if (request.Listed is not { } listed)
        {
            throw RegistryProblem.Invalid("'listed' must be true or false.", "listed");
        }

        return targets.ChangeAsync(
            session =>
            {
                var target = session.First(TargetsPublisher.SelectTargets + " WHERE v.id = $id", TargetsPublisher.ReadTarget, ("$id", Authorize(session).Version));
                return target.Listed == listed ? [] : [new TargetChange(TargetChangeKind.Update, target with { Listed = listed })];
            },
            session =>
            {
                var (package, versionId) = Authorize(session);
                if (session.Execute("UPDATE versions SET listed = $listed WHERE id = $id AND listed <> $listed", ("$listed", listed), ("$id", versionId)) != 0)
                {
                    Refresh(session, package);
                }

                return true;
            },
            cancellationToken);

        (long Package, long Version) Authorize(RegistrySession session)
        {
            caller.EnsureStillValid(session);
            var package = PackageCatalog.FindPackage(session, id);
            caller.EnsureScope(ApiKeyGrant.Unlist, id.ToLowerInvariant());
            EnsureModerator(session, caller, package, id);
            return (package, FindVersion(session, package, id, version));
        }
    }

    public Task SetDeprecationAsync(Caller caller, string id, string version, DeprecationRequest? request, CancellationToken cancellationToken)
    {
        if (request is not null && !DeprecationReasons.Contains(request.Reason, StringComparer.Ordinal))
        {
            throw RegistryProblem.Invalid("The reason is one of: " + string.Join(", ", DeprecationReasons) + ".", "reason");
        }

        var message = AccountService.Trim(request?.Message, 1000, "message");
        var alternate = AccountService.Trim(request?.AlternateId, VelaPackageName.MaxLength, "alternateId")?.ToLowerInvariant();
        return database.WriteAsync(session =>
        {
            caller.EnsureStillValid(session);
            var package = PackageCatalog.FindPackage(session, id);
            EnsureModerator(session, caller, package, id);
            var versionId = FindVersion(session, package, id, version);
            if (alternate is not null && !session.Exists("SELECT 1 FROM packages WHERE name = $name AND removed_at IS NULL", ("$name", alternate)))
            {
                // The log has this text, and what somebody typed can be an email.
                throw RegistryProblem.Invalid("There is no package with that name.", "alternateId");
            }

            session.Execute(
                "UPDATE versions SET deprecation_reason = $reason, deprecation_message = $message, alternate_id = $alternate WHERE id = $id",
                ("$reason", request?.Reason), ("$message", message), ("$alternate", alternate), ("$id", versionId));
        }, cancellationToken);
    }

    public IReadOnlyList<OwnerEntry> Owners(string id) => database.Read(session => session.All(
        "SELECT u.handle, u.display_name FROM owners o JOIN users u ON u.id = o.user_id WHERE o.package_id = $package ORDER BY u.handle",
        static row => new OwnerEntry(row.GetString(0), row.Text(1)), ("$package", PackageCatalog.FindPackage(session, id))));

    /// <summary>Invites an owner. Nobody becomes the owner of a package without accepting.</summary>
    public Task InviteAsync(Caller caller, string id, HandleRequest request, CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        caller.EnsureStillValid(session);
        var package = PackageCatalog.FindPackage(session, id);
        EnsureOwner(session, caller, package, id);
        var user = FindUser(session, request.Handle, "handle");
        if (session.Exists("SELECT 1 FROM owners WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", user)))
        {
            throw RegistryProblem.Conflict("conflict", $"'{request.Handle}' already owns this package.", "handle");
        }

        session.Execute(
            "INSERT INTO invitations(package_id, user_id, invited_by, created_at) VALUES($package, $user, $by, $now) ON CONFLICT DO NOTHING",
            ("$package", package), ("$user", user), ("$by", caller.UserId), ("$now", clock.GetUtcNow()));
    }, cancellationToken);

    /// <summary>The invitations of a package that nobody answered yet; for its owners.</summary>
    public IReadOnlyList<PendingInvitation> PendingInvitations(Caller caller, string id) => database.Read(session =>
    {
        var package = PackageCatalog.FindPackage(session, id);
        EnsureOwner(session, caller, package, id);
        return session.All(
            """
            SELECT u.handle, b.handle, i.created_at FROM invitations i JOIN users u ON u.id = i.user_id JOIN users b ON b.id = i.invited_by
            WHERE i.package_id = $package ORDER BY i.created_at DESC, u.handle
            """,
            static row => new PendingInvitation(row.GetString(0), row.GetString(1), row.Time(2)), ("$package", package));
    });

    /// <summary>Removes an owner together with the invitations that they sent, or withdraws an invitation.</summary>
    public Task RemoveOwnerAsync(Caller caller, string id, string handle, CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        caller.EnsureStillValid(session);
        var package = PackageCatalog.FindPackage(session, id);
        EnsureOwner(session, caller, package, id);
        var user = FindUser(session, handle, null);
        if (session.Execute("DELETE FROM invitations WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", user)) != 0)
        {
            return;
        }

        if (session.Execute("DELETE FROM owners WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", user)) == 0)
        {
            throw RegistryProblem.NotFound($"'{handle}' does not own this package.");
        }

        if (!session.Exists("SELECT 1 FROM owners WHERE package_id = $package", ("$package", package)))
        {
            // The exception rolls the deletion back.
            throw RegistryProblem.Conflict("last_owner", "A package needs an owner. Add another one first.");
        }

        // Otherwise a removed owner returns through an account that they invited before.
        session.Execute("DELETE FROM invitations WHERE package_id = $package AND invited_by = $user", ("$package", package), ("$user", user));

        Refresh(session, package);
    }, cancellationToken);

    public IReadOnlyList<InvitationResponse> Invitations(long userId) => database.Read(session => session.All(
        """
        SELECT p.name, u.handle, i.created_at FROM invitations i JOIN packages p ON p.id = i.package_id JOIN users u ON u.id = i.invited_by
        WHERE i.user_id = $user ORDER BY i.created_at DESC
        """,
        static row => new InvitationResponse(row.GetString(0), row.GetString(1), row.Time(2)), ("$user", userId)));

    public Task AnswerInvitationAsync(Caller caller, string id, bool accept, CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        caller.EnsureStillValid(session);
        var package = PackageCatalog.FindPackage(session, id);
        if (session.Execute("DELETE FROM invitations WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", caller.UserId)) == 0)
        {
            throw RegistryProblem.NotFound("There is no such invitation.");
        }

        if (accept)
        {
            session.Execute(
                "INSERT INTO owners(package_id, user_id) VALUES($package, $user) ON CONFLICT DO NOTHING", ("$package", package), ("$user", caller.UserId));
            Refresh(session, package);
        }
    }, cancellationToken);

    /// <summary>
    /// Keeps what somebody says about a package, for the administrators. Any account can write here, so there is a limit for
    /// each one and for all of them, and a few accounts cannot take the places of the others.
    /// </summary>
    public Task ReportAsync(Caller caller, string id, ReportRequest request, CancellationToken cancellationToken)
    {
        if (!ReportReasons.Contains(request.Reason, StringComparer.Ordinal))
        {
            throw RegistryProblem.Invalid("The reason is one of: " + string.Join(", ", ReportReasons) + ".", "reason");
        }

        var message = AccountService.Trim(request.Message, 4000, "message") ?? throw RegistryProblem.Invalid("Describe the problem.", "message");
        return database.WriteAsync(
            session =>
            {
                caller.EnsureStillValid(session);
                var package = PackageCatalog.FindPackage(session, id);
                session.Execute("DELETE FROM reports WHERE user_id = $user AND package_id = $package", ("$user", caller.UserId), ("$package", package));
                var own = session.Number("SELECT count(*) FROM reports WHERE user_id = $user", ("$user", caller.UserId));
                if (own >= MaxReportsPerAccount)
                {
                    throw RegistryProblem.Conflict("conflict", $"The registry keeps {MaxReportsPerAccount} reports of an account. Write to its administrators.");
                }

                if (session.Number("SELECT count(*) FROM reports") >= MaxReports && !MakeRoom(session, own))
                {
                    throw new RegistryProblem(
                        StatusCodes.Status507InsufficientStorage, "registry_full", $"The registry keeps {MaxReports} reports and accepts no more now. Write to its administrators.");
                }

                session.Execute(
                    "INSERT INTO reports(package_id, user_id, reason, message, created_at) VALUES($package, $user, $reason, $message, $now)",
                    ("$package", package), ("$user", caller.UserId), ("$reason", request.Reason), ("$message", message), ("$now", clock.GetUtcNow()));
            },
            cancellationToken);
    }

    /// <summary>
    /// Removes the oldest report of the account that has the most, when it still has as many as the one that writes now. So
    /// many reports of a few accounts give their places to the others, and nobody loses the only one.
    /// </summary>
    private static bool MakeRoom(RegistrySession session, long own) => session.Execute(
        """
        DELETE FROM reports WHERE id = (
            SELECT min(id) FROM reports GROUP BY user_id HAVING count(*) >= $least ORDER BY count(*) DESC, user_id LIMIT 1)
        """,
        ("$least", own + 2)) != 0;

    public Page<ReportResponse> Reports(int skip, int take) => database.Read(session => new Page<ReportResponse>(
        session.Number("SELECT count(*) FROM reports"),
        session.All(
            """
            SELECT r.id, p.name, r.reason, r.message, u.handle, r.created_at FROM reports r
            JOIN packages p ON p.id = r.package_id JOIN users u ON u.id = r.user_id ORDER BY r.id DESC LIMIT $take OFFSET $skip
            """,
            static row => new ReportResponse(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetString(4), row.Time(5)),
            ("$take", take), ("$skip", skip))));

    public IReadOnlyList<PrefixEntry> Prefixes() => database.Read(static session => session.All(
        "SELECT p.prefix, u.handle FROM prefixes p JOIN users u ON u.id = p.user_id ORDER BY p.prefix",
        static row => new PrefixEntry(row.GetString(0), row.GetString(1))));

    public async Task<PrefixEntry> ReservePrefixAsync(Caller caller, PrefixEntry request, CancellationToken cancellationToken)
    {
        var prefix = NormalizePrefix(request.Prefix);
        if (!VelaPackageName.IsValid(prefix))
        {
            throw RegistryProblem.Invalid("The prefix is the start of a package id, for example 'acme' or 'acme.tools'.", "prefix");
        }

        return await database.WriteAsync(session =>
        {
            caller.EnsureStillValid(session);
            var user = FindUser(session, request.Owner, "owner");
            var folded = SimilarNames.Fold(prefix);
            if (session.Exists("SELECT 1 FROM prefixes WHERE folded = $folded AND user_id <> $user", ("$folded", folded), ("$user", user))
                || session.Execute(
                    "INSERT INTO prefixes(prefix, folded, user_id) VALUES($prefix, $folded, $user) ON CONFLICT DO NOTHING",
                    ("$prefix", prefix), ("$folded", folded), ("$user", user)) == 0)
            {
                throw RegistryProblem.Conflict("conflict", $"The prefix '{prefix}' is already reserved, perhaps with other separators.", "prefix");
            }

            RefreshVerified(session, prefix);
            return new PrefixEntry(prefix, request.Owner!.Trim().ToLowerInvariant());
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task ReleasePrefixAsync(Caller caller, string text, CancellationToken cancellationToken) => database.WriteAsync(session =>
    {
        caller.EnsureStillValid(session);
        var prefix = NormalizePrefix(text);
        if (session.Execute("DELETE FROM prefixes WHERE prefix = $prefix", ("$prefix", prefix)) == 0)
        {
            throw RegistryProblem.NotFound($"The prefix '{text}' is not reserved.");
        }

        RefreshVerified(session, prefix);
    }, cancellationToken);

    /// <summary>Recomputes everything derived from a package's versions and owners: pointers, filters and search text.</summary>
    public static void Refresh(RegistrySession session, long package)
    {
        var versions = session.All(
            "SELECT id, version, listed FROM versions WHERE package_id = $id",
            static row => (Id: row.GetInt64(0), Version: SemVer.Parse(row.GetString(1)), Listed: row.GetBoolean(2)), ("$id", package));
        versions.Sort(static (left, right) => right.Version.CompareTo(left.Version));
        long stable = 0;
        long latest = 0;
        foreach (var (id, version, listed) in versions)
        {
            if (listed)
            {
                latest = latest == 0 ? id : latest;
                stable = stable == 0 && !version.IsPrerelease ? id : stable;
            }
        }

        var display = stable != 0 ? stable : latest != 0 ? latest : versions.Count != 0 ? versions[0].Id : 0;
        var (name, wasHidden) = session.First(
            "SELECT name, display_id IS NULL FROM packages WHERE id = $id", static row => (row.GetString(0), row.GetBoolean(1)), ("$id", package));
        session.Execute(
            """
            UPDATE packages SET stable_id = nullif($stable, 0), latest_id = nullif($latest, 0), display_id = nullif($display, 0),
                kind = coalesce((SELECT kind FROM versions WHERE id = $display), ''), verified = $verified WHERE id = $id
            """,
            ("$stable", stable), ("$latest", latest), ("$display", display), ("$verified", IsVerified(session, package, name)), ("$id", package));
        if (display == 0)
        {
            // Every version was removed. The row stays, because it keeps the name, the owners and what was removed.
            session.Execute("DELETE FROM package_tags WHERE package_id = $id", ("$id", package));
            session.Execute("DELETE FROM package_targets WHERE package_id = $id", ("$id", package));
            session.Execute("DELETE FROM package_search WHERE rowid = $id", ("$id", package));
            session.Execute("DELETE FROM package_names WHERE rowid = $id", ("$id", package));
            return;
        }

        if (wasHidden)
        {
            session.Execute("INSERT INTO package_names(rowid, name) VALUES($id, $name)", ("$id", package), ("$name", name));
        }

        var text = session.First(
            """
            SELECT v.title, v.tags, v.authors, v.summary, v.description, v.targets,
                (SELECT group_concat(u.handle, ' ') FROM owners o JOIN users u ON u.id = o.user_id WHERE o.package_id = v.package_id)
            FROM versions v WHERE v.id = $id
            """,
            static row => (Title: row.Text(0), Tags: row.Items(1), Authors: row.Items(2), Summary: row.Text(3), Description: row.Text(4), Targets: row.Items(5),
                Owners: row.Text(6)),
            ("$id", display));
        session.Execute("DELETE FROM package_tags WHERE package_id = $id", ("$id", package));
        foreach (var tag in text.Tags)
        {
            session.Execute("INSERT INTO package_tags(tag, package_id) VALUES($tag, $id)", ("$tag", tag), ("$id", package));
        }

        session.Execute("DELETE FROM package_targets WHERE package_id = $id", ("$id", package));
        foreach (var target in text.Targets)
        {
            session.Execute("INSERT INTO package_targets(target, package_id) VALUES($target, $id)", ("$target", target), ("$id", package));
        }

        session.Execute("DELETE FROM package_search WHERE rowid = $id", ("$id", package));
        session.Execute(
            """
            INSERT INTO package_search(rowid, name, title, tags, authors, owners, summary, description)
            VALUES($id, $name, $title, $tags, $authors, $owners, $summary, $description)
            """,
            ("$id", package), ("$name", name), ("$title", text.Title), ("$tags", string.Join(' ', text.Tags)), ("$authors", string.Join(' ', text.Authors)),
            ("$owners", text.Owners), ("$summary", text.Summary), ("$description", text.Description));
    }

    // Owners manage their packages. Administrators may also unlist or deprecate any version, to act on reports.
    private static void EnsureModerator(RegistrySession session, Caller caller, long package, string name)
    {
        if (!caller.IsAdmin || caller.Key is not null)
        {
            EnsureOwner(session, caller, package, name.ToLowerInvariant());
        }
    }

    private static long FindVersion(RegistrySession session, long package, string id, string version) =>
        session.Number("SELECT id FROM versions WHERE package_id = $id AND version = $version", ("$id", package), ("$version", version)) is var found and > 0
            ? found
            : throw PackageCatalog.UnknownPackage($"{id} {version}");

    private static long FindUser(RegistrySession session, string? handle, string? field) =>
        session.Number("SELECT id FROM users WHERE handle = $handle AND disabled_at IS NULL", ("$handle", (handle ?? string.Empty).Trim().ToLowerInvariant())) is var found and > 0
            ? found
            : throw (field is null
                ? RegistryProblem.NotFound($"There is no account '{handle}'.")
                : new RegistryProblem(StatusCodes.Status404NotFound, "not_found", $"There is no account '{handle}'.", field));

    private static string NormalizePrefix(string? prefix) => (prefix ?? string.Empty).Trim().TrimEnd('*').TrimEnd('.').ToLowerInvariant();

    private static long? FindPrefixOwner(RegistrySession session, string name)
    {
        for (var length = name.Length; length > 0; length = name.LastIndexOf('.', length - 1))
        {
            var owner = session.Number("SELECT user_id FROM prefixes WHERE prefix = $prefix", ("$prefix", name[..length]));
            if (owner != 0)
            {
                return owner;
            }
        }

        return null;
    }

    private static bool IsVerified(RegistrySession session, long package, string name) =>
        FindPrefixOwner(session, name) is { } owner
        && session.Exists("SELECT 1 FROM owners WHERE package_id = $package AND user_id = $user", ("$package", package), ("$user", owner));

    private static void RefreshVerified(RegistrySession session, string prefix)
    {
        // "acme" governs "acme" and every id from "acme." up to, but not including, "acme/" (the next character).
        foreach (var (id, name) in session.All(
            "SELECT id, name FROM packages WHERE name = $prefix OR (name >= $from AND name < $to)",
            static row => (row.GetInt64(0), row.GetString(1)), ("$prefix", prefix), ("$from", prefix + "."), ("$to", prefix + "/")))
        {
            session.Execute("UPDATE packages SET verified = $verified WHERE id = $id", ("$verified", IsVerified(session, id, name)), ("$id", id));
        }
    }
}
