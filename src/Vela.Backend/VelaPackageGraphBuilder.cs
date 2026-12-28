using System.Runtime.ExceptionServices;
using Vela.Packages;

namespace Vela.Backend;

/// <summary>One registry dependency that must be located on disk.</summary>
/// <param name="Name">The package name.</param>
/// <param name="VersionRange">The range of whoever asks first.</param>
/// <param name="Versions">The accepted versions: that range, and those of the packages that did not accept another version.</param>
/// <param name="Source">The registry, or <see langword="null"/> when neither the manifests nor the user name one.</param>
/// <param name="LockedVersion">The version recorded in the lock file for the same range and registry.</param>
/// <param name="ManifestPath">The manifest that declares the dependency.</param>
/// <param name="LockedArchive">
/// The archive recorded in the lock file for the same registry. It also applies when the range changed and the same version
/// is chosen again, because a version never changes.
/// </param>
internal sealed record VelaPackageRequest(
    string Name, string VersionRange, VelaVersionRanges Versions, string? Source, string? LockedVersion, string ManifestPath, VelaLockedArchive? LockedArchive)
{
    /// <summary>Gets what to look for: the recorded version when there is one.</summary>
    public VelaVersionRanges Wanted => LockedVersion is null ? Versions : new VelaVersionRanges(LockedVersion);
}

/// <summary>A registry package on disk.</summary>
/// <param name="Directory">The extracted package; its name is the version.</param>
/// <param name="ArchiveSha256">The hash of its archive, or <see langword="null"/> when it has none.</param>
/// <param name="IsUnlisted">Whether its author unlisted the version, so it was located only because a range or the lock file names it.</param>
internal readonly record struct VelaLocatedPackage(string Directory, string? ArchiveSha256, bool IsUnlisted = false);

