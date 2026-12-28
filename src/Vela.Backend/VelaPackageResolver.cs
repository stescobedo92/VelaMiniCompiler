using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Vela.Packages;

namespace Vela.Backend;

/// <summary>Identifies the artifact produced by a Vela package.</summary>
public enum VelaPackageKind
{
    /// <summary>Builds an executable from <c>src/main.vela</c>.</summary>
    Application,

    /// <summary>Builds a Native AOT shared library from <c>src/lib.vela</c>.</summary>
    Library,

    /// <summary>Links <c>src/lib.vela</c> directly into a consuming Vela application.</summary>
    SourceLibrary
}

/// <summary>
/// Declares one deterministic package dependency: either a local <paramref name="Path"/> or a registry
/// <paramref name="VersionRange"/> restored from <paramref name="Source"/> into the package cache.
/// </summary>
public sealed record VelaPackageDependency(string Name, string Path, string? VersionRange = null, string? Source = null);

/// <summary>Represents the subset of <c>vela.toml</c> accepted by the first Vela package resolver.</summary>
public sealed record VelaPackageManifest(
    string Name,
    string Version,
    VelaPackageKind Kind,
    string RootDirectory,
    string ManifestPath,
    IReadOnlyList<VelaPackageDependency> Dependencies)
{
    /// <summary>Exact NuGet dependencies explicitly requested by the application.</summary>
    public IReadOnlyList<VelaNuGetReference> NuGet { get; init; } = [];

    /// <summary>Gets the conventional Vela entry source path for this package.</summary>
    public string EntryPointPath => Path.Combine(RootDirectory, "src", Kind is VelaPackageKind.Library or VelaPackageKind.SourceLibrary ? "lib.vela" : "main.vela");
}

/// <summary>Represents a fully validated package graph with deterministic dependency ordering.</summary>
public sealed record VelaPackageGraph(VelaPackageManifest Root, IReadOnlyList<VelaPackageManifest> Packages, string LockFilePath)
{
    /// <summary>Gets dependencies in build order, followed by the root package.</summary>
    public IEnumerable<VelaPackageManifest> BuildOrder => Packages;

    /// <summary>Gets the packages that came from a registry, by manifest path.</summary>
    internal IReadOnlyDictionary<string, VelaPackageGraphBuilder.Selection> Registry { get; init; } =
        new Dictionary<string, VelaPackageGraphBuilder.Selection>();

    /// <summary>Gets the packages that are not at the version that would be chosen without what other packages ask for.</summary>
    public IReadOnlyList<VelaAdjustedPackage> Adjusted { get; init; } = [];
}

/// <summary>A package whose version was chosen again because another package did not accept the first one.</summary>
/// <param name="Name">The package.</param>
/// <param name="Version">The version that all of them accept.</param>
/// <param name="RequestedBy">The package that did not accept the first one. When there are several, the last one that changed the choice.</param>
/// <param name="VersionRange">The versions that it accepts.</param>
public sealed record VelaAdjustedPackage(string Name, string Version, string RequestedBy, string VersionRange);

/// <summary>Thrown when a Vela project manifest or dependency graph is invalid.</summary>
public sealed class VelaPackageException(string message) : Exception(message)
{
    /// <summary>Gets whether the cache has no version that satisfies the ranges.</summary>
    internal bool HasNoVersion { get; init; }
}

/// <summary>Loads Vela manifests, validates local and cached registry dependencies, and writes deterministic lockfiles.</summary>
public sealed partial class VelaPackageResolver
{
    private const string ManifestFileName = "vela.toml";
    private const string RestoreRemedy = "Run 'vela package restore' in the project";
    private static readonly Regex PackageNamePattern = PackageNameRegex();
    private static readonly Regex RegistryDependencyPattern = RegistryDependencyRegex();

    /// <summary>Resolves a package directory or an explicit manifest path from local paths and the package cache.</summary>
    public static VelaPackageGraph Resolve(string packagePath, bool writeLockFile = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        var rootManifestPath = ResolveManifestPath(packagePath);

        // Looking into the cache never waits, so the builder has always finished when it returns.
        var cache = new VelaPackageCache();
        var graph = new VelaPackageGraphBuilder(ReadLock(rootManifestPath), (request, _) => ValueTask.FromResult(FindInCache(request, cache, RestoreRemedy)))
            .BuildAsync(rootManifestPath).AsTask().GetAwaiter().GetResult();
        if (writeLockFile)
        {
            WriteLockFile(graph);
        }

        return graph;
    }

