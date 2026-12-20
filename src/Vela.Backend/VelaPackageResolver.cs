using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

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
}

/// <summary>Thrown when a Vela project manifest or dependency graph is invalid.</summary>
public sealed class VelaPackageException(string message) : Exception(message)
{
}

/// <summary>Loads Vela manifests, validates local and cached registry dependencies, and writes deterministic lockfiles.</summary>
public sealed partial class VelaPackageResolver
{
    private const string ManifestFileName = "vela.toml";
    private static readonly Regex PackageNamePattern = PackageNameRegex();
    private static readonly Regex KeyValuePattern = KeyValueRegex();
    private static readonly Regex DependencyPattern = DependencyRegex();
    private static readonly Regex RegistryDependencyPattern = RegistryDependencyRegex();
    private static readonly Regex RegistryDependencySourceFirstPattern = RegistryDependencySourceFirstRegex();

    /// <summary>Resolves a package directory or an explicit manifest path.</summary>
    public static VelaPackageGraph Resolve(string packagePath, bool writeLockFile = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        var rootManifestPath = ResolveManifestPath(packagePath);
        var states = new Dictionary<string, VisitState>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<VelaPackageManifest>();
        var manifestsByPath = new Dictionary<string, VelaPackageManifest>(StringComparer.OrdinalIgnoreCase);

        Visit(rootManifestPath, states, ordered, manifestsByPath);
        var root = manifestsByPath[rootManifestPath];
        var graph = new VelaPackageGraph(root, ordered, Path.Combine(root.RootDirectory, "vela.lock"));
        if (writeLockFile)
        {
            WriteLockFile(graph);
        }

        return graph;
    }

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
            var line = StripComment(rawLine).Trim();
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
                var match = KeyValuePattern.Match(line);
                if (!match.Success)
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: expected 'key = \"value\"' in [package].");
                }

                var key = match.Groups["key"].Value;
                if (!values.TryAdd(key, match.Groups["value"].Value))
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
                var match = DependencyPattern.Match(line);
                string dependencyName;
                if (match.Success)
                {
                    dependencyName = match.Groups["name"].Value;
                    ValidatePackageName(dependencyName, manifestPath, lineNumber);
                    if (!dependencyNames.Add(dependencyName))
                    {
                        throw new VelaPackageException($"{manifestPath}:{lineNumber}: duplicate dependency '{dependencyName}'.");
                    }

                    var relativePath = match.Groups["path"].Value;
                    if (Path.IsPathRooted(relativePath))
                    {
                        throw new VelaPackageException($"{manifestPath}:{lineNumber}: dependency '{dependencyName}' must use a relative path.");
                    }

                    dependencies.Add(new VelaPackageDependency(dependencyName, Path.GetFullPath(Path.Combine(rootDirectory, relativePath))));
                    continue;
                }

                var registryMatch = RegistryDependencyPattern.Match(line);
                if (!registryMatch.Success)
                {
                    registryMatch = RegistryDependencySourceFirstPattern.Match(line);
                }

                if (!registryMatch.Success)
                {
                    throw new VelaPackageException(
                        $"{manifestPath}:{lineNumber}: dependencies must use 'name = {{ path = \"relative/path\" }}' "
                        + "or 'name = { version = \"^1.0.0\"[, source = \"registry-url\"] }'.");
                }

                dependencyName = registryMatch.Groups["name"].Value;
                ValidatePackageName(dependencyName, manifestPath, lineNumber);
                if (!dependencyNames.Add(dependencyName))
                {
                    throw new VelaPackageException($"{manifestPath}:{lineNumber}: duplicate dependency '{dependencyName}'.");
                }

                var versionRange = registryMatch.Groups["version"].Value;
                ValidateVersionRange(versionRange, manifestPath, lineNumber, dependencyName);
                var source = registryMatch.Groups["source"].Success ? registryMatch.Groups["source"].Value : null;
                dependencies.Add(new VelaPackageDependency(dependencyName, string.Empty, versionRange, source));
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

    private static void Visit(
        string manifestPath,
        IDictionary<string, VisitState> states,
        ICollection<VelaPackageManifest> ordered,
        IDictionary<string, VelaPackageManifest> manifestsByPath)
    {
        if (states.TryGetValue(manifestPath, out var state))
        {
            if (state == VisitState.Visiting)
            {
                throw new VelaPackageException($"Dependency cycle detected at '{manifestPath}'.");
            }

            return;
        }

        states[manifestPath] = VisitState.Visiting;
        var manifest = LoadManifest(manifestPath);
        manifestsByPath.Add(manifestPath, manifest);
        foreach (var dependency in manifest.Dependencies)
        {
            var dependencyRoot = dependency.VersionRange is null
                ? dependency.Path
                : ResolveRegistryDependencyPath(manifest, dependency);
            var dependencyManifestPath = ResolveManifestPath(dependencyRoot);
            var dependencyManifest = LoadManifest(dependencyManifestPath);
            if (!string.Equals(dependency.Name, dependencyManifest.Name, StringComparison.Ordinal))
            {
                throw new VelaPackageException($"Dependency '{dependency.Name}' in '{manifest.ManifestPath}' points to package '{dependencyManifest.Name}'.");
            }

            Visit(dependencyManifestPath, states, ordered, manifestsByPath);
        }

        states[manifestPath] = VisitState.Visited;
        ordered.Add(manifest);
    }

    private static string ResolveRegistryDependencyPath(VelaPackageManifest manifest, VelaPackageDependency dependency)
    {
        var sourceUri = dependency.Source is not null && Uri.TryCreate(dependency.Source, UriKind.Absolute, out var parsed)
            ? parsed
            : null;
        var cache = new Vela.Packages.VelaPackageCache();
        var scopedCache = sourceUri is null ? cache : cache.ForRegistry(sourceUri);
        string? cached = null;
        string? unverified = null;
        try
        {
            cached = scopedCache.FindExtracted(dependency.Name, dependency.VersionRange!, sourceUri);
            unverified = cached is null ? scopedCache.FindExtracted(dependency.Name, dependency.VersionRange!) : null;
        }
        catch (FormatException)
        {
            // The range was validated while loading the manifest; an invalid range simply cannot resolve here.
        }

        if (cached is not null)
        {
            return cached;
        }

        if (unverified is not null)
        {
            throw new VelaPackageException(
                $"Dependency '{dependency.Name}' version '{dependency.VersionRange}' in '{manifest.ManifestPath}' is cached, "
                + $"but that copy was not verified against '{dependency.Source}'. Restore it from that source first"
                + " (for an explicitly unsigned HTTP registry, set VELA_ALLOW_UNSIGNED=1).");
        }

        throw new VelaPackageException(
            $"Dependency '{dependency.Name}' version '{dependency.VersionRange}' in '{manifest.ManifestPath}' is not in the local package cache. "
            + $"Run 'vela package add {dependency.Name}@{dependency.VersionRange}'"
            + (dependency.Source is null ? " or 'vela package restore' first." : $" with --source {dependency.Source}."));
    }

    private static void ValidateVersionRange(string versionRange, string manifestPath, int lineNumber, string dependencyName)
    {
        try
        {
            _ = Vela.Packages.SemVer.Satisfies(new Vela.Packages.SemVer(0, 0, 0), versionRange);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new VelaPackageException($"{manifestPath}:{lineNumber}: dependency '{dependencyName}' has an invalid version range '{versionRange}'.");
        }
    }

    private static string ResolveManifestPath(string packagePath)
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

    private static void WriteLockFile(VelaPackageGraph graph)
    {
        var registrySpecs = graph.Packages
            .SelectMany(static package => package.Dependencies)
            .Where(static dependency => dependency.VersionRange is not null)
            .GroupBy(static dependency => dependency.Name, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
        var entries = graph.Packages
            .OrderBy(static package => package.Name, StringComparer.Ordinal)
            .ThenBy(static package => package.RootDirectory, StringComparer.Ordinal)
            .Select(package => registrySpecs.TryGetValue(package.Name, out var spec) && !ReferenceEquals(package, graph.Root)
                ? new VelaPackageLockPackage(
                    package.Name,
                    package.Version,
                    FormatKind(package.Kind),
                    "registry",
                    HashManifest(package.ManifestPath),
                    spec.Source,
                    spec.VersionRange)
                : new VelaPackageLockPackage(
                    package.Name,
                    package.Version,
                    FormatKind(package.Kind),
                    Path.GetRelativePath(graph.Root.RootDirectory, package.RootDirectory).Replace('\\', '/'),
                    HashManifest(package.ManifestPath)))
            .ToArray();
        // LF everywhere, so the lock is byte-identical on every OS and git checkout setting.
        var content = JsonSerializer.Serialize(
            new VelaPackageLockDocument(registrySpecs.Count > 0 ? 2 : 1, entries),
            VelaJsonSerializerContext.Default.VelaPackageLockDocument).ReplaceLineEndings("\n") + "\n";

        // Rewriting an unchanged lock churns version control and fails in read-only checkouts.
        if (File.Exists(graph.LockFilePath)
            && string.Equals(File.ReadAllText(graph.LockFilePath).ReplaceLineEndings("\n"), content, StringComparison.Ordinal))
        {
            return;
        }

        File.WriteAllText(graph.LockFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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

    private static string StripComment(string value)
    {
        var inQuote = false;
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '"' && (index == 0 || value[index - 1] != '\\'))
            {
                inQuote = !inQuote;
            }
            else if (value[index] == '#' && !inQuote)
            {
                return value[..index];
            }
        }

        return value;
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

    [GeneratedRegex("^(?<key>[A-Za-z][A-Za-z0-9_-]*)\\s*=\\s*\\\"(?<value>[^\\\"]+)\\\"$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueRegex();

    [GeneratedRegex("^(?<name>[A-Za-z][A-Za-z0-9._-]*)\\s*=\\s*\\{\\s*path\\s*=\\s*\\\"(?<path>[^\\\"]+)\\\"\\s*\\}$", RegexOptions.CultureInvariant)]
    private static partial Regex DependencyRegex();

    [GeneratedRegex("^(?<name>[A-Za-z][A-Za-z0-9._-]*)\\s*=\\s*\\{\\s*version\\s*=\\s*\\\"(?<version>[^\\\"]+)\\\"(?:\\s*,\\s*source\\s*=\\s*\\\"(?<source>[^\\\"]+)\\\")?\\s*\\}$", RegexOptions.CultureInvariant)]
    private static partial Regex RegistryDependencyRegex();

    [GeneratedRegex("^(?<name>[A-Za-z][A-Za-z0-9._-]*)\\s*=\\s*\\{\\s*source\\s*=\\s*\\\"(?<source>[^\\\"]+)\\\"\\s*,\\s*version\\s*=\\s*\\\"(?<version>[^\\\"]+)\\\"\\s*\\}$", RegexOptions.CultureInvariant)]
    private static partial Regex RegistryDependencySourceFirstRegex();

    private enum VisitState
    {
        Visiting,
        Visited
    }

}

/// <summary>Represents the stable JSON shape written to a package lock file.</summary>
internal sealed record VelaPackageLockDocument(int LockVersion, IReadOnlyList<VelaPackageLockPackage> Packages);

/// <summary>Represents one package entry in a package lock file.</summary>
internal sealed record VelaPackageLockPackage(
    string Name,
    string Version,
    string Kind,
    string Path,
    string ManifestHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionRange = null);