/// <summary>
/// Selects one version of each package and orders the graph. Building, which only reads the cache, and restoring, which
/// downloads, share this code, so they always agree on the versions.
/// </summary>
/// <remarks>
/// Packages are visited breadth first, so a version that the application asks for directly is chosen before any that its
/// dependencies ask for. A later request for the same package must accept the chosen version, because two versions of one module
/// cannot be linked together. When it does not, the selection starts again and that package has to satisfy this range as well,
/// so the result is the newest version that both accept, or an error when there is none. A later request must also ask the same
/// registry: whoever publishes in one cannot take the place of a package of another. Only the application chooses the registry
/// of a package for all.
/// <para>
/// The package that did not accept a version may not be in the final graph, because its own version changed later. What it asked
/// for is then forgotten and the selection starts once more, so it neither holds back a version nor causes an error. For the same
/// reason, a problem with what a dependency asks for is an error only when everybody else was visited and that dependency stays.
/// </para>
/// <para>
/// A package is located as soon as somebody asks for it, so several arrive at the same time. The choices do not depend on which
/// one arrives first: they are made in the order above, and the same is true of the error when there is one.
/// </para>
/// </remarks>
internal sealed class VelaPackageGraphBuilder(
    IReadOnlyDictionary<string, VelaPackageLockPackage> locked,
    Func<VelaPackageRequest, CancellationToken, ValueTask<VelaLocatedPackage>> locate)
{
    // A graph has few conflicts, and each one starts the selection again. The limit is for packages written to have no end.
    private const int MaxSelections = 100;

    private readonly List<Refusal> _refusals = [];
    private readonly HashSet<(string Package, string RequesterPath)> _forgotten = [];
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
            VelaPackageGraph? found = null;
            for (var selections = 1; selections <= MaxSelections; selections++)
            {
                _selected.Clear();
                _nodes.Clear();
                _requested.Clear();
                try
                {
                    if (await SelectAsync(rootManifestPath, stopping.Token).ConfigureAwait(false) is { } graph)
                    {
                        var unwanted = FindUnlistedForNobody();
                        if (!ForgetAbsent())
                        {
                            return unwanted is null ? graph : found ?? throw NoCommonVersion(unwanted.Explanation, unwanted.Package);
                        }

                        found = unwanted is null ? graph : found;
                    }
                }
                catch (Exception exception) when (found is not null && IsAboutPackages(exception))
                {
                    // A newer version of a package has a problem of its own, and the graph before this attempt was complete.
                    return found;
                }
            }

            return found ?? throw new VelaPackageException(
                $"The versions of the packages were chosen {MaxSelections} times, and each time one of them did not accept another. "
                + $"Write narrower ranges in the application. {_refusals.LastOrDefault()?.Explanation}".TrimEnd());
        }
        finally
        {
            // After an error nobody needs the others, and none of them goes on when this returns.
            await stopping.CancelAsync().ConfigureAwait(false);
            Task pending = Task.WhenAll(_located.Values);
            await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Selects the whole graph, or returns <see langword="null"/> when the selection has to start again.</summary>
    private async ValueTask<VelaPackageGraph?> SelectAsync(string rootManifestPath, CancellationToken cancellationToken)
    {
        var root = _application = Add(rootManifestPath, source: null, published: false, cancellationToken);
        var pending = new Queue<Node>();
        pending.Enqueue(root);
        ExceptionDispatchInfo? problem = null;
        while (pending.TryDequeue(out var node))
        {
            foreach (var dependency in node.Manifest.Dependencies)
            {
                try
                {
                    if (!await VisitAsync(node, dependency, pending, cancellationToken).ConfigureAwait(false))
                    {
                        return null;
                    }
                }
                catch (Exception exception) when (node != root && IsAboutPackages(exception))
                {
                    // Whoever is visited later may ask for another version of the package that has this problem.
                    problem ??= ExceptionDispatchInfo.Capture(exception);
                }
            }
        }

        if (problem is not null)
        {
            if (ForgetAbsent())
            {
                return null;
            }

            problem.Throw();
        }

        var ordered = new List<VelaPackageManifest>(_nodes.Count);
        Order(root, ordered);
        return new VelaPackageGraph(root.Manifest, ordered, Path.Combine(root.Manifest.RootDirectory, "vela.lock"))
        {
            Registry = _selected.Values
                .Where(static selection => selection.VersionRange is not null)
                .ToDictionary(static selection => selection.Path, StringComparer.OrdinalIgnoreCase),
            Adjusted = [.. _refusals
                .Where(refusal => _nodes.ContainsKey(refusal.RequesterPath) && DecidesVersion(refusal, _selected[refusal.Package].Version))
                .GroupBy(static refusal => refusal.Package, StringComparer.OrdinalIgnoreCase)
                .Select(refusals => refusals.Last())
                .Select(refusal => new VelaAdjustedPackage(refusal.Package, _selected[refusal.Package].Version!, refusal.Requester, refusal.Range))]
        };

        // It keeps the package below the version that it refused, or it names the version, which may be one that is not listed.
        // A local path has no version to choose.
        static bool DecidesVersion(Refusal refusal, string? selected) =>
            SemVer.TryParse(selected ?? "", out var version) && (refusal.Version > version || new VelaVersionRanges(refusal.Range).NameExactly(version));
    }

    /// <summary>
    /// Finds who asked for a version that its author unlisted, when that package is not in the graph and nobody there names the
    /// version. A graph like that is not a result. When no package asked for it, the lock file has that version, and it stays.
    /// </summary>
    private Refusal? FindUnlistedForNobody()
    {
        foreach (var (package, selection) in _selected)
        {
            if (selection.IsUnlisted && SemVer.TryParse(selection.Version!, out var version)
                && !_nodes.Values.Any(node => node.Manifest.Dependencies.Any(dependency =>
                    dependency.Name.Equals(package, StringComparison.OrdinalIgnoreCase)
                    && dependency.VersionRange is { } range && new VelaVersionRanges(range).NameExactly(version))))
            {
                return _refusals.FindLast(refusal => refusal.IsFor(package) && new VelaVersionRanges(refusal.Range).NameExactly(version));
            }
        }

        return null;
    }

    private static VelaPackageException NoCommonVersion(string explanation, string package) =>
        new($"{explanation} No version is accepted by all. Use versions of these packages that accept the same '{package}'.");

    /// <summary>Whether an error is about what the packages ask for, and not about the network, the trust or the disk.</summary>
    private static bool IsAboutPackages(Exception exception) =>
        exception is VelaPackageException or VelaRegistryRestoreException { HasNoVersion: true };

    /// <summary>Selects a dependency and adds it to the graph.</summary>
    /// <returns><see langword="false"/> when the selection has to start again, because there may be a version that everybody accepts.</returns>
    private async ValueTask<bool> VisitAsync(Node node, VelaPackageDependency dependency, Queue<Node> pending, CancellationToken cancellationToken)
    {
        var (path, source) = dependency.VersionRange is null
            ? (SelectLocal(node, dependency), node.Source)
            : await SelectRegistryAsync(node, dependency, cancellationToken).ConfigureAwait(false);
        if (path is null)
        {
            return false;
        }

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
        return true;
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
                _ = LocateAsync(CreateRequest(node, dependency, registry, FindRefusals(dependency)), cancellationToken);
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
            _selected.Add(dependency.Name, new Selection(path, null, null, null, null, node.Manifest.Name, ReferenceEquals(node, _application), IsUnlisted: false));
        }
        else if (selection.VersionRange is not null)
        {
            throw new VelaPackageException(
                $"'{node.Manifest.Name}' uses '{dependency.Name}' from a local path, but '{selection.RequestedBy}' uses it from a registry. "
                + "Declare the local path in the application as well.");
        }

        return path;
    }

    /// <summary>Selects the version of a package. The path is <see langword="null"/> when the selection has to start again.</summary>
    private async ValueTask<(string? Path, string? Source)> SelectRegistryAsync(Node node, VelaPackageDependency dependency, CancellationToken cancellationToken)
    {
        var ranges = new VelaVersionRanges(dependency.VersionRange!);
        if (_selected.TryGetValue(dependency.Name, out var selection))
        {
            var version = selection.Version ?? VelaPackageResolver.LoadManifest(selection.Path).Version;
            if (!SemVer.TryParse(version, out var parsed) || !ranges.Accept(parsed))
            {
                var explanation = $"'{node.Manifest.Name}' needs '{dependency.Name}' {dependency.VersionRange}, but '{selection.RequestedBy}' selected version {version}.";
                var manifestPath = node.Manifest.ManifestPath;
                if (selection.VersionRange is null || parsed is null
                    || _refusals.Exists(refusal => refusal.RequesterPath == manifestPath && refusal.IsFor(dependency.Name)))
                {
                    // Nobody chooses the version of a local path, and what is known already could not be taken into account.
                    throw NoCommonVersion(explanation, dependency.Name);
                }

                _refusals.Add(new Refusal(dependency.Name, dependency.VersionRange!, node.Manifest.Name, manifestPath, parsed, explanation));
                return (null, null);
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

        var (directory, archive, isUnlisted) = await LocateAcceptedAsync(node, dependency, source, cancellationToken).ConfigureAwait(false);
        var path = VelaPackageResolver.ResolveManifestPath(directory);
        _selected.Add(
            dependency.Name,
            new Selection(path, Path.GetFileName(directory), dependency.VersionRange, source, archive, node.Manifest.Name, ReferenceEquals(node, _application), isUnlisted));
        return (path, source);
    }

    /// <summary>
    /// Locates a version that a dependency accepts, and also everybody that refused another one. When there is none, the last ones
    /// do not count: they get their problem when they are visited, if they still are in the graph then.
    /// </summary>
    private async ValueTask<VelaLocatedPackage> LocateAcceptedAsync(Node node, VelaPackageDependency dependency, string? source, CancellationToken cancellationToken)
    {
        var refusals = FindRefusals(dependency);
        while (true)
        {
            try
            {
                return await LocateAsync(CreateRequest(node, dependency, source, refusals), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (refusals.Count > 0
                && exception is VelaPackageException { HasNoVersion: true } or VelaRegistryRestoreException { HasNoVersion: true })
            {
                refusals.RemoveAt(refusals.Count - 1);
            }
        }
    }

    private List<Refusal> FindRefusals(VelaPackageDependency dependency) => _refusals.FindAll(refusal => refusal.IsFor(dependency.Name));

    /// <summary>Forgets what was asked for by packages that this selection does not have. Each time counts once, so it ends.</summary>
    /// <returns>Whether something was forgotten, so another selection can be better.</returns>
    private bool ForgetAbsent() => _refusals.RemoveAll(refusal =>
        !_nodes.ContainsKey(refusal.RequesterPath) && _forgotten.Add((refusal.Package, refusal.RequesterPath))) > 0;

    private VelaPackageRequest CreateRequest(Node node, VelaPackageDependency dependency, string? source, List<Refusal> refusals)
    {
        var range = dependency.VersionRange!;
        var accepted = new VelaVersionRanges([range, .. refusals.Select(static refusal => refusal.Range)]);

        // The lock is a file that anybody can edit, so its version counts only when the range accepts it.
        var entry = locked.TryGetValue(dependency.Name, out var recorded) && string.Equals(recorded.Source, source, StringComparison.Ordinal) ? recorded : null;
        var lockedVersion = string.Equals(entry?.VersionRange, range, StringComparison.Ordinal)
            && SemVer.TryParse(entry!.Version, out var parsed) && accepted.Accept(parsed) ? entry.Version : null;
        var lockedArchive = entry?.ArchiveHash is { } hash ? new VelaLockedArchive(entry.Version, hash) : null;
        return new VelaPackageRequest(dependency.Name, range, accepted, source, lockedVersion, node.Manifest.ManifestPath, lockedArchive);
    }

    // A published package does not repeat its registry: its dependencies come from the one it came from.
    private string? SourceOf(Node node, VelaPackageDependency dependency) => dependency.Source ?? node.Source ?? _defaultSource.Value;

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
    internal sealed record Selection(string Path, string? Version, string? VersionRange, string? Source, string? ArchiveSha256, string RequestedBy, bool IsChosenByApplication, bool IsUnlisted);

    /// <summary>A range that did not accept the version chosen for a package.</summary>
    /// <param name="Package">The package.</param>
    /// <param name="Range">The range.</param>
    /// <param name="Requester">The package that asked for it.</param>
    /// <param name="RequesterPath">Its manifest, which is another one in each version.</param>
    /// <param name="Version">The version that was chosen.</param>
    /// <param name="Explanation">The same for the user, in a sentence.</param>
    private sealed record Refusal(string Package, string Range, string Requester, string RequesterPath, SemVer Version, string Explanation)
    {
        public bool IsFor(string package) => Package.Equals(package, StringComparison.OrdinalIgnoreCase);
    }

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
