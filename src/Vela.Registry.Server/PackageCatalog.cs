using Microsoft.Data.Sqlite;
using Vela.Packages;

namespace Vela.Registry.Server;

internal enum PackageSort
{
    Relevance,
    Downloads,
    Updated,
    Created
}

/// <summary>What a download needs: the row to count and the immutable file.</summary>
internal sealed record PackageFile(long VersionId, string Name, string Version, string Sha256, bool HasIcon, DateTimeOffset PublishedAt);

/// <summary>Read side of the registry: search, details and the restore protocol.</summary>
internal sealed class PackageCatalog(RegistryDatabase database, RegistrySettings settings, TimeProvider clock)
{
    private const string SummaryColumns =
        """
        p.name, v.version, v.title, v.summary, v.authors,
        (SELECT group_concat(u.handle, char(31)) FROM owners o JOIN users u ON u.id = o.user_id WHERE o.package_id = p.id),
        v.tags, v.license, v.kind, v.targets, p.downloads, p.verified, v.prerelease, v.deprecation_reason IS NOT NULL,
        v.has_icon, p.latest_id IS NOT NULL, p.created_at, p.updated_at
        """;

    private const string VersionColumns =
        """
        p.name, v.version, v.title, v.summary, v.description, v.authors,
        (SELECT group_concat(u.handle, char(31)) FROM owners o JOIN users u ON u.id = o.user_id WHERE o.package_id = p.id),
        v.tags, v.license, v.kind, v.targets, v.project_url, v.repository_url, v.release_notes,
        (SELECT content FROM readmes r WHERE r.version_id = v.id), v.published_at,
        (SELECT handle FROM users u WHERE u.id = v.published_by), v.downloads, v.size, v.sha256, v.listed, v.prerelease,
        v.has_icon, v.deprecation_reason, v.deprecation_message, v.alternate_id, v.id
        """;

    public Page<PackageSummary> Search(string? query, string? kind, string? target, bool prerelease, PackageSort sort, int skip, int take)
    {
        var filter = SearchFilter.Create(query, kind, target, prerelease);
        if (filter is null)
        {
            return new Page<PackageSummary>(0, []);
        }

        var pointer = prerelease ? "p.latest_id" : "p.stable_id";
        // The page is chosen from narrow rows first; the wide version rows are joined only for the packages on it.
        var page =
            $"""
            {filter.With(sort)} SELECT {SummaryColumns} FROM (
                SELECT p.id, row_number() OVER (ORDER BY {filter.OrderBy(sort)}) AS position
                FROM packages p {filter.Joins(sort)} WHERE {filter.Where} ORDER BY {filter.OrderBy(sort)} LIMIT $take OFFSET $skip) hit
            JOIN packages p ON p.id = hit.id JOIN versions v ON v.id = {pointer} ORDER BY hit.position
            """;
        return database.Read(session => new Page<PackageSummary>(
            session.Number($"SELECT count(*) FROM packages p WHERE {filter.Where}", filter.Parameters),
            session.All(page, ReadSummary, [.. filter.Parameters, .. filter.OrderParameters(sort), ("$take", take), ("$skip", skip)])));
    }

    public IReadOnlyList<string> Autocomplete(string? query)
    {
        var text = (query ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length is 0 or > VelaPackageName.MaxLength)
        {
            return [];
        }

        // A range on the unique index finds ids that start with the text. The rest are ids that contain it (trigrams need
        // three characters) or, for shorter text, that have a segment starting with it.
        return database.Read(session =>
        {
            var names = session.All(
                "SELECT name FROM packages WHERE name >= $from AND name < $to AND stable_id IS NOT NULL ORDER BY downloads DESC, name LIMIT 10",
                static row => row.GetString(0), ("$from", text), ("$to", text + "\uffff"));
            if (names.Count < 10 && text.Any(char.IsLetterOrDigit))
            {
                var (index, match) = text.Length >= 3 ? ("package_names", SearchFilter.Quote(text)) : ("package_search", $"name : {SearchFilter.Quote(text)}*");
                names.AddRange(session.All(
                    $"""
                    SELECT p.name FROM {index} n JOIN packages p ON p.id = n.rowid
                    WHERE {index} MATCH $match AND p.stable_id IS NOT NULL ORDER BY p.downloads DESC, p.name LIMIT 20
                    """,
                    static row => row.GetString(0), ("$match", match)).Except(names, StringComparer.Ordinal).Take(10 - names.Count).ToArray());
            }

            return names;
        });
    }