    /// <summary>Reads the registry versions recorded in the <c>vela.lock</c> of a project.</summary>
    /// <returns>Versions by package name; empty without a lock file.</returns>
    public static IReadOnlyDictionary<string, string> ReadLockedVersions(string packagePath) =>
        ReadLock(ResolveManifestPath(packagePath)).ToDictionary(static entry => entry.Key, static entry => entry.Value.Version, StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads and validates one Vela manifest without resolving its dependencies.</summary>
    public static VelaPackageManifest LoadManifest(string packagePath)
    {
        var manifestPath = ResolveManifestPath(packagePath);
        var rootDirectory = Path.GetDirectoryName(manifestPath) ?? throw new VelaPackageException("A manifest must be contained in a directory.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var dependencies = new List<VelaPackageDependency>();
        var managed = new List<VelaNuGetReference>();
        var dependencyNames = new HashSet<string>(StringComparer.Ordinal);
        var section = string.Empty;

        var lineNumber = 0;
        foreach (var rawLine in File.ReadLines(manifestPath))
        {
            lineNumber++;
            var line = VelaManifestText.StripComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].Trim();
                if (section is not "package" and not "dependencies" and not "nuget")
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: unsupported manifest section '[{section}]'.");
                }

                continue;
            }

            if (section == "package")
            {
                var separator = line.IndexOf('=');
                if (separator <= 0 || !VelaManifestText.TryReadString(line.AsSpan(separator + 1).Trim(), out var value))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: expected 'key = \"value\"' in [package].");
                }

                var key = line[..separator].Trim();
                if (!values.TryAdd(key, value))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: duplicate package key '{key}'.");
                }

