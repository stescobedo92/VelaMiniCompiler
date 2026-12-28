using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Packages;

/// <summary>What is recorded next to a copy of a package about where it came from.</summary>
/// <param name="Source">The registry, or <see cref="VelaPackageCache.UnsignedMarkerPrefix"/> and the registry when nothing was verified.</param>
/// <param name="ArchiveSha256">The SHA-256 of its archive in lower case, or <see langword="null"/> when it is not known.</param>
/// <param name="TrustAnchor">
/// The fingerprint of the root that the trust in the registry started with, or <see langword="null"/> for an unsigned copy and
/// for those of older versions of vela.
/// </param>
internal sealed record VelaCopyOrigin(string Source, string? ArchiveSha256, string? TrustAnchor);

/// <summary>Content-addressed on-disk cache for restored package trees.</summary>
public sealed class VelaPackageCache
{
    // Written inside a staged tree before it is moved into place, so the marker and the content it vouches
    // for always appear together. A marker copied from the source tree is never trusted.
    internal const string VerifiedMarkerFileName = ".vela-verified";
    internal const string UnsignedMarkerPrefix = "unsigned:";

    // The SHA-256 of the archive that the tree was extracted from, and after a space the fingerprint of the first root of a signed
    // registry. It is empty for a tree that came from a directory. It has its own file because older versions of vela compare
    // the whole text of the other marker.
    internal const string ArchiveMarkerFileName = ".vela-archive";

    private const int MaxMarkerBytes = 4096;
    private const int MaxPlaceAttempts = 5;

    /// <summary>Environment variable that overrides the default cache root.</summary>
    public const string CacheDirectoryVariable = "VELA_CACHE_DIR";

    /// <summary>Initializes a cache at the default user profile location, or at <see cref="CacheDirectoryVariable"/> when set.</summary>
    public VelaPackageCache()
        : this(Environment.GetEnvironmentVariable(CacheDirectoryVariable) is { Length: > 0 } overrideRoot
            ? overrideRoot
            : Path.Combine(VelaUserDirectory.Location, "cache"))
    {
    }

