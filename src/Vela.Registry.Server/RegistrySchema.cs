namespace Vela.Registry.Server;

/// <summary>Creates and upgrades the schema; <c>PRAGMA user_version</c> holds the number of applied steps.</summary>
internal static class RegistrySchema
{
    // Times are Unix milliseconds; days and hours are whole days and hours. Append new steps, never edit applied ones.
    private static readonly string[] Steps =
    [
        """
        CREATE TABLE users(
            id INTEGER PRIMARY KEY,
            handle TEXT NOT NULL UNIQUE,
            email TEXT NOT NULL UNIQUE,
            password_hash TEXT NOT NULL,
            display_name TEXT, bio TEXT, website TEXT,
            is_admin INTEGER NOT NULL DEFAULT 0,
            totp_secret TEXT,
            totp_enabled INTEGER NOT NULL DEFAULT 0,
            totp_last_step INTEGER NOT NULL DEFAULT 0,
            created_at INTEGER NOT NULL);
        CREATE TABLE recovery_codes(
            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            hash BLOB NOT NULL,
            PRIMARY KEY(user_id, hash)) WITHOUT ROWID;
        CREATE TABLE sessions(
            hash BLOB PRIMARY KEY,
            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            created_at INTEGER NOT NULL,
            expires_at INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX ix_sessions_user ON sessions(user_id);
        CREATE INDEX ix_sessions_expiry ON sessions(expires_at);
        CREATE TABLE api_keys(
            id TEXT PRIMARY KEY,
            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            hash BLOB NOT NULL UNIQUE,
            scopes TEXT NOT NULL,
            pattern TEXT NOT NULL,
            created_at INTEGER NOT NULL,
            expires_at INTEGER NOT NULL,
            last_used_at INTEGER) WITHOUT ROWID;
        CREATE INDEX ix_api_keys_user ON api_keys(user_id);

        CREATE TABLE packages(
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            kind TEXT NOT NULL DEFAULT '',
            verified INTEGER NOT NULL DEFAULT 0,
            downloads INTEGER NOT NULL DEFAULT 0,
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL,
            stable_id INTEGER,   -- highest listed stable version
            latest_id INTEGER,   -- highest listed version, prereleases included
            display_id INTEGER); -- stable_id, else latest_id, else the highest unlisted version
        CREATE INDEX ix_stable_downloads ON packages(downloads DESC, name) WHERE stable_id IS NOT NULL;
        CREATE INDEX ix_stable_updated ON packages(updated_at DESC, name) WHERE stable_id IS NOT NULL;
        CREATE INDEX ix_stable_created ON packages(created_at DESC, name) WHERE stable_id IS NOT NULL;
        CREATE INDEX ix_latest_downloads ON packages(downloads DESC, name) WHERE latest_id IS NOT NULL;
        CREATE INDEX ix_latest_updated ON packages(updated_at DESC, name) WHERE latest_id IS NOT NULL;
        CREATE INDEX ix_latest_created ON packages(created_at DESC, name) WHERE latest_id IS NOT NULL;
        CREATE TABLE versions(
            id INTEGER PRIMARY KEY,
            package_id INTEGER NOT NULL REFERENCES packages(id),
            version TEXT NOT NULL COLLATE NOCASE,
            prerelease INTEGER NOT NULL,
            kind TEXT NOT NULL,
            title TEXT, summary TEXT, description TEXT,
            authors TEXT NOT NULL, license TEXT, tags TEXT NOT NULL, targets TEXT NOT NULL,
            project_url TEXT, repository_url TEXT, release_notes TEXT,
            has_icon INTEGER NOT NULL,
            size INTEGER NOT NULL,
            sha256 TEXT NOT NULL,
            listed INTEGER NOT NULL DEFAULT 1,
            deprecation_reason TEXT, deprecation_message TEXT, alternate_id TEXT,
            downloads INTEGER NOT NULL DEFAULT 0,
            published_at INTEGER NOT NULL,
            published_by INTEGER NOT NULL REFERENCES users(id),
            UNIQUE(package_id, version));
        CREATE TABLE readmes(version_id INTEGER PRIMARY KEY REFERENCES versions(id), content TEXT NOT NULL);
        CREATE TABLE dependencies(
            version_id INTEGER NOT NULL REFERENCES versions(id),
            name TEXT NOT NULL,
            range TEXT NOT NULL,
            PRIMARY KEY(version_id, name)) WITHOUT ROWID;
        CREATE INDEX ix_dependencies_name ON dependencies(name, version_id);
        CREATE TABLE owners(
            package_id INTEGER NOT NULL REFERENCES packages(id),
            user_id INTEGER NOT NULL REFERENCES users(id),
            PRIMARY KEY(package_id, user_id)) WITHOUT ROWID;
        CREATE INDEX ix_owners_user ON owners(user_id, package_id);
        CREATE TABLE invitations(
            package_id INTEGER NOT NULL REFERENCES packages(id),
            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            invited_by INTEGER NOT NULL REFERENCES users(id),
            created_at INTEGER NOT NULL,
            PRIMARY KEY(user_id, package_id)) WITHOUT ROWID;
        CREATE TABLE package_tags(
            tag TEXT NOT NULL, package_id INTEGER NOT NULL REFERENCES packages(id), PRIMARY KEY(tag, package_id)) WITHOUT ROWID;
        CREATE INDEX ix_package_tags_package ON package_tags(package_id);
        CREATE TABLE package_targets(
            target TEXT NOT NULL, package_id INTEGER NOT NULL REFERENCES packages(id), PRIMARY KEY(package_id, target)) WITHOUT ROWID;
        CREATE TABLE prefixes(prefix TEXT PRIMARY KEY, user_id INTEGER NOT NULL REFERENCES users(id)) WITHOUT ROWID;
        CREATE TABLE reports(
            id INTEGER PRIMARY KEY,
            package_id INTEGER NOT NULL REFERENCES packages(id),
            user_id INTEGER NOT NULL REFERENCES users(id),
            reason TEXT NOT NULL,
            message TEXT NOT NULL,
            created_at INTEGER NOT NULL);
        CREATE TABLE downloads_daily(
            version_id INTEGER NOT NULL REFERENCES versions(id),
            day INTEGER NOT NULL,
            count INTEGER NOT NULL,
            PRIMARY KEY(version_id, day)) WITHOUT ROWID;
        CREATE TABLE downloads_hourly(hour INTEGER PRIMARY KEY, count INTEGER NOT NULL);
        CREATE VIRTUAL TABLE package_search USING fts5(
            name, title, tags, authors, owners, summary, description,
            tokenize = "unicode61 remove_diacritics 2", prefix = '2 3');
        CREATE VIRTUAL TABLE package_names USING fts5(name, tokenize = 'trigram');
        CREATE TABLE tuf_targets(
            id INTEGER PRIMARY KEY CHECK(id = 1),
            version INTEGER NOT NULL,
            expires_at INTEGER NOT NULL,
            key_id TEXT NOT NULL,
            content BLOB NOT NULL);
        """,

        // Invitations of owners who were removed before removing an owner withdrew them.
        """
        DELETE FROM invitations WHERE NOT EXISTS (
            SELECT 1 FROM owners o WHERE o.package_id = invitations.package_id AND o.user_id = invitations.invited_by);
        """,

        // When the session last proved that it knows the password.
        "ALTER TABLE sessions ADD COLUMN confirmed_at INTEGER NOT NULL DEFAULT 0;",

        // Quotas, removals, and signatures without a second copy of the signed list.
        """
        ALTER TABLE users ADD COLUMN disabled_at INTEGER;
        ALTER TABLE packages ADD COLUMN removed_at INTEGER; -- set when an operator removed it: its name stays blocked
        ALTER TABLE versions ADD COLUMN stored INTEGER NOT NULL DEFAULT 0; -- archive, icon and texts, in bytes
        UPDATE versions SET stored = size + coalesce((SELECT length(CAST(content AS BLOB)) FROM readmes r WHERE r.version_id = versions.id), 0);
        CREATE INDEX ix_versions_publisher ON versions(published_by);
        CREATE TABLE usage(
            user_id INTEGER PRIMARY KEY, -- 0 counts every account
            day INTEGER NOT NULL,        -- the day of the next three; another day means zero
            versions INTEGER NOT NULL,
            packages INTEGER NOT NULL,
            bytes INTEGER NOT NULL,
            total_bytes INTEGER NOT NULL);
        INSERT INTO usage SELECT published_by, 0, 0, 0, 0, sum(stored) FROM versions GROUP BY published_by;
        INSERT INTO usage SELECT 0, 0, 0, 0, 0, coalesce(sum(stored), 0) FROM versions;
        CREATE TABLE account_limits( -- NULL is the limit of the configuration
            user_id INTEGER PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
            versions_per_day INTEGER, packages_per_day INTEGER, bytes_per_day INTEGER, total_bytes INTEGER);
        CREATE TABLE removed_versions(
            package_id INTEGER NOT NULL REFERENCES packages(id),
            version TEXT NOT NULL COLLATE NOCASE,
            sha256 TEXT NOT NULL,
            size INTEGER NOT NULL,
            published_at INTEGER NOT NULL,
            published_by INTEGER NOT NULL REFERENCES users(id),
            removed_at INTEGER NOT NULL,
            reason TEXT,
            PRIMARY KEY(package_id, version)) WITHOUT ROWID;
        CREATE TABLE audit_log(
            id INTEGER PRIMARY KEY, at INTEGER NOT NULL, action TEXT NOT NULL, subject TEXT NOT NULL, detail TEXT NOT NULL);
        ALTER TABLE tuf_targets ADD COLUMN signature TEXT NOT NULL DEFAULT '';
        ALTER TABLE tuf_targets DROP COLUMN content;
        """,

        // Grows when the password or two-factor authentication changes, so that a sign-in that began before does not count.
        "ALTER TABLE users ADD COLUMN credentials_version INTEGER NOT NULL DEFAULT 0;",

        // Sessions last 30 days at most, also the ones from before that limit.
        "UPDATE sessions SET expires_at = min(expires_at, created_at + 2592000000);",

        // What names have in common when only their separators differ. It is not unique, because older names and imports can match.
        """
        ALTER TABLE packages ADD COLUMN folded TEXT NOT NULL DEFAULT '';
        ALTER TABLE prefixes ADD COLUMN folded TEXT NOT NULL DEFAULT '';
        UPDATE packages SET folded = fold_name(name);
        UPDATE prefixes SET folded = fold_name(prefix);
        CREATE INDEX ix_packages_folded ON packages(folded);
        CREATE INDEX ix_prefixes_folded ON prefixes(folded);
        """,

        // Reports have a limit for each account, an age, and end with their package.
        """
        CREATE INDEX ix_reports_user ON reports(user_id, package_id);
        CREATE INDEX ix_reports_package ON reports(package_id);
        CREATE INDEX ix_reports_created ON reports(created_at);
        """
    ];

    public static void Migrate(RegistrySession session) => Migrate(session, Steps.Length);

    /// <summary>Applies the steps up to <paramref name="target"/>; tests create the database of an older version with it.</summary>
    internal static void Migrate(RegistrySession session, int target)
    {
        session.Connection.CreateFunction<string, string>("fold_name", SimilarNames.Fold, isDeterministic: true);
        session.Execute("BEGIN IMMEDIATE");
        var applied = (int)session.Number("PRAGMA user_version");
        if (applied > Steps.Length)
        {
            throw new InvalidOperationException("The registry database was written by a newer version of vela-registry.");
        }

        for (; applied < target; applied++)
        {
            session.Execute(Steps[applied]);
            session.Execute($"PRAGMA user_version = {applied + 1}");
        }

        session.Execute("COMMIT");
    }
}
