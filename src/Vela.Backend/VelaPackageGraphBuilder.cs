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
/// error, because two versions of one module cannot be linked together. It must also ask the same registry: whoever publishes
/// in one cannot take the place of a package of another. Only the application chooses the registry of a package for all.
/// <para>
/// A package is located as soon as somebody asks for it, so several arrive at the same time. The choices do not depend on which
/// one arrives first: they are made in the order above, and the same is true of the error when there is one.
/// </para>
/// </remarks>
internal sealed class VelaPackageGraphBuilder(
    IReadOnlyDictionary<string, VelaPackageLockPackage> locked,
    Func<VelaPackageRequest, CancellationToken, ValueTask<VelaLocatedPackage>> locate)
{
    private readonly Dictionary<VelaPackageRequest, Task<VelaLocatedPackage>> _located = [];
    private readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Selection> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private Node? _application;

    // Reading the user's settings is only worth it when a dependency has no registry of its own.
    private readonly Lazy<string?> _defaultSource = new(ReadDefaultSource);

    public async ValueTask<VelaPackageGraph> BuildAsync(string rootManifestPath, CancellationToken cancellationToken = default)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            return await SelectAsync(rootManifestPath, stopping.Token).ConfigureAwait(false);
        }
        finally
        {
            // After an error nobody needs the others, and none of them goes on when this returns.
            await stopping.CancelAsync().ConfigureAwait(false);
            Task pending = Task.WhenAll(_located.Values);
            await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async ValueTask<VelaPackageGraph> SelectAsync(string rootManifestPath, CancellationToken cancellationToken)
    {
        var root = _application = Add(rootManifestPath, source: null, published: false, cancellationToken);
        var pending = new Queue<Node>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var node))
        {
            foreach (var dependency in node.Manifest.Dependencies)
            {
                var (path, source) = dependency.VersionRange is null
                    ? (SelectLocal(node, dependency), node.Source)
                    : await SelectRegistryAsync(node, dependency, cancellationToken).ConfigureAwait(false);
                if (!_nodes.TryGetValue(path, out var target))
                {
                    target = Add(path, source, published: dependency.VersionRange is not null, cancellationToken);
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

    private Node Add(string manifestPath, string? source, bool published, CancellationToken cancellationToken)
    {
        var node = new Node(VelaPackageResolver.LoadManifest(manifestPath), source, published);
        _nodes.Add(manifestPath, node);

        // Nodes are added in the order in which they are visited, so the first one that asks for a package here is also the first
        // one there, with the same request. What a published package may not ask for is left for the visit, which refuses it.
        foreach (var dependency in node.Manifest.Dependencies)
        {
            if (_requested.Add(dependency.Name) && dependency.VersionRange is not null
                && SourceOf(node, dependency) is { } registry && (!published || VelaRegistrySource.IsSame(source, registry)))
            {
                _ = LocateAsync(CreateRequest(node, dependency, registry), cancellationToken);
            }
        }

        return node;
    }

    private Task<VelaLocatedPackage> LocateAsync(VelaPackageRequest request, CancellationToken cancellationToken)
    {
        if (!_located.TryGetValue(request, out var located))
        {
            _located.Add(request, located = StartAsync());
        }

        return located;

        // Whatever fails, also before the first wait, is reported when the package is visited.
        async Task<VelaLocatedPackage> StartAsync() => await locate(request, cancellationToken).ConfigureAwait(false);
    }

    private string SelectLocal(Node node, VelaPackageDependency dependency)
    {
        if (node.IsPublished)
        {
            throw new VelaPackageException(
                $"'{node.Manifest.Name}' comes from a registry and uses '{dependency.Name}' from the local path '{dependency.Path}'. "
                + "A published package can only depend on packages of its registry. Use another version of it, or tell its author.");
        }

        var path = VelaPackageResolver.ResolveManifestPath(dependency.Path);
        if (!_selected.TryGetValue(dependency.Name, out var selection))
        {
            _selected.Add(dependency.Name, new Selection(path, null, null, null, null, node.Manifest.Name, ReferenceEquals(node, _application)));
        }
        else if (selection.VersionRange is not null)
        {
            throw new VelaPackageException(
                $"'{node.Manifest.Name}' uses '{dependency.Name}' from a local path, but '{selection.RequestedBy}' uses it from a registry. "
                + "Declare the local path in the application as well.");
        }

        return path;
    }

    private async ValueTask<(string Path, string? Source)> SelectRegistryAsync(Node node, VelaPackageDependency dependency, CancellationToken cancellationToken)
    {
        var range = dependency.VersionRange!;
        if (_selected.TryGetValue(dependency.Name, out var selection))
        {
            var version = selection.Version ?? VelaPackageResolver.LoadManifest(selection.Path).Version;
            if (!Accepts(range, version))
            {
                throw new VelaPackageException(
                    $"'{node.Manifest.Name}' needs '{dependency.Name}' {range}, but '{selection.RequestedBy}' selected version {version}. "
                    + $"Declare a version of '{dependency.Name}' that both accept in the application.");
            }

            return selection.VersionRange is null || selection.IsChosenByApplication || VelaRegistrySource.IsSame(selection.Source, SourceOf(node, dependency))
                ? (selection.Path, selection.Source)
                : throw new VelaPackageException(
                    $"'{node.Manifest.Name}' needs '{dependency.Name}' from {SourceOf(node, dependency)}, but '{selection.RequestedBy}' uses the one of {selection.Source}. "
                    + $"Two packages can have the same name there. Declare '{dependency.Name}' in the application, with the registry that you trust for it.");
        }

        var source = SourceOf(node, dependency);
        if (node.IsPublished && !VelaRegistrySource.IsSame(node.Source, source))
        {
            throw new VelaPackageException(
                $"'{node.Manifest.Name}' comes from {node.Source} and asks another registry, {source}, for '{dependency.Name}'. "
                + $"A published package can only depend on packages of its registry. If you trust the other one, declare '{dependency.Name}' in the application.");
        }

        var (directory, archive) = await LocateAsync(CreateRequest(node, dependency, source), cancellationToken).ConfigureAwait(false);
        var path = VelaPackageResolver.ResolveManifestPath(directory);
        _selected.Add(dependency.Name, new Selection(path, Path.GetFileName(directory), range, source, archive, node.Manifest.Name, ReferenceEquals(node, _application)));
        return (path, source);
    }

    private VelaPackageRequest CreateRequest(Node node, VelaPackageDependency dependency, string? source)
    {
        // The lock is a file that anybody can edit, so its version counts only when the range accepts it.
        var range = dependency.VersionRange!;
        var entry = locked.TryGetValue(dependency.Name, out var recorded) && string.Equals(recorded.Source, source, StringComparison.Ordinal) ? recorded : null;
        var lockedVersion = string.Equals(entry?.VersionRange, range, StringComparison.Ordinal) && Accepts(range, entry!.Version) ? entry.Version : null;
        var lockedArchive = entry?.ArchiveHash is { } hash ? new VelaLockedArchive(entry.Version, hash) : null;
        return new VelaPackageRequest(dependency.Name, range, source, lockedVersion, node.Manifest.ManifestPath, lockedArchive);
    }

    // A published package does not repeat its registry: its dependencies come from the one it came from.
    private string? SourceOf(Node node, VelaPackageDependency dependency) => dependency.Source ?? node.Source ?? _defaultSource.Value;

    private static bool Accepts(string range, string version) =>
        SemVer.TryParse(version, out var parsed) && (SemVer.Satisfies(parsed, range) || range.Trim() == version);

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
    internal sealed record Selection(string Path, string? Version, string? VersionRange, string? Source, string? ArchiveSha256, string RequestedBy, bool IsChosenByApplication);

    private sealed class Node(VelaPackageManifest manifest, string? source, bool isPublished)
    {
        public VelaPackageManifest Manifest { get; } = manifest;

        public string? Source { get; } = source;

        /// <summary>Whether it came from a registry, so somebody else wrote its manifest.</summary>
        public bool IsPublished { get; } = isPublished;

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