    /// <summary>Initializes a cache at an explicit root directory.</summary>
    public VelaPackageCache(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    /// <summary>Gets the cache root directory.</summary>
    public string RootDirectory { get; }

    /// <summary>Gets how long a command waits for another one that replaces a copy.</summary>
    internal TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets an isolated cache for an absolute registry URI.</summary>
    /// <remarks>
    /// Registry-scoped entries live below <c>registries/&lt;sha256&gt;</c>, so the same package version served by
    /// different registries can coexist. URI path case and trailing slashes are preserved because they can select
    /// different HTTP resources.
    /// </remarks>
    public VelaPackageCache ForRegistry(Uri registryUri)
    {
        ArgumentNullException.ThrowIfNull(registryUri);
        if (!registryUri.IsAbsoluteUri)
        {
            throw new ArgumentException("A registry URI must be absolute.", nameof(registryUri));
        }

        var sourceHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(registryUri.AbsoluteUri)));
        return new VelaPackageCache(Path.Combine(RootDirectory, "registries", sourceHash)) { LockTimeout = LockTimeout };
    }

    /// <summary>Gets the extracted package directory for <paramref name="name"/> at <paramref name="version"/>.</summary>
    /// <exception cref="ArgumentException">The name or version is not a safe path segment.</exception>
    public string GetPackagePath(string name, string version)
    {
        VelaPackageName.ThrowIfInvalid(name);
        VelaPackageName.ThrowIfInvalidVersion(version);
        return Path.Combine(RootDirectory, "packages", name, version);
    }

    /// <summary>Gets the cached archive path for <paramref name="name"/> at <paramref name="version"/>.</summary>
    /// <exception cref="ArgumentException">The name or version is not a safe path segment.</exception>
    public string GetArchivePath(string name, string version)
    {
        VelaPackageName.ThrowIfInvalid(name);
        VelaPackageName.ThrowIfInvalidVersion(version);
        return Path.Combine(RootDirectory, "archives", name, $"{version}{VelaDependencyArchive.Extension}");
    }

    /// <summary>Stores an extracted package tree, replacing any previous copy.</summary>
    /// <remarks>
    /// The tree is copied into a sibling staging directory and moved into place, so readers never observe a
    /// partially written or partially deleted package.
    /// </remarks>
    public string StoreExtracted(string name, string version, string sourceDirectory) =>
        StoreExtracted(name, version, sourceDirectory, verifiedSource: null);

    /// <summary>Stores a downloaded archive in the cache.</summary>
    public string StoreArchive(string name, string version, string sourceArchivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceArchivePath);
        var destination = GetArchivePath(name, version);
        var parent = Path.GetDirectoryName(destination)!;
        EnsureInsideCache(parent);
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".staging-{Guid.NewGuid():N}{VelaDependencyArchive.Extension}");
        try
        {
            File.Copy(sourceArchivePath, staging, overwrite: false);
            File.Move(staging, destination, overwrite: true);
            return destination;
        }
        finally
        {
            File.Delete(staging);
        }
    }

    /// <summary>Returns whether an extracted package already exists in the cache.</summary>
    public bool HasExtracted(string name, string version)
    {
        var path = GetPackagePath(name, version);
        return File.Exists(Path.Combine(path, "vela.toml"));
    }

    /// <summary>Lists the extracted versions cached for <paramref name="name"/>, newest first.</summary>
    public IReadOnlyList<string> GetCachedVersions(string name)
    {
        VelaPackageName.ThrowIfInvalid(name);
        var packageRoot = Path.Combine(RootDirectory, "packages", name);
        if (!Directory.Exists(packageRoot))
        {
            return [];
        }

        return Directory.EnumerateDirectories(packageRoot)
            .Select(Path.GetFileName)
            .Where(static version => !string.IsNullOrWhiteSpace(version))
            .Select(version => (Text: version!, Parsed: SemVer.TryParse(version!, out var parsed) ? parsed : null))
            .Where(candidate => candidate.Parsed is not null && HasExtracted(name, candidate.Text))
            .OrderByDescending(candidate => candidate.Parsed)
            .Select(candidate => candidate.Text)
            .ToArray();
    }

    /// <summary>
    /// Finds the newest extracted version of <paramref name="name"/> satisfying <paramref name="versionRange"/>.
    /// </summary>
    /// <returns>The extracted package directory, or <see langword="null"/> when no cached version satisfies the range.</returns>
    public string? FindExtracted(string name, string versionRange) => FindExtracted(name, versionRange, requiredVerifiedSource: null);

    /// <summary>
    /// Finds the newest extracted version satisfying a range whose cached copy was TUF-verified against
    /// <paramref name="requiredVerifiedSource"/>. An explicitly allowed unsigned restore
    /// (<see cref="VelaRestoreOptions.AllowUnsignedVariable"/>) also matches copies recorded with unsigned
    /// provenance for that same source. Markerless legacy copies never satisfy a source requirement.
    /// </summary>
    /// <returns>The extracted package directory, or <see langword="null"/> when no acceptable cached version satisfies the range.</returns>
    public string? FindExtracted(string name, string versionRange, Uri? requiredVerifiedSource) =>
        FindExtracted(name, new VelaVersionRanges(versionRange), requiredVerifiedSource);

    /// <summary>Finds the newest extracted version that satisfies several ranges, as the other overload does for one.</summary>
    /// <returns>The extracted package directory, or <see langword="null"/> when no acceptable cached version satisfies them.</returns>
    public string? FindExtracted(string name, VelaVersionRanges versions, Uri? requiredVerifiedSource)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var requiredMarker = requiredVerifiedSource is not null
            ? Tuf.TufTrustStore.NormalizeSource(requiredVerifiedSource)
            : null;
        foreach (var version in GetCachedVersions(name))
        {
            if (requiredMarker is not null && !IsAcceptableMarker(ReadVerifiedSource(name, version), requiredMarker))
            {
                continue;
            }

            if (SemVer.TryParse(version, out var parsed) && versions.Accept(parsed))
            {
                return GetPackagePath(name, version);
            }
        }

        return null;
    }

    private static bool IsAcceptableMarker(string? marker, string requiredMarker)
    {
        if (string.Equals(marker, requiredMarker, StringComparison.Ordinal))
        {
            return true;
        }

        if (!AllowsUnsigned())
        {
            return false;
        }

        return string.Equals(marker, UnsignedMarkerPrefix + requiredMarker, StringComparison.Ordinal);
    }

    private static bool AllowsUnsigned()
    {
        var value = Environment.GetEnvironmentVariable(VelaRestoreOptions.AllowUnsignedVariable)?.Trim();
        return value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Stores a tree that has no archive and records where it came from.</summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The package version.</param>
    /// <param name="sourceDirectory">The tree to copy.</param>
    /// <param name="verifiedSource">The registry whose signed metadata verified it, if any.</param>
    /// <param name="cancellationToken">Stops waiting for another command that replaces a copy.</param>
    internal string StoreExtracted(string name, string version, string sourceDirectory, string? verifiedSource, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        var destination = GetPackagePath(name, version);
        var parent = Path.GetDirectoryName(destination)!;
        EnsureInsideCache(parent);
        Directory.CreateDirectory(parent);

        var staging = Path.Combine(parent, $".staging-{Guid.NewGuid():N}");
        try
        {
            CopyDirectory(sourceDirectory, staging);
            Place(name, version, staging, verifiedSource is null ? null : new VelaCopyOrigin(verifiedSource, ArchiveSha256: null, TrustAnchor: null), cancellationToken);
        }
        finally
        {
            DeleteInsideCache(staging);
        }

        return destination;
    }

    /// <summary>Extracts a verified archive as the copy of a version, and keeps the archive to check that copy later.</summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The package version.</param>
    /// <param name="archivePath">The archive; it may be the one that the cache has already.</param>
    /// <param name="origin">What to record about it. The hash has to be the one of the archive.</param>
    /// <param name="cancellationToken">Stops waiting for another command that replaces a copy.</param>
    /// <returns>The directory of the copy.</returns>
    /// <exception cref="VelaDependencyArchiveException">The archive has another hash or cannot be extracted safely.</exception>
    internal string Install(string name, string version, string archivePath, VelaCopyOrigin origin, CancellationToken cancellationToken = default)
    {
        var destination = GetPackagePath(name, version);
        var parent = Path.GetDirectoryName(destination)!;
        EnsureInsideCache(parent);
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".staging-{Guid.NewGuid():N}");
        try
        {
            // One handle for the hash and the files: something could replace the archive after it was checked.
            using (var archive = OpenShared(archivePath))
            {
                if (ComputeSha256(archive) != origin.ArchiveSha256)
                {
                    throw new VelaDependencyArchiveException($"Archive '{archivePath}' changed while it was being installed.");
                }

                VelaDependencyArchive.Unpack(archive, staging);
            }

            if (Directory.Exists(Path.Combine(staging, VerifiedMarkerFileName)) || Directory.Exists(Path.Combine(staging, ArchiveMarkerFileName)))
            {
                throw new VelaDependencyArchiveException(
                    $"The archive of '{name}' {version} has a directory named '{VerifiedMarkerFileName}' or '{ArchiveMarkerFileName}', which are files of the package cache.");
            }

            // Cache the archive only after its structure has been accepted as well. The same one stays: another command may read it.
            if (!IsCached(name, version, origin.ArchiveSha256))
            {
                StoreArchive(name, version, archivePath);
            }

            Place(name, version, staging, origin, cancellationToken);
        }
        finally
        {
            DeleteInsideCache(staging);
        }

        return destination;
    }

    /// <summary>
    /// Opens a copy of the archive with a known hash. When the files of the copy changed, they are extracted again from the
    /// archive in the cache, so a change on this computer cannot survive behind a marker.
    /// </summary>
    /// <returns>Whether the copy is there; <see langword="false"/> when the cache does not have that archive.</returns>
    internal bool TryOpen(string name, string version, VelaCopyOrigin origin, CancellationToken cancellationToken = default)
    {
        var intact = IsIntact(name, version, out var cached);
        if (cached is null || cached != origin.ArchiveSha256)
        {
            return false;
        }

        if (!intact || ReadOrigin(name, version) != origin)
        {
            Install(name, version, GetArchivePath(name, version), origin, cancellationToken);
        }

        return true;
    }

    /// <summary>Checks that a copy still has exactly the files of the archive that it was extracted from.</summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The package version.</param>
    /// <param name="archiveSha256">
    /// The SHA-256 of that archive as the cache has it now, or <see langword="null"/> when there is none.
    /// </param>
    /// <returns>
    /// Whether nothing changed. A version that its registry serves as a directory has no archive to compare with, so it is
    /// intact without a hash, and a lock file that records one does not accept it.
    /// </returns>
    public bool IsIntact(string name, string version, out string? archiveSha256)
    {
        archiveSha256 = null;
        var recorded = ReadMarker(name, version, ArchiveMarkerFileName);

        // Copies made by older versions of vela have the archive and no marker for it.
        if (recorded is { Length: 0 } || !File.Exists(GetArchivePath(name, version)))
        {
            return string.IsNullOrEmpty(recorded);
        }

        try
        {
            // One handle for the hash and the files, so they are the same archive.
            using var stream = OpenShared(GetArchivePath(name, version));
            archiveSha256 = ComputeSha256(stream);
            return (recorded is null || SplitArchiveMarker(recorded).Sha256 == archiveSha256)
                && HasExtracted(name, version)
                && VelaDependencyArchive.HasSameFiles(stream, GetPackagePath(name, version), VerifiedMarkerFileName, ArchiveMarkerFileName);
        }
        catch (Exception exception) when (exception is InvalidDataException or VelaDependencyArchiveException or FileNotFoundException or DirectoryNotFoundException)
        {
            // The last two are for a copy that another command replaces at this moment.
            return false;
        }
    }

    // Writes the markers inside the new tree, and then moves it to its place.
    private void Place(string name, string version, string staging, VelaCopyOrigin? origin, CancellationToken cancellationToken)
    {
        var marker = Path.Combine(staging, VerifiedMarkerFileName);
        File.Delete(marker);
        File.WriteAllText(Path.Combine(staging, ArchiveMarkerFileName), origin is null ? null : $"{origin.ArchiveSha256} {origin.TrustAnchor}".Trim());
        if (origin is not null)
        {
            File.WriteAllText(marker, origin.Source);
        }

        var destination = GetPackagePath(name, version);
        try
        {
            Directory.Move(staging, destination);
            return;
        }
        catch (IOException)
        {
            // Almost always there is a copy already. What .NET throws for that depends on the system and on the moment.
        }

        // Other commands may be reading the copy that is there, so a good one stays. The lock is for two commands that find the
        // same damaged copy: the second one must not take away what the first one has just repaired.
        using var replacing = LockReplacement(FileMode.OpenOrCreate, FileAccess.ReadWrite, cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            if (attempt > 1)
            {
                Wait(TimeSpan.FromMilliseconds(10 << attempt), cancellationToken);
            }

            if (origin?.ArchiveSha256 is not null && ReadOrigin(name, version) == origin && IsIntact(name, version, out var archive) && archive == origin.ArchiveSha256)
            {
                return;
            }

            // The old copy is deleted at the end, so the place is empty only between two moves.
            var retired = Path.Combine(Path.GetDirectoryName(destination)!, $".retired-{Guid.NewGuid():N}");
            try
            {
                if (Path.Exists(destination) || new FileInfo(destination).LinkTarget is not null)
                {
                    Directory.Move(destination, retired);
                }

                Directory.Move(staging, destination);
                return;
            }
            catch (IOException) when (attempt < MaxPlaceAttempts)
            {
                // A command that found the place free does not wait for the lock, so its copy can be there now. On Windows it can
                // also be another program, such as an antivirus, that reads a file of the old copy for a moment.
            }
            finally
            {
                DeleteInsideCache(retired);
            }
        }
    }

    private string ReplaceLockPath => Path.Combine(RootDirectory, ".replace.lock");

    private FileStream LockReplacement(FileMode mode, FileAccess access, CancellationToken cancellationToken)
    {
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(ReplaceLockPath, mode, access, FileShare.None);
            }
            catch (IOException) when (waiting.Elapsed < LockTimeout)
            {
                Wait(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
            catch (IOException exception)
            {
                throw new VelaRegistryRestoreException(
                    $"The package cache '{RootDirectory}' is still in use after {LockTimeout.TotalSeconds:0} seconds. Another vela command is probably repairing a package: "
                    + $"wait until it ends and try again. ({exception.Message})",
                    exception);
            }
        }
    }

    private static void Wait(TimeSpan time, CancellationToken cancellationToken)
    {
        cancellationToken.WaitHandle.WaitOne(time);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Returns the registry source recorded when the cached copy was verified, or <see langword="null"/>.</summary>
    internal string? ReadVerifiedSource(string name, string version) => ReadMarker(name, version, VerifiedMarkerFileName);

    /// <summary>Returns what is recorded about a copy, or <see langword="null"/> when there is no copy or it does not say its registry.</summary>
    internal VelaCopyOrigin? ReadOrigin(string name, string version)
    {
        if (ReadVerifiedSource(name, version) is not { } source)
        {
            return null;
        }

        var (sha256, anchor) = SplitArchiveMarker(ReadMarker(name, version, ArchiveMarkerFileName) ?? string.Empty);
        return new VelaCopyOrigin(source, sha256, anchor);
    }

    /// <summary>Does the same as <see cref="ReadOrigin"/>, and waits when another command is replacing the copy.</summary>
    internal VelaCopyOrigin? WaitForOrigin(string name, string version, CancellationToken cancellationToken = default)
    {
        var origin = ReadOrigin(name, version);
        if (origin is not null || !File.Exists(GetArchivePath(name, version)) || !File.Exists(ReplaceLockPath))
        {
            return origin;
        }

        using var replacing = LockReplacement(FileMode.Open, FileAccess.Read, cancellationToken);
        return ReadOrigin(name, version);
    }

    private static (string? Sha256, string? TrustAnchor) SplitArchiveMarker(string text) => text.Split(' ') switch
    {
        [{ Length: > 0 } sha256] => (sha256, null),
        [var sha256, var anchor] => (sha256, anchor),
        _ => (null, null)
    };

    private string? ReadMarker(string name, string version, string fileName)
    {
        try
        {
            var marker = new FileInfo(Path.Combine(GetPackagePath(name, version), fileName));
            return marker.Exists && marker.Length <= MaxMarkerBytes ? File.ReadAllText(marker.FullName) : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private bool IsCached(string name, string version, string? archiveSha256)
    {
        try
        {
            using var archive = OpenShared(GetArchivePath(name, version));
            return ComputeSha256(archive) == archiveSha256;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    // Reading an archive does not keep another command from replacing it, where the system allows that.
    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    /// <summary>Hashes a whole archive and goes back to its first byte.</summary>
    private static string ComputeSha256(FileStream archive)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(archive));
        archive.Position = 0;
        return hash;
    }

    private void EnsureInsideCache(string path)
    {
        var full = Path.GetFullPath(path);
        var root = RootDirectory.EndsWith(Path.DirectorySeparatorChar) ? RootDirectory : RootDirectory + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Path '{full}' is outside the package cache '{RootDirectory}'.");
        }
    }

    private void DeleteInsideCache(string path)
    {
        if (Directory.Exists(path))
        {
            EnsureInsideCache(path);
            Directory.Delete(path, recursive: true);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
