using System.Buffers;
using System.Security.Cryptography;
using Vela.Packages;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>A validated upload waiting to be published. Disposing it removes what publication did not move.</summary>
internal sealed class StagedPackage(string directory, long size, string sha256, VelaInspectedPackage package) : IDisposable
{
    public string Directory { get; } = directory;

    public long Size { get; } = size;

    public string Sha256 { get; } = sha256;

    public VelaInspectedPackage Package { get; } = package;

    public string Name => Package.Manifest.Name;

    public string Version => Package.Manifest.Version;

    public void Dispose()
    {
        if (System.IO.Directory.Exists(Directory))
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}

/// <summary>Receives archives and publishes them: files, rows and signed metadata become visible together.</summary>
internal sealed class PackagePublisher(
    RegistryDatabase database, TargetsPublisher targets, RegistrySettings settings, TimeProvider clock)
{
    public const string ArchiveFile = "package.vpkg";
    public const string IconFile = "icon.png";
    private const string ImportPrefix = "import-";
    private const int MaxVersionLength = 64;
    private const int BufferSize = 81_920;

    public static string VersionDirectory(RegistrySettings settings, string name, string version) =>
        Path.Combine(settings.PackagesPath, name, version);

    /// <summary>
    /// Removes what uploads left behind when the server stopped without warning. An import runs in another process, perhaps
    /// at this moment, so only its files from before yesterday are removed.
    /// </summary>
    public static void EmptyUploads(RegistrySettings settings, DateTimeOffset now)
    {
        foreach (var entry in new DirectoryInfo(settings.UploadsPath).EnumerateFileSystemInfos())
        {
            if (entry.Name.StartsWith(ImportPrefix, StringComparison.Ordinal) && now - entry.LastWriteTimeUtc < TimeSpan.FromDays(1))
            {
                continue;
            }

            try
            {
                if (entry is DirectoryInfo directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another process may be using or removing it. The next start tries again.
            }
        }
    }

    /// <summary>Streams an archive to disk while hashing and counting it, then validates it. Nothing is published yet.</summary>
    /// <param name="content">The archive.</param>
    /// <param name="legacyArchive">Whether the archive may lack <c>vpkg.json</c>.</param>
    /// <param name="cancellationToken">Stops receiving.</param>
    /// <param name="import">Whether an administration command stages it, so that a server that starts leaves it alone.</param>
    public async Task<StagedPackage> StageAsync(Stream content, bool legacyArchive, CancellationToken cancellationToken, bool import = false)
    {
        var directory = Path.Combine(settings.UploadsPath, (import ? ImportPrefix : string.Empty) + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, ArchiveFile);
            var (size, sha256) = await ReceiveAsync(content, path, cancellationToken).ConfigureAwait(false);
            var package = Inspect(path, settings, legacyArchive);
            if (package.Icon is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(directory, IconFile), package.Icon, cancellationToken).ConfigureAwait(false);
            }

            return new StagedPackage(directory, size, sha256, package);
        }
        catch
        {
            Directory.Delete(directory, recursive: true);
            throw;
        }
    }

    /// <summary>Validates an archive as this registry accepts it.</summary>
    public static VelaInspectedPackage Inspect(string path, RegistrySettings settings, bool legacyArchive) =>
        Inspect(path, settings.MaxExpandedBytes, settings.MaxArchiveEntries, legacyArchive, settings.SourceUrl);

    /// <summary>Validates an archive for the registry whose source URL is <paramref name="sourceUrl"/>.</summary>
    public static VelaInspectedPackage Inspect(string path, long maxExpandedBytes, int maxEntries, bool legacyArchive, string sourceUrl)
    {
        VelaInspectedPackage package;
        try
        {
            package = VelaPackageArchiveInspector.Inspect(path, maxExpandedBytes, maxEntries, requireFileList: !legacyArchive);
        }
        catch (Exception exception) when (exception is InvalidDataException or VelaDependencyArchiveException)
        {
            throw RegistryProblem.InvalidPackage(exception.Message);
        }

        var (name, version) = (package.Manifest.Name, package.Manifest.Version);
        if (name.Any(char.IsAsciiLetterUpper) || name == "autocomplete")
        {
            throw RegistryProblem.InvalidPackage($"'{name}' cannot be a package id here: ids are lower case and 'autocomplete' is reserved.");
        }

        if (version.Length > MaxVersionLength || SemVer.Parse(version).ToString() != version)
        {
            throw RegistryProblem.InvalidPackage($"Version '{version}' must have at most {MaxVersionLength} characters and no build metadata ('+...').");
        }

        foreach (var (dependency, spec) in package.Dependencies)
        {
            if (spec.Path is not null)
            {
                throw RegistryProblem.InvalidPackage($"Dependency '{dependency}' is a local path. Publish it and depend on its version.");
            }

            if (spec.Source is not null
                && (!Uri.TryCreate(spec.Source, UriKind.Absolute, out var source)
                    || TufTrustStore.NormalizeSource(source) != TufTrustStore.NormalizeSource(new Uri(sourceUrl))))
            {
                throw RegistryProblem.InvalidPackage($"Dependency '{dependency}' comes from another source. Published packages depend only on packages of this registry.");
            }
        }

        return package;
    }