                continue;
            }

            if (section == "nuget")
            {
                var match = RegistryDependencyPattern.Match(line);
                var id = match.Groups["name"].Value;
                var pinned = match.Groups["version"].Value;
                if (!match.Success || match.Groups["source"].Success || id.Length > 100 ||
                    !Version.TryParse(pinned, out var parsed) || parsed.Build < 0 || parsed.Revision != -1 ||
                    parsed.ToString() != pinned || managed.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: expected a unique NuGet id and an exact x.y.z version.");
                }

                managed.Add(new VelaNuGetReference(id, pinned));
                continue;
            }

            if (section == "dependencies")
            {
                var separator = line.IndexOf('=');
                if (separator <= 0 || !VelaPackageDependencySpec.TryParse(line[(separator + 1)..], out var spec))
                {
                    var registryMatch = RegistryDependencyPattern.Match(line);
                    throw new VelaPackageException(registryMatch.Success
                        ? $"{manifestPath}:{lineNumber}: dependency '{registryMatch.Groups["name"].Value}' has an invalid version range '{registryMatch.Groups["version"].Value}'."
                        : $"{manifestPath}:{lineNumber}: dependencies must use 'name = {{ path = \"relative/path\" }}', "
                          + "'name = \"^1.0.0\"' or 'name = { version = \"^1.0.0\"[, source = \"registry-url\"] }'.");
                }

                var dependencyName = line[..separator].Trim();
                ValidatePackageName(dependencyName, manifestPath, lineNumber);
                if (!dependencyNames.Add(dependencyName))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: duplicate dependency '{dependencyName}'.");
                }

                // They would fail later, in the file system, without the name of the manifest.
                if (spec.Path?.Contains('\0') is true)
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: dependency '{dependencyName}' has a null character in its path.");
                }

                if (spec.Source is { } source && !IsUsableSource(source))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: dependency '{dependencyName}' has a source that is empty or has a null character.");
                }

                if (spec.Source is not null && VelaRegistrySource.HasCredentials(spec.Source))
                {
                    throw new VelaPackageException(
                        $"{manifestPath}:{lineNumber}: dependency '{dependencyName}' has a user name or a password in its source. Vela does not send them. Write the address without them.");
                }

                if (spec.Path is null)
                {
                    dependencies.Add(new VelaPackageDependency(dependencyName, string.Empty, spec.VersionRange, spec.Source));
                    continue;
                }

                if (Path.IsPathRooted(spec.Path))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: dependency '{dependencyName}' must use a relative path.");
                }

                dependencies.Add(new VelaPackageDependency(dependencyName, Path.GetFullPath(Path.Combine(rootDirectory, spec.Path))));
                continue;
            }

            throw new VelaPackageException($"{manifestPath}:{lineNumber}: each value must be in [package], [nuget] or [dependencies].");
        }

        if (!values.TryGetValue("name", out var name))
        {
            throw new VelaPackageException($"{manifestPath}: [package] requires 'name'.");
        }

        ValidatePackageName(name, manifestPath, null);
        if (!values.TryGetValue("version", out var version) || string.IsNullOrWhiteSpace(version))
        {
            throw new VelaPackageException($"{manifestPath}: [package] requires a non-empty 'version'.");
        }

        if (!values.TryGetValue("kind", out var kindText) || !TryParseKind(kindText, out var kind))
        {
            throw new VelaPackageException($"{manifestPath}: [package].kind must be 'application', 'library', or 'source-library'.");
        }

        var entryPoint = Path.Combine(rootDirectory, "src", kind is VelaPackageKind.Library or VelaPackageKind.SourceLibrary ? "lib.vela" : "main.vela");
        if (!File.Exists(entryPoint))
        {
            throw new VelaPackageException($"{manifestPath}: package '{name}' requires entry source '{entryPoint}'.");
        }

        if (managed.Count != 0 && kind != VelaPackageKind.Application)
        {
            throw new VelaPackageException("Only a root application can opt into [nuget] references.");
        }

        return new VelaPackageManifest(name, version, kind, rootDirectory, manifestPath,
            dependencies.OrderBy(static dependency => dependency.Name, StringComparer.Ordinal).ToArray())
        {
            NuGet = managed.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray()
        };
    }

    // "%00" in a file URL is a null character too.
    private static bool IsUsableSource(string source) =>
        !string.IsNullOrWhiteSpace(source) && !source.Contains('\0')
        && !(Uri.TryCreate(source, UriKind.Absolute, out var address) && address.IsFile && address.LocalPath.Contains('\0'));

    /// <summary>Finds a restored copy that was verified against the dependency's registry and has not changed since.</summary>
    /// <param name="request">The dependency.</param>
    /// <param name="cache">The cache.</param>
    /// <param name="remedy">What the user can do when there is none, as a sentence without its period.</param>
    /// <exception cref="VelaPackageException">There is no such copy.</exception>
    internal static VelaLocatedPackage FindInCache(VelaPackageRequest request, VelaPackageCache cache, string remedy)
    {
        var sourceUri = Uri.TryCreate(request.Source, UriKind.Absolute, out var parsed) ? parsed : null;
        var scopedCache = sourceUri is null ? cache : cache.ForRegistry(sourceUri);
        var wanted = request.Wanted;
        if (scopedCache.FindExtracted(request.Name, wanted, sourceUri) is { } cached)
        {
            var version = Path.GetFileName(cached);
            var intact = scopedCache.IsIntact(request.Name, version, out var archive);
            if (request.LockedArchive is { } locked && locked.Version == version && !string.Equals(locked.Sha256, archive, StringComparison.OrdinalIgnoreCase))
            {
                throw new VelaPackageException(
                    $"The copy of '{request.Name}' {version} in the package cache does not come from the archive that vela.lock records: "
                    + $"its SHA-256 is {archive ?? "unknown"}, and the lock has {locked.Sha256}. {remedy}, which checks what the registry has.");
            }

            return intact
                ? new VelaLocatedPackage(cached, archive)
                : throw new VelaPackageException(
                    $"The copy of '{request.Name}' {version} in the package cache is not the one that was restored: its files are not those of its archive. "
                    + $"{remedy}, which replaces it.");
        }

        var origin = $"Dependency '{request.Name}' version {wanted} in '{request.ManifestPath}'";
        throw new VelaPackageException(scopedCache.FindExtracted(request.Name, wanted, requiredVerifiedSource: null) is not null
            ? $"{origin} is cached, but that copy was not verified against '{request.Source}'. {remedy}"
              + $" (for an explicitly unsigned registry, set {VelaRestoreOptions.AllowUnsignedVariable}=1)."
            : $"{origin} is not in the local package cache. {remedy}.")
        {
            HasNoVersion = true
        };
    }

    internal static Dictionary<string, VelaPackageLockPackage> ReadLock(string manifestPath)
    {
        var path = Path.Combine(Path.GetDirectoryName(manifestPath)!, "vela.lock");
        if (!LockExists(path))
        {
            return new Dictionary<string, VelaPackageLockPackage>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize(stream, VelaJsonSerializerContext.Default.VelaPackageLockDocument);
            return (document?.Packages ?? [])
                .Where(static package => package?.VersionRange is not null && package.Name is not null && package.Version is not null)
                .DistinctBy(static package => package.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static package => package.Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            throw new VelaPackageException($"'{path}' is not a valid lock file. Restore it from version control, or delete it and run 'vela package restore'.");
        }
    }

    internal static string ResolveManifestPath(string packagePath)
    {
        var fullPath = Path.GetFullPath(packagePath);
        var manifestPath = Directory.Exists(fullPath)
            ? Path.Combine(fullPath, ManifestFileName)
            : fullPath;
        if (!File.Exists(manifestPath) || !string.Equals(Path.GetFileName(manifestPath), ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            throw new VelaPackageException($"Vela manifest '{manifestPath}' was not found.");
        }

        return manifestPath;
    }

    /// <summary>Requires a lock file that already records exactly this graph, for a build that must not choose anything.</summary>
    internal static void EnsureLockIsCurrent(VelaPackageGraph graph, IReadOnlyDictionary<string, VelaPackageLockPackage> locked)
    {
        if (LockHasContent(graph, FormatLock(graph)))
        {
            return;
        }

        var unhashed = graph.Packages.FirstOrDefault(package => graph.Registry.TryGetValue(package.ManifestPath, out var origin)
            && origin.ArchiveSha256 is not null && locked.TryGetValue(package.Name, out var entry) && entry.Version == origin.Version && entry.ArchiveHash is null);
        throw new VelaPackageException(
            (unhashed is null
                ? $"'{graph.LockFilePath}' does not match the project and its dependencies, and --locked does not change it. "
                : $"'{graph.LockFilePath}' has no archive hash for '{unhashed.Name}', so --locked cannot tell whether the registry still has the same archive. ")
            + "Run 'vela package restore' without --locked and commit the file.");
    }

    internal static void WriteLockFile(VelaPackageGraph graph)
    {
        // Rewriting an unchanged lock churns version control and fails in read-only checkouts.
        var content = FormatLock(graph);
        if (!LockHasContent(graph, content))
        {
            // A link comes with the sources of the project, so it does not decide which file of this computer changes.
            if (new FileInfo(graph.LockFilePath).LinkTarget is not null)
            {
                throw new VelaPackageException($"'{graph.LockFilePath}' is a link, and Vela does not write through it. Remove it and try again.");
            }

            File.WriteAllText(graph.LockFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    // For .NET, a link that points to nothing is a file that exists and cannot be read.
    private static bool LockExists(string path)
    {
        try
        {
            return File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is null or { Exists: true };
        }
        catch (IOException)
        {
            // Its links end in themselves.
            return false;
        }
    }

    private static bool LockHasContent(VelaPackageGraph graph, string content) =>
        LockExists(graph.LockFilePath)
        && string.Equals(File.ReadAllText(graph.LockFilePath).ReplaceLineEndings("\n"), content, StringComparison.Ordinal);

    private static string FormatLock(VelaPackageGraph graph)
    {
        var entries = graph.Packages
            .OrderBy(static package => package.Name, StringComparer.Ordinal)
            .ThenBy(static package => package.RootDirectory, StringComparer.Ordinal)
            .Select(package => graph.Registry.TryGetValue(package.ManifestPath, out var origin)
                ? new VelaPackageLockPackage(
                    package.Name,
                    origin.Version!,
                    FormatKind(package.Kind),
                    "registry",
                    HashManifest(package.ManifestPath),
                    origin.Source,
                    origin.VersionRange,
                    origin.ArchiveSha256)
                : new VelaPackageLockPackage(
                    package.Name,
                    package.Version,
                    FormatKind(package.Kind),
                    Path.GetRelativePath(graph.Root.RootDirectory, package.RootDirectory).Replace('\\', '/'),
                    HashManifest(package.ManifestPath)))
            .ToArray();
        // LF everywhere, so the lock is byte-identical on every OS and git checkout setting.
        return JsonSerializer.Serialize(
            new VelaPackageLockDocument(graph.Registry.Count > 0 ? 2 : 1, entries),
            VelaJsonSerializerContext.Default.VelaPackageLockDocument).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>
    /// Hashes a manifest with line endings normalized to LF and without a UTF-8 BOM, so the same manifest
    /// hashes identically whether git checked it out with CRLF or LF.
    /// </summary>
    internal static string HashManifest(string manifestPath)
    {
        var bytes = File.ReadAllBytes(manifestPath);
        var read = bytes.AsSpan().StartsWith("﻿"u8) ? 3 : 0;
        var written = 0;

        // Compact in place: the normalized content is never longer than the original.
        for (; read < bytes.Length; read++)
        {
            var value = bytes[read];
            if (value == (byte)'\r')
            {
                bytes[written++] = (byte)'\n';
                if (read + 1 < bytes.Length && bytes[read + 1] == (byte)'\n')
                {
                    read++;
                }

                continue;
            }

            bytes[written++] = value;
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, written)));
    }

    private static bool TryParseKind(string value, out VelaPackageKind kind)
    {
        kind = value switch
        {
            "application" => VelaPackageKind.Application,
            "library" => VelaPackageKind.Library,
            "source-library" => VelaPackageKind.SourceLibrary,
            _ => default
        };
        return value is "application" or "library" or "source-library";
    }

    private static string FormatKind(VelaPackageKind kind) => kind switch
    {
        VelaPackageKind.Application => "application",
        VelaPackageKind.Library => "library",
        VelaPackageKind.SourceLibrary => "source-library",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static void ValidatePackageName(string name, string manifestPath, int? lineNumber)
    {
        if (!PackageNamePattern.IsMatch(name))
        {
            var location = lineNumber is null ? manifestPath : $"{manifestPath}:{lineNumber}";
            throw new VelaPackageException($"{location}: package name '{name}' is invalid.");
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex("^(?<name>[A-Za-z][A-Za-z0-9._-]*)\\s*=\\s*\\{\\s*version\\s*=\\s*\\\"(?<version>[^\\\"]+)\\\"(?:\\s*,\\s*source\\s*=\\s*\\\"(?<source>[^\\\"]+)\\\")?\\s*\\}$", RegexOptions.CultureInvariant)]
    private static partial Regex RegistryDependencyRegex();
}

/// <summary>Represents the stable JSON shape written to a package lock file.</summary>
internal sealed record VelaPackageLockDocument(int LockVersion, IReadOnlyList<VelaPackageLockPackage> Packages);

/// <summary>Represents one package entry in a package lock file.</summary>
/// <remarks>
/// <c>ArchiveHash</c> is missing in locks written before it existed. They stay valid and gain it when the lock is written.
/// </remarks>
internal sealed record VelaPackageLockPackage(
    string Name,
    string Version,
    string Kind,
    string Path,
    string ManifestHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionRange = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArchiveHash = null)
{
    /// <summary>Says what changed since <paramref name="before"/>, or returns <see langword="null"/> for the same package.</summary>
    public string? DescribeChange(VelaPackageLockPackage? before)
    {
        if (before is null)
        {
            return $"v{Version} (new)";
        }

        // The same version of another registry can have other code, so the two sources are shown.
        return VelaRegistrySource.IsSame(before.Source, Source)
            ? before.Version == Version ? null : $"v{before.Version} -> v{Version}"
            : $"v{before.Version} from {VelaRegistrySource.Describe(before.Source ?? "a local path")} -> v{Version} from {Source}";
    }
}
