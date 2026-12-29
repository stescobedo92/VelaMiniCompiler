using System.Globalization;

namespace Vela.Registry.Server;

/// <summary>A version that an operator removes.</summary>
internal sealed record RemovedVersion(SignedTarget Target, long Id, long Package, long StoredBytes, long PublishedBy, string Publisher, DateTimeOffset PublishedAt);

/// <summary>A row of the audit log.</summary>
internal sealed record AuditEntry(DateTimeOffset At, string Action, string Subject, string Detail);

/// <summary>What a removal takes away, for the person who has to confirm it and for the audit log.</summary>
internal sealed record Removal(string Subject, IReadOnlyList<RemovedVersion> Versions)
{
    /// <summary>Gets the packages whose name nobody can use again.</summary>
    public IReadOnlyList<(long Id, string Name)> Blocked { get; init; } = [];

    /// <summary>Gets the account that is disabled, or zero.</summary>
    public long Account { get; init; }

    /// <summary>Gets the packages that stay and lose the disabled account as an owner.</summary>
    public IReadOnlyList<(long Id, string Name)> Left { get; init; } = [];

    /// <summary>Gets the consequences that the lists do not show.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Removes malicious versions, packages and accounts; for the administration commands. What was removed stays recorded, so
/// its version numbers never name other bytes.
/// </summary>
internal sealed class PackageRemover(RegistryDatabase database, TargetsPublisher targets, RegistrySettings settings, TimeProvider clock)
{
    public Task<Removal> RemoveVersionAsync(string name, string version, string? reason, bool confirmed) => RunAsync("remove-version", reason, confirmed, session =>
    {
        var package = PackageCatalog.FindPackage(session, name);
        var versions = Versions(session, "v.package_id = $value AND v.version = $version", ("$value", package), ("$version", version));
        return versions.Count == 0
            ? throw PackageCatalog.UnknownPackage($"{name} {version}")
            : new Removal($"{versions[0].Target.Name} {versions[0].Target.Version}", versions)
            {
                Notes = session.Number("SELECT count(*) FROM versions WHERE package_id = $id", ("$id", package)) == 1
                    ? ["It is the only version. The package disappears until its owners publish another number; use remove-package to block the name."]
                    : []
            };
    });

    public Task<Removal> RemovePackageAsync(string name, string? reason, bool confirmed) => RunAsync("remove-package", reason, confirmed, session =>
    {
        name = name.ToLowerInvariant();
        var package = PackageCatalog.FindPackage(session, name);
        return new Removal(name, Versions(session, "v.package_id = $value", ("$value", package)))
        {
            Blocked = [(package, name)],
            Notes = ["Its owners were: " + string.Join(", ", session.All(
                "SELECT u.handle FROM owners o JOIN users u ON u.id = o.user_id WHERE o.package_id = $id ORDER BY u.handle",
                static row => row.GetString(0), ("$id", package))) + "."]
        };
    });

    /// <summary>Closes an account for good and removes every version that it published, in its packages and in those of others.</summary>
    public Task<Removal> DisableAccountAsync(string handle, string? reason, bool confirmed) => RunAsync("disable-account", reason, confirmed, session =>
    {
        const string SoleOwner =
            """
            SELECT p.id, p.name FROM owners o JOIN packages p ON p.id = o.package_id
            WHERE o.user_id = $user AND NOT EXISTS (SELECT 1 FROM owners x WHERE x.package_id = p.id AND x.user_id <> $user)
            """;
        const string OthersPublished = "EXISTS (SELECT 1 FROM versions v WHERE v.package_id = p.id AND v.published_by <> $user)";
        handle = handle.Trim().ToLowerInvariant();
        var account = session.Number("SELECT id FROM users WHERE handle = $handle", ("$handle", handle)) is var found and > 0
            ? found
            : throw RegistryProblem.NotFound($"There is no account '{handle}'.");
        var orphans = session.All($"{SoleOwner} AND {OthersPublished} ORDER BY p.name", ReadPackage, ("$user", account));
        var shared = session.All(
            """
            SELECT p.id, p.name FROM owners o JOIN packages p ON p.id = o.package_id
            WHERE o.user_id = $user AND EXISTS (SELECT 1 FROM owners x WHERE x.package_id = p.id AND x.user_id <> $user) ORDER BY p.name
            """,
            ReadPackage, ("$user", account));
        var notes = new List<string>
        {
            string.Create(
                CultureInfo.InvariantCulture,
                $"The account ends {session.Number("SELECT count(*) FROM sessions WHERE user_id = $user", ("$user", account))} sessions and {session.Number("SELECT count(*) FROM api_keys WHERE user_id = $user", ("$user", account))} API keys, and cannot sign in again. Its handle, email and reserved prefixes stay taken.")
        };
        notes.AddRange(shared.Select(static package => $"'{package.Name}' stays with its other owners."));
        notes.AddRange(orphans.Select(static package => $"'{package.Name}' keeps the versions of other publishers but has no owner. An import with --owner gives it one."));
        return new Removal(handle, Versions(session, "v.published_by = $value", ("$value", account)))
        {
            Account = account,
            Blocked = session.All($"{SoleOwner} AND NOT {OthersPublished} ORDER BY p.name", ReadPackage, ("$user", account)),
            Left = [.. shared, .. orphans],
            Notes = notes
        };
    });