    public async Task PublishAsync(Caller caller, StagedPackage package, CancellationToken cancellationToken)
    {
        // From here on the outcome must be known: a client that disconnects does not abort the commit.
        cancellationToken.ThrowIfCancellationRequested();
        await database.WriteAsync(session =>
        {
            Add(session, caller, package);
            targets.Sign(session);
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Publishes many archives in one transaction with one signature and skips existing versions.</summary>
    /// <returns>The published packages.</returns>
    public Task<IReadOnlyList<StagedPackage>> ImportAsync(Caller owner, IReadOnlyList<StagedPackage> batch) =>
        database.WriteAsync<IReadOnlyList<StagedPackage>>(session =>
        {
            var added = new List<StagedPackage>(batch.Count);
            foreach (var package in batch)
            {
                if (!session.Exists(
                    "SELECT 1 FROM versions v JOIN packages p ON p.id = v.package_id WHERE p.name = $name AND v.version = $version",
                    ("$name", package.Name), ("$version", package.Version)))
                {
                    Add(session, owner, package);
                    added.Add(package);
                }
            }

            if (added.Count != 0)
            {
                targets.Sign(session);
            }

            return added;
        });

    /// <summary>Authorizes and adds one version inside the caller's transaction.</summary>
    private void Add(RegistrySession session, Caller caller, StagedPackage staged)
    {
        var (manifest, metadata) = (staged.Package.Manifest, staged.Package.Manifest.Metadata);
        var now = clock.GetUtcNow();
        var id = session.Number("SELECT id FROM packages WHERE name = $name", ("$name", manifest.Name));
        if (id == 0)
        {
            caller.EnsureScope(ApiKeyGrant.PushNew, manifest.Name);
            PackageManager.EnsurePrefixAllows(session, caller, manifest.Name);
            id = session.Insert(
                "INSERT INTO packages(name, created_at, updated_at) VALUES($name, $now, $now)", ("$name", manifest.Name), ("$now", now));
            session.Execute("INSERT INTO owners(package_id, user_id) VALUES($package, $user)", ("$package", id), ("$user", caller.UserId));
            session.Execute("INSERT INTO package_names(rowid, name) VALUES($id, $name)", ("$id", id), ("$name", manifest.Name));
        }
        else
        {
            PackageManager.EnsureOwner(session, caller, id, manifest.Name);
            caller.EnsureScope(ApiKeyGrant.PushVersion, manifest.Name);
            if (session.Exists("SELECT 1 FROM versions WHERE package_id = $id AND version = $version", ("$id", id), ("$version", manifest.Version)))
            {
                throw RegistryProblem.Conflict("version_exists", $"'{manifest.Name}' {manifest.Version} is already published, and versions are immutable. Increase the version.");
            }
        }

        var versionId = session.Insert(
            """
            INSERT INTO versions(package_id, version, prerelease, kind, title, summary, description, authors, license, tags, targets,
                project_url, repository_url, release_notes, has_icon, size, sha256, published_at, published_by)
            VALUES($package, $version, $prerelease, $kind, $title, $summary, $description, $authors, $license, $tags, $targets,
                $project, $repository, $notes, $icon, $size, $sha256, $now, $user)
            """,
            ("$package", id), ("$version", manifest.Version), ("$prerelease", SemVer.Parse(manifest.Version).IsPrerelease),
            ("$kind", FormatKind(manifest.Kind)), ("$title", metadata.Title), ("$summary", metadata.Summary), ("$description", metadata.Description),
            ("$authors", RegistryRows.Join(metadata.Authors)), ("$license", metadata.License), ("$tags", RegistryRows.Join(metadata.Tags)),
            ("$targets", RegistryRows.Join(metadata.Targets)), ("$project", metadata.ProjectUrl), ("$repository", metadata.RepositoryUrl),
            ("$notes", metadata.ReleaseNotes), ("$icon", staged.Package.Icon is not null), ("$size", staged.Size), ("$sha256", staged.Sha256),
            ("$now", now), ("$user", caller.UserId));
        if (staged.Package.Readme is not null)
        {
            session.Execute("INSERT INTO readmes(version_id, content) VALUES($id, $content)", ("$id", versionId), ("$content", staged.Package.Readme));
        }

        foreach (var (name, spec) in staged.Package.Dependencies)
        {
            session.Execute(
                "INSERT INTO dependencies(version_id, name, range) VALUES($id, $name, $range) ON CONFLICT DO NOTHING",
                ("$id", versionId), ("$name", name.ToLowerInvariant()), ("$range", spec.VersionRange));
        }

        session.Execute("UPDATE packages SET updated_at = $now WHERE id = $id", ("$now", now), ("$id", id));
        PackageManager.Refresh(session, id);

        // The files go last and before the commit. If the commit then fails, they are an orphan that no row names, and
        // the next publication of the same version replaces it.
        var destination = VersionDirectory(settings, manifest.Name, manifest.Version);
        if (Directory.Exists(destination))
        {
            Directory.Delete(destination, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(staged.Directory, destination);
    }

    internal static string FormatKind(VelaPackageKind kind) => kind switch
    {
        VelaPackageKind.Application => "application",
        VelaPackageKind.SourceLibrary => "source-library",
        _ => "library"
    };

    private async Task<(long Size, string Sha256)> ReceiveAsync(Stream content, string path, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            BufferSize = 0,
            Options = FileOptions.Asynchronous
        });
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long size = 0;
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                size += read;
                if (size > settings.MaxPackageBytes)
                {
                    throw TooLarge(settings);
                }

                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            // The database commit is durable, so the archive it refers to must be on the disk before it.
            file.Flush(flushToDisk: true);
            return (size, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static RegistryProblem TooLarge(RegistrySettings settings) => new(
        StatusCodes.Status413PayloadTooLarge, "package_too_large", $"The archive is larger than {settings.MaxPackageBytes} bytes.");
}
