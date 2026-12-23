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

    /// <summary>Stores a tree and records where it came from.</summary>
    /// <param name="name">The package name.</param>
    /// <param name="version">The package version.</param>
    /// <param name="sourceDirectory">The tree to copy.</param>
    /// <param name="verifiedSource">The registry whose signed metadata verified it, if any.</param>
    /// <param name="archiveSha256">The SHA-256 of the archive that it was extracted from, if any.</param>
    internal string StoreExtracted(string name, string version, string sourceDirectory, string? verifiedSource, string? archiveSha256 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        var destination = GetPackagePath(name, version);
        var parent = Path.GetDirectoryName(destination)!;
        EnsureInsideCache(parent);
        Directory.CreateDirectory(parent);

        var staging = Path.Combine(parent, $".staging-{Guid.NewGuid():N}");
        string? retired = null;
        try
        {
            CopyDirectory(sourceDirectory, staging);
            var marker = Path.Combine(staging, VerifiedMarkerFileName);
            File.Delete(marker);
            File.WriteAllText(Path.Combine(staging, ArchiveMarkerFileName), archiveSha256);
            if (verifiedSource is not null)
            {
                File.WriteAllText(marker, verifiedSource);
            }

            if (Directory.Exists(destination))
            {
                retired = Path.Combine(parent, $".retired-{Guid.NewGuid():N}");
                Directory.Move(destination, retired);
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
            DeleteInsideCache(staging);
            if (retired is not null)
            {
                DeleteInsideCache(retired);
            }
        }

        return destination;
    }

    /// <summary>Returns the registry source recorded when the cached copy was verified, or <see langword="null"/>.</summary>
    internal string? ReadVerifiedSource(string name, string version) => ReadMarker(name, version, VerifiedMarkerFileName);

    /// <summary>
    /// Returns the SHA-256 of the archive that the cached copy was extracted from, or <see langword="null"/> when it was
    /// not extracted from one. Copies made by older versions of vela have only the archive itself.
    /// </summary>
    public string? FindArchiveSha256(string name, string version)
    {
        if (ReadMarker(name, version, ArchiveMarkerFileName) is { } recorded)
        {
            return recorded.Length == 0 ? null : recorded;
        }

        var archive = GetArchivePath(name, version);
        return File.Exists(archive) ? Tuf.TufVerifier.ComputeSha256Hex(archive) : null;
    }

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