    public IReadOnlyList<AuditEntry> Audit() => database.Read(static session => session.All(
        "SELECT at, action, subject, detail FROM audit_log ORDER BY id",
        static row => new AuditEntry(row.Time(0), row.GetString(1), row.GetString(2), row.GetString(3))));

    public static void Record(RegistrySession session, DateTimeOffset now, string action, string subject, string detail) => session.Execute(
        "INSERT INTO audit_log(at, action, subject, detail) VALUES($now, $action, $subject, $detail)",
        ("$now", now), ("$action", action), ("$subject", subject), ("$detail", detail));

    private static (long Id, string Name) ReadPackage(Microsoft.Data.Sqlite.SqliteDataReader row) => (row.GetInt64(0), row.GetString(1));

    private static List<RemovedVersion> Versions(RegistrySession session, string condition, params ReadOnlySpan<(string Name, object? Value)> parameters) => session.All(
        $"""
        SELECT p.name, v.version, v.size, v.sha256, v.listed, v.id, v.package_id, v.stored, v.published_by, u.handle, v.published_at
        FROM versions v JOIN packages p ON p.id = v.package_id JOIN users u ON u.id = v.published_by WHERE {condition} ORDER BY p.name, v.id
        """,
        static row => new RemovedVersion(
            TargetsPublisher.ReadTarget(row), row.GetInt64(5), row.GetInt64(6), row.GetInt64(7), row.GetInt64(8), row.GetString(9), row.Time(10)),
        parameters);

    /// <summary>Finds what a removal affects and, once confirmed, does it in one transaction with the new signature.</summary>
    private async Task<Removal> RunAsync(string action, string? reason, bool confirmed, Func<RegistrySession, Removal> find)
    {
        if (!confirmed)
        {
            return database.Read(find);
        }

        var removal = await targets.ChangeAsync(
            session => find(session).Versions.Select(static version => new TargetChange(TargetChangeKind.Remove, version.Target)).ToArray(),
            session =>
            {
                var found = find(session);
                Apply(session, found, action, reason);
                return found;
            },
            CancellationToken.None).ConfigureAwait(false);

        // Nothing names the files after the commit.
        var kept = new List<string>();
        foreach (var version in removal.Versions)
        {
            var directory = PackagePublisher.VersionDirectory(settings, version.Target.Name, version.Target.Version);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
                // Somebody deleted it by hand.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                kept.Add($"Delete '{directory}' by hand: {exception.Message}");
            }
        }

        return removal with { Notes = [.. removal.Notes, .. kept] };
    }

    private void Apply(RegistrySession session, Removal removal, string action, string? reason)
    {
        var now = clock.GetUtcNow();
        foreach (var version in removal.Versions)
        {
            session.Execute(
                """
                INSERT OR REPLACE INTO removed_versions(package_id, version, sha256, size, published_at, published_by, removed_at, reason)
                SELECT package_id, version, sha256, size, published_at, published_by, $now, $reason FROM versions WHERE id = $id
                """,
                ("$now", now), ("$reason", reason), ("$id", version.Id));
            session.Execute("DELETE FROM readmes WHERE version_id = $id", ("$id", version.Id));
            session.Execute("DELETE FROM dependencies WHERE version_id = $id", ("$id", version.Id));
            session.Execute("DELETE FROM downloads_daily WHERE version_id = $id", ("$id", version.Id));
            session.Execute("DELETE FROM versions WHERE id = $id", ("$id", version.Id));
            PublishQuota.Release(session, version.PublishedBy, version.StoredBytes);
            Record(
                session, now, "version-removed", $"{version.Target.Name} {version.Target.Version}",
                $"by {action} {removal.Subject}; sha256 {version.Target.Sha256}; published by {version.Publisher} on {version.PublishedAt:yyyy-MM-dd}");
        }

        if (removal.Account != 0)
        {
            session.Execute("UPDATE users SET disabled_at = coalesce(disabled_at, $now) WHERE id = $user", ("$now", now), ("$user", removal.Account));
            session.Execute("DELETE FROM sessions WHERE user_id = $user", ("$user", removal.Account));
            session.Execute("DELETE FROM api_keys WHERE user_id = $user", ("$user", removal.Account));
            session.Execute("DELETE FROM owners WHERE user_id = $user", ("$user", removal.Account));
            session.Execute("DELETE FROM invitations WHERE user_id = $user OR invited_by = $user", ("$user", removal.Account));
            session.Execute("DELETE FROM reports WHERE user_id = $user", ("$user", removal.Account));
        }

        foreach (var (id, _) in removal.Blocked)
        {
            session.Execute("UPDATE packages SET removed_at = $now WHERE id = $id", ("$now", now), ("$id", id));
            session.Execute("DELETE FROM owners WHERE package_id = $id", ("$id", id));
            session.Execute("DELETE FROM invitations WHERE package_id = $id", ("$id", id));
            session.Execute("DELETE FROM reports WHERE package_id = $id", ("$id", id));
        }

        foreach (var package in removal.Versions.Select(static version => version.Package)
            .Concat(removal.Blocked.Select(static package => package.Id)).Concat(removal.Left.Select(static package => package.Id)).Distinct())
        {
            PackageManager.Refresh(session, package);
        }

        Record(
            session, now, action, removal.Subject,
            string.Create(CultureInfo.InvariantCulture, $"{removal.Versions.Count} versions, {removal.Blocked.Count} blocked names; reason: {reason ?? "none given"}")
            + string.Concat(removal.Notes.Select(static note => "; " + note)));
    }
}
