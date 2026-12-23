using Vela.Packages;

namespace Vela.Backend;

/// <summary>Downloads and verifies every registry package that a project needs, and records the versions in <c>vela.lock</c>.</summary>
public static class VelaPackageRestorer
{
    /// <summary>Restores the whole dependency graph of a project.</summary>
    /// <param name="packagePath">The package directory or its <c>vela.toml</c>.</param>
    /// <param name="client">The client that downloads and verifies packages.</param>
    /// <param name="update">
    /// Selects the packages that may move to a newer version. The others keep the locked version while their range and
    /// registry are the same. <see langword="null"/> keeps every locked version.
    /// </param>
    /// <param name="lockedOnly">
    /// Whether the lock file must already record everything: the restore then fails instead of writing it.
    /// </param>
    /// <param name="cancellationToken">Cancels the restore.</param>
    /// <returns>The resolved graph.</returns>
    /// <exception cref="VelaPackageException">The graph is invalid.</exception>
    /// <exception cref="VelaRegistryRestoreException">A package cannot be found, downloaded or verified.</exception>
    public static async Task<VelaPackageGraph> RestoreAsync(
        string packagePath, VelaRestoreClient client, Func<string, bool>? update = null, bool lockedOnly = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var manifestPath = VelaPackageResolver.ResolveManifestPath(packagePath);
        var locked = VelaPackageResolver.ReadLock(manifestPath);
        if (update is not null)
        {
            locked = locked.Where(entry => !update(entry.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        }

        var graph = await new VelaPackageGraphBuilder(locked, request => LocateAsync(client, request, cancellationToken)).BuildAsync(manifestPath).ConfigureAwait(false);
        if (lockedOnly)
        {
            VelaPackageResolver.EnsureLockIsCurrent(graph, locked);
        }
        else
        {
            VelaPackageResolver.WriteLockFile(graph);
        }

        return graph;
    }

    private static async ValueTask<VelaLocatedPackage> LocateAsync(VelaRestoreClient client, VelaPackageRequest request, CancellationToken cancellationToken)
    {
        if (request.Source is null)
        {
            throw new VelaPackageException(
                $"Dependency '{request.Name}' in '{request.ManifestPath}' names no registry, and there is no default one. Write "
                + $"'{request.Name} = {{ version = \"{request.VersionRange}\", source = \"https://HOST/v3/index.json\" }}', or set a default with "
                + "'vela package source https://HOST/v3/index.json'.");
        }

        try
        {
            var restored = await client.RestoreAsync(
                request.Name, request.LockedVersion ?? request.VersionRange, request.Source, request.LockedArchive, cancellationToken).ConfigureAwait(false);
            return new VelaLocatedPackage(restored.Path, restored.ArchiveSha256);
        }
        catch (VelaLockedArchiveException exception)
        {
            throw new VelaRegistryRestoreException(
                $"{exception.Message} To accept the new archive, run 'vela package update' in the project; to keep the old one, restore on a machine that still has it in its cache"
                + " or ask the author for a new version.", exception);
        }
        catch (VelaRegistryRestoreException exception) when (request.LockedVersion is not null)
        {
            throw new VelaRegistryRestoreException(
                $"{exception.Message} vela.lock pins '{request.Name}' to {request.LockedVersion}; 'vela package update' may choose another version.", exception);
        }
    }
}
