using System.Security.Cryptography;
using System.Text;

namespace Vela.Packages;

/// <summary>Content-addressed on-disk cache for restored package trees.</summary>
public sealed class VelaPackageCache
{
    // Written inside a staged tree before it is moved into place, so the marker and the content it vouches
    // for always appear together. A marker copied from the source tree is never trusted.
    internal const string VerifiedMarkerFileName = ".vela-verified";
    internal const string UnsignedMarkerPrefix = "unsigned:";

    // The SHA-256 of the archive that the tree was extracted from; empty when it came from a directory. It has its own
    // file because older versions of vela compare the whole text of the other marker.
    internal const string ArchiveMarkerFileName = ".vela-archive";

    private const int MaxMarkerBytes = 4096;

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
        return new VelaPackageCache(Path.Combine(RootDirectory, "registries", sourceHash));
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
    public string? FindExtracted(string name, string versionRange, Uri? requiredVerifiedSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(versionRange);
        var requiredMarker = requiredVerifiedSource is not null
            ? Tuf.TufTrustStore.NormalizeSource(requiredVerifiedSource)
            : null;
        foreach (var version in GetCachedVersions(name))
        {
            if (requiredMarker is not null && !IsAcceptableMarker(ReadVerifiedSource(name, version), requiredMarker))
            {
                continue;
            }

            if (SemVer.TryParse(version, out var parsed) && SemVer.Satisfies(parsed!, versionRange))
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
    internal string StoreExtracted(string name, string version, string sourceDirectory, string? verifiedSource)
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
            Place(name, version, staging, verifiedSource, archiveSha256: null);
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
    /// <param name="source">What the copy is recorded to come from.</param>
    /// <param name="sha256">The SHA-256 of the archive, in lower case.</param>
    /// <returns>The directory of the copy.</returns>
    /// <exception cref="VelaDependencyArchiveException">The archive cannot be extracted safely.</exception>
    internal string Install(string name, string version, string archivePath, string source, string sha256)
    {
        var destination = GetPackagePath(name, version);
        var parent = Path.GetDirectoryName(destination)!;
        EnsureInsideCache(parent);
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".staging-{Guid.NewGuid():N}");
        try
        {
            VelaDependencyArchive.Unpack(archivePath, staging);

            // Cache the archive only after its structure has been accepted as well.
            if (archivePath != GetArchivePath(name, version))
            {
                StoreArchive(name, version, archivePath);
            }

            Place(name, version, staging, source, sha256);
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
    internal bool TryOpen(string name, string version, string source, string sha256)
    {
        var intact = IsIntact(name, version, out var cached);
        if (!string.Equals(cached, sha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!intact || ReadVerifiedSource(name, version) != source)
        {
            Install(name, version, GetArchivePath(name, version), source, sha256);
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
        var archive = new FileInfo(GetArchivePath(name, version));

        // Copies made by older versions of vela have the archive and no marker for it.
        if (recorded is { Length: 0 } || !archive.Exists)
        {
            return string.IsNullOrEmpty(recorded);
        }

        // One handle for the hash and the files, so they are the same archive.
        using var stream = new FileStream(archive.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        archiveSha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (recorded is not null && recorded != archiveSha256)
        {
            return false;
        }

        try
        {
            return HasExtracted(name, version)
                && VelaDependencyArchive.HasSameFiles(stream, GetPackagePath(name, version), VerifiedMarkerFileName, ArchiveMarkerFileName);
        }
        catch (Exception exception) when (exception is InvalidDataException or VelaDependencyArchiveException)
        {
            return false;
        }
    }

    // Writes the markers inside the new tree, and then moves it to its place.
    private void Place(string name, string version, string staging, string? source, string? archiveSha256)
    {
        var marker = Path.Combine(staging, VerifiedMarkerFileName);
        File.Delete(marker);
        File.WriteAllText(Path.Combine(staging, ArchiveMarkerFileName), archiveSha256);
        if (source is not null)
        {
            File.WriteAllText(marker, source);
        }

        var destination = GetPackagePath(name, version);
        var retired = Path.Combine(Path.GetDirectoryName(destination)!, $".retired-{Guid.NewGuid():N}");
        try
        {
            try
            {
                Directory.Move(destination, retired);
            }
            catch (DirectoryNotFoundException)
            {
                // There was no copy, or a concurrent restore is replacing it too.
            }

            try
            {
                Directory.Move(staging, destination);
            }
            catch (IOException) when (HasExtracted(name, version))
            {
                // A concurrent restore placed the same package first; keep its copy.
            }
        }
        finally
        {
            DeleteInsideCache(retired);
        }
    }

    /// <summary>Returns the registry source recorded when the cached copy was verified, or <see langword="null"/>.</summary>
    internal string? ReadVerifiedSource(string name, string version) => ReadMarker(name, version, VerifiedMarkerFileName);

    private string? ReadMarker(string name, string version, string fileName)
    {
        var marker = new FileInfo(Path.Combine(GetPackagePath(name, version), fileName));
        return marker.Exists && marker.Length <= MaxMarkerBytes ? File.ReadAllText(marker.FullName) : null;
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