    public PackageDetail Detail(string id) => database.Read(session =>
    {
        var name = id.ToLowerInvariant();
        var summary = session.First(
            $"SELECT {SummaryColumns}, p.id, v.id FROM packages p JOIN versions v ON v.id = p.display_id WHERE p.name = $name",
            static row => (Row: ReadSummary(row), Package: row.GetInt64(18), Version: row.GetInt64(19)), ("$name", name));
        if (summary.Row is null)
        {
            throw UnknownPackage(id);
        }

        var versions = session.All(
            "SELECT version, published_at, downloads, prerelease, listed, deprecation_reason IS NOT NULL, size FROM versions WHERE package_id = $id",
            static row => new VersionEntry(row.GetString(0), row.Time(1), row.GetInt64(2), row.GetBoolean(3), row.GetBoolean(4), row.GetBoolean(5), row.GetInt64(6)),
            ("$id", summary.Package));
        var row = summary.Row;
        return new PackageDetail
        {
            Id = row.Id,
            Version = row.Version,
            Title = row.Title,
            Summary = row.Summary,
            Authors = row.Authors,
            Owners = row.Owners,
            Tags = row.Tags,
            License = row.License,
            Kind = row.Kind,
            Targets = row.Targets,
            TotalDownloads = row.TotalDownloads,
            Verified = row.Verified,
            Prerelease = row.Prerelease,
            Deprecated = row.Deprecated,
            HasIcon = row.HasIcon,
            Listed = row.Listed,
            CreatedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt,
            Versions = versions.OrderByDescending(static version => SemVer.Parse(version.Version)).ToArray(),
            Latest = ReadVersion(session, name, row.Version)
        };
    });

    public PackageVersion Version(string id, string version) =>
        database.Read(session => ReadVersion(session, id.ToLowerInvariant(), version));

    public Page<PackageSummary> Dependents(string id, int skip, int take) => database.Read(session =>
    {
        const string From = "FROM dependencies d JOIN packages p ON p.stable_id = d.version_id WHERE d.name = $name";
        var name = id.ToLowerInvariant();
        return new Page<PackageSummary>(
            session.Number("SELECT count(*) " + From, ("$name", name)),
            session.All(
                $"""
                SELECT {SummaryColumns} FROM dependencies d JOIN packages p ON p.stable_id = d.version_id JOIN versions v ON v.id = p.stable_id
                WHERE d.name = $name ORDER BY p.downloads DESC, p.name LIMIT $take OFFSET $skip
                """,
                ReadSummary, ("$name", name), ("$take", take), ("$skip", skip)));
    });

    public DownloadHistory Downloads(string id, int days) => database.Read(session =>
    {
        var package = FindPackage(session, id);
        var from = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber - days + 1;
        return new DownloadHistory(
            session.All(
                """
                SELECT d.day, sum(d.count) FROM versions v JOIN downloads_daily d ON d.version_id = v.id
                WHERE v.package_id = $id AND d.day >= $from GROUP BY d.day ORDER BY d.day
                """,
                static row => new DailyDownloads(RegistryRows.Date(row.GetInt64(0)), row.GetInt64(1)), ("$id", package), ("$from", (long)from)),
            session.All(
                "SELECT version, downloads FROM versions WHERE package_id = $id AND downloads > 0 ORDER BY downloads DESC, version",
                static row => new VersionDownloads(row.GetString(0), row.GetInt64(1)), ("$id", package)));
    });

    public Page<PackageSummary> OwnedBy(long userId) => database.Read(session =>
    {
        var items = session.All(
            $"""
            SELECT {SummaryColumns} FROM owners mine JOIN packages p ON p.id = mine.package_id JOIN versions v ON v.id = p.display_id
            WHERE mine.user_id = $user ORDER BY p.name
            """,
            ReadSummary, ("$user", userId));
        return new Page<PackageSummary>(items.Count, items);
    });

    public StatsResponse Stats() => database.Read(session =>
    {
        var hour = clock.GetUtcNow().ToUnixTimeSeconds() / 3600;
        const string Recent = "SELECT coalesce(sum(count), 0) FROM downloads_hourly WHERE hour > $hour";
        return new StatsResponse(
            session.Number("SELECT count(*) FROM packages WHERE latest_id IS NOT NULL"),
            session.Number("SELECT count(*) FROM versions WHERE listed"),
            session.Number("SELECT count(DISTINCT user_id) FROM owners"),
            session.Number("SELECT coalesce(sum(downloads), 0) FROM packages"),
            session.Number(Recent, ("$hour", hour - 24)),
            session.Number(Recent, ("$hour", hour - (24 * 30))));
    });

    public PackageFile File(string id, string version) => database.Read(session => session.First(
        """
        SELECT v.id, p.name, v.version, v.sha256, v.has_icon, v.published_at
        FROM packages p JOIN versions v ON v.package_id = p.id WHERE p.name = $name AND v.version = $version
        """,
        static row => new PackageFile(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetBoolean(4), row.Time(5)),
        ("$name", id.ToLowerInvariant()), ("$version", version))) ?? throw UnknownPackage(id);

    /// <summary>The listed versions in ascending precedence; only clients that opted out of signatures read this.</summary>
    public RestoreIndex RestoreIndex(string id) => database.Read(session =>
    {
        var package = FindPackage(session, id);
        return new RestoreIndex(id.ToLowerInvariant(), ListedVersions(session, package).Order().Select(static version => version.ToString()).ToArray());
    });

