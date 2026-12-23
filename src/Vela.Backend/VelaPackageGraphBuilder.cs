using Vela.Packages;

namespace Vela.Backend;

/// <summary>One registry dependency that must be located on disk.</summary>
/// <param name="Name">The package name.</param>
/// <param name="VersionRange">The accepted versions.</param>
/// <param name="Source">The registry, or <see langword="null"/> when neither the manifests nor the user name one.</param>
/// <param name="LockedVersion">The version recorded in the lock file for the same range and registry.</param>
/// <param name="ManifestPath">The manifest that declares the dependency.</param>
/// <param name="LockedArchive">
/// The archive recorded in the lock file for the same registry. It also applies when the range changed and the same version
/// is chosen again, because a version never changes.
/// </param>
internal sealed record VelaPackageRequest(
    string Name, string VersionRange, string? Source, string? LockedVersion, string ManifestPath, VelaLockedArchive? LockedArchive = null);

/// <summary>A registry package on disk.</summary>
/// <param name="Directory">The extracted package; its name is the version.</param>
/// <param name="ArchiveSha256">The hash of its archive, or <see langword="null"/> when it has none.</param>
internal readonly record struct VelaLocatedPackage(string Directory, string? ArchiveSha256);

/// <summary>
/// Selects one version of each package and orders the graph. Building, which only reads the cache, and restoring, which
/// downloads, share this code, so they always agree on the versions.
/// </summary>
/// <remarks>
/// Packages are visited breadth first, so a version that the application asks for directly is chosen before any that its
/// dependencies ask for. A later request for the same package must accept the chosen version; otherwise the graph is an
/// error, because two versions of one module cannot be linked together.
/// </remarks>
internal sealed class VelaPackageGraphBuilder(
    IReadOnlyDictionary<string, VelaPackageLockPackage> locked,
    Func<VelaPackageRequest, ValueTask<VelaLocatedPackage>> locate)
{
    private readonly Dictionary<string, Selection> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);

    // Reading the user's settings is only worth it when a dependency has no registry of its own.
    private readonly Lazy<string?> _defaultSource = new(ReadDefaultSource);

    public async ValueTask<VelaPackageGraph> BuildAsync(string rootManifestPath)
    {
        var root = Add(rootManifestPath, source: null);
        var pending = new Queue<Node>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var node))
        {
            foreach (var dependency in node.Manifest.Dependencies)
            {
                var (path, source) = dependency.VersionRange is null
                    ? (SelectLocal(node, dependency), node.Source)
                    : await SelectRegistryAsync(node, dependency).ConfigureAwait(false);
                if (!_nodes.TryGetValue(path, out var target))
                {
                    target = Add(path, source);
                    pending.Enqueue(target);
                }

                if (!string.Equals(dependency.Name, target.Manifest.Name, StringComparison.Ordinal))
                {
                    throw new VelaPackageException(
                        $"Dependency '{dependency.Name}' in '{node.Manifest.ManifestPath}' points to package '{target.Manifest.Name}'.");
                }

                node.Dependencies.Add(target);
            }
        }

        var ordered = new List<VelaPackageManifest>(_nodes.Count);
        Order(root, ordered);
        return new VelaPackageGraph(root.Manifest, ordered, Path.Combine(root.Manifest.RootDirectory, "vela.lock"))
        {
            Registry = _selected.Values
                .Where(static selection => selection.VersionRange is not null)
                .ToDictionary(static selection => selection.Path, StringComparer.OrdinalIgnoreCase)
        };
    }

    private Node Add(string manifestPath, string? source)
    {
        var node = new Node(VelaPackageResolver.LoadManifest(manifestPath), source);
        _nodes.Add(manifestPath, node);
        return node;
    }

    private string SelectLocal(Node node, VelaPackageDependency dependency)
    {
        var path = VelaPackageResolver.ResolveManifestPath(dependency.Path);
        if (!_selected.TryGetValue(dependency.Name, out var selection))
        {
            _selected.Add(dependency.Name, new Selection(path, null, null, null, null, node.Manifest.Name));
        }
        else if (selection.VersionRange is not null)
        {
            throw new VelaPackageException(
                $"'{node.Manifest.Name}' uses '{dependency.Name}' from a local path, but '{selection.RequestedBy}' uses it from a registry. "
                + "Declare the local path in the application as well.");
        }

        return path;
    }

    private async ValueTask<(string Path, string? Source)> SelectRegistryAsync(Node node, VelaPackageDependency dependency)
    {
        var range = dependency.VersionRange!;
        if (_selected.TryGetValue(dependency.Name, out var selection))
        {
            var version = selection.Version ?? VelaPackageResolver.LoadManifest(selection.Path).Version;
            return SemVer.TryParse(version, out var parsed) && (SemVer.Satisfies(parsed, range) || range.Trim() == version)
                ? (selection.Path, selection.Source)
                : throw new VelaPackageException(
                    $"'{node.Manifest.Name}' needs '{dependency.Name}' {range}, but '{selection.RequestedBy}' selected version {version}. "
                    + $"Declare a version of '{dependency.Name}' that both accept in the application.");
        }

        // A published package does not repeat its registry: its dependencies come from the one it came from.
        var source = dependency.Source ?? node.Source ?? _defaultSource.Value;
        var entry = locked.TryGetValue(dependency.Name, out var recorded) && string.Equals(recorded.Source, source, StringComparison.Ordinal) ? recorded : null;
        var lockedVersion = string.Equals(entry?.VersionRange, range, StringComparison.Ordinal) ? entry!.Version : null;
        var lockedArchive = entry?.ArchiveHash is { } hash ? new VelaLockedArchive(entry.Version, hash) : null;
        var (directory, archive) = await locate(
            new VelaPackageRequest(dependency.Name, range, source, lockedVersion, node.Manifest.ManifestPath, lockedArchive)).ConfigureAwait(false);
        var path = VelaPackageResolver.ResolveManifestPath(directory);
        _selected.Add(dependency.Name, new Selection(path, Path.GetFileName(directory), range, source, archive, node.Manifest.Name));
        return (path, source);
    }

    private static void Order(Node node, List<VelaPackageManifest> ordered)
    {
        if (node.State == VisitState.Visited)
        {
            return;
        }

        if (node.State == VisitState.Visiting)
        {
            throw new VelaPackageException($"Dependency cycle detected at '{node.Manifest.ManifestPath}'.");
        }

        node.State = VisitState.Visiting;
        foreach (var dependency in node.Dependencies)
        {
            Order(dependency, ordered);
        }

        node.State = VisitState.Visited;
        ordered.Add(node.Manifest);
    }

    private static string? ReadDefaultSource()
    {
        try
        {
            return VelaRegistrySource.FindDefault();
        }
        catch (VelaRegistryRestoreException exception)
        {
            throw new VelaPackageException(exception.Message);
        }
    }

    /// <summary>The copy chosen for one package name; <c>Version</c> and <c>VersionRange</c> are null for a local path.</summary>
    internal sealed record Selection(string Path, string? Version, string? VersionRange, string? Source, string? ArchiveSha256, string RequestedBy);

    private sealed class Node(VelaPackageManifest manifest, string? source)
    {
        public VelaPackageManifest Manifest { get; } = manifest;

        public string? Source { get; } = source;

        public List<Node> Dependencies { get; } = [];

        public VisitState State { get; set; }
    }

    private enum VisitState
    {
        New,
        Visiting,
        Visited
    }
}
