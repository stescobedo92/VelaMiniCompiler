namespace Vela.Packages;

/// <summary>Content-addressed on-disk cache for restored package trees.</summary>
public sealed class VelaPackageCache
{
    // Written inside a staged tree before it is moved into place, so the marker and the content it vouches
    // for always appear together. A marker copied from the source tree is never trusted.
    internal const string VerifiedMarkerFileName = ".vela-verified";

    private const int MaxMarkerBytes = 4096;

    /// <summary>Initializes a cache at the default user profile location.</summary>
    public VelaPackageCache()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vela", "cache"))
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
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(sourceArchivePath, destination, overwrite: true);
        return destination;
    }

    /// <summary>Returns whether an extracted package already exists in the cache.</summary>
    public bool HasExtracted(string name, string version)
    {
        var path = GetPackagePath(name, version);
        return File.Exists(Path.Combine(path, "vela.toml"));
    }

    /// <summary>Stores a tree and records the registry source whose signed metadata verified it, if any.</summary>
    internal string StoreExtracted(string name, string version, string sourceDirectory, string? verifiedSource)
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
    internal string? ReadVerifiedSource(string name, string version)
    {
        var marker = new FileInfo(Path.Combine(GetPackagePath(name, version), VerifiedMarkerFileName));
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