    public RestoreManifest RestoreManifest(string id, string version) => database.Read(session =>
    {
        var file = session.First(
            "SELECT v.id, p.name, v.version, v.kind FROM packages p JOIN versions v ON v.package_id = p.id WHERE p.name = $name AND v.version = $version",
            static row => (Id: row.GetInt64(0), Name: row.GetString(1), Version: row.GetString(2), Kind: row.GetString(3)),
            ("$name", id.ToLowerInvariant()), ("$version", version));
        return file.Name is null
            ? throw UnknownPackage(id)
            : new RestoreManifest(file.Name, file.Version, RestoreKind(file.Kind), session.All(
                "SELECT name, range FROM dependencies WHERE version_id = $id ORDER BY name",
                static row => KeyValuePair.Create(row.GetString(0), row.GetString(1)), ("$id", file.Id)).ToDictionary());
    });

    /// <summary>The CLI's search: the same ranking as the site, with every listed version of each package.</summary>
    public RestoreSearchPage RestoreSearch(string? query, int skip, int take)
    {
        var page = Search(query, null, null, prerelease: true, PackageSort.Relevance, skip, take);
        return database.Read(session => new RestoreSearchPage(page.Total, page.Items.Select(item =>
        {
            var versions = ListedVersions(session, FindPackage(session, item.Id)).OrderDescending().ToArray();
            var newest = versions.FirstOrDefault(static version => !version.IsPrerelease) ?? versions.FirstOrDefault();
            return new RestoreSearchResult(
                item.Id, newest?.ToString() ?? item.Version, RestoreKind(item.Kind), versions.Select(static version => version.ToString()).ToArray());
        }).ToArray()));
    }

    internal static RegistryProblem UnknownPackage(string id) => RegistryProblem.NotFound($"There is no package or version '{id}'.");

    internal static long FindPackage(RegistrySession session, string id) =>
        session.Number("SELECT id FROM packages WHERE name = $name AND removed_at IS NULL", ("$name", id.ToLowerInvariant())) is var found and > 0
            ? found
            : throw UnknownPackage(id);

    /// <summary>The kind spelling of the original restore protocol, which existing clients parse.</summary>
    internal static string RestoreKind(string kind) => kind switch
    {
        "application" => nameof(VelaPackageKind.Application),
        "source-library" => nameof(VelaPackageKind.SourceLibrary),
        _ => nameof(VelaPackageKind.Library)
    };

    private static List<SemVer> ListedVersions(RegistrySession session, long package) => session.All(
        "SELECT version FROM versions WHERE package_id = $id AND listed", static row => SemVer.Parse(row.GetString(0)), ("$id", package));

    private PackageVersion ReadVersion(RegistrySession session, string name, string version)
    {
        var found = session.First(
            $"SELECT {VersionColumns} FROM packages p JOIN versions v ON v.package_id = p.id WHERE p.name = $name AND v.version = $version",
            row => (Id: row.GetInt64(26), Version: new PackageVersion
            {
                Id = row.GetString(0),
                Version = row.GetString(1),
                Title = row.Text(2),
                Summary = row.Text(3),
                Description = row.Text(4),
                Authors = row.Items(5),
                Owners = row.Items(6),
                Tags = row.Items(7),
                License = row.Text(8),
                Kind = row.GetString(9),
                Targets = row.Items(10),
                ProjectUrl = row.Text(11),
                RepositoryUrl = row.Text(12),
                ReleaseNotes = row.Text(13),
                Readme = row.Text(14),
                Dependencies = [],
                PublishedAt = row.Time(15),
                PublishedBy = row.GetString(16),
                Downloads = row.GetInt64(17),
                Size = row.GetInt64(18),
                Sha256 = row.GetString(19),
                Listed = row.GetBoolean(20),
                Prerelease = row.GetBoolean(21),
                HasIcon = row.GetBoolean(22),
                Deprecation = row.IsDBNull(23) ? null : new DeprecationInfo(row.GetString(23), row.Text(24), row.Text(25)),
                DownloadUrl = $"{settings.PublicUrl}/api/v1/packages/{row.GetString(0)}/{row.GetString(1)}/download"
            }),
            ("$name", name), ("$version", version));
        return found.Version is null
            ? throw UnknownPackage($"{name} {version}")
            : found.Version with
            {
                Dependencies = session.All(
                    "SELECT name, range FROM dependencies WHERE version_id = $id ORDER BY name",
                    static row => new DependencyEntry(row.GetString(0), row.GetString(1)), ("$id", found.Id))
            };
    }

    private static PackageSummary ReadSummary(SqliteDataReader row) => new()
    {
        Id = row.GetString(0),
        Version = row.GetString(1),
        Title = row.Text(2),
        Summary = row.Text(3),
        Authors = row.Items(4),
        Owners = row.Items(5),
        Tags = row.Items(6),
        License = row.Text(7),
        Kind = row.GetString(8),
        Targets = row.Items(9),
        TotalDownloads = row.GetInt64(10),
        Verified = row.GetBoolean(11),
        Prerelease = row.GetBoolean(12),
        Deprecated = row.GetBoolean(13),
        HasIcon = row.GetBoolean(14),
        Listed = row.GetBoolean(15),
        CreatedAt = row.Time(16),
        UpdatedAt = row.Time(17)
    };
}
