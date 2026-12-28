using Vela.Packages;

namespace Vela.Backend;

/// <summary>Downloads and verifies every registry package that a project needs, and records the versions in <c>vela.lock</c>.</summary>
public static class VelaPackageRestorer
{
    // Enough to hide the wait for the network, and few enough for a small registry.
    private const int MaxConcurrentPackages = 8;

    /// <summary>Restores the whole dependency graph of a project.</summary>
    /// <param name="packagePath">The package directory or its <c>vela.toml</c>.</param>
    /// <param name="client">The client that downloads and verifies packages.</param>
    /// <param name="update">
    /// Selects the packages that may move to a newer version. The others keep the locked version while their range and
    /// registry are the same. <see langword="null"/> keeps every locked version. The recorded archives always count.
    /// </param>
    /// <param name="lockedOnly">
    /// Whether the lock file must already record everything: the restore then fails instead of writing it.
    /// </param>
    /// <param name="offline">Whether to use only the cache. Without it, the registry is asked for what the cache does not have.</param>
    /// <param name="cancellationToken">Cancels the restore.</param>
    /// <returns>The resolved graph.</returns>
    /// <exception cref="VelaPackageException">The graph is invalid.</exception>
    /// <exception cref="VelaRegistryRestoreException">A package cannot be found, downloaded or verified.</exception>
    public static async Task<VelaPackageGraph> RestoreAsync(
        string packagePath, VelaRestoreClient client, Func<string, bool>? update = null, bool lockedOnly = false, bool offline = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var manifestPath = VelaPackageResolver.ResolveManifestPath(packagePath);
        var locked = VelaPackageResolver.ReadLock(manifestPath);
        if (update is not null)
        {
            // Without its range an entry pins no version. Its archive stays: a routine update must not accept another one.
            locked = locked.ToDictionary(
                static entry => entry.Key, entry => update(entry.Key) ? entry.Value with { VersionRange = null } : entry.Value, StringComparer.OrdinalIgnoreCase);
        }

        using var slots = new SemaphoreSlim(MaxConcurrentPackages);
        var graph = await new VelaPackageGraphBuilder(locked, LocateInSlotAsync).BuildAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        if (lockedOnly)
        {
            VelaPackageResolver.EnsureLockIsCurrent(graph, locked);
        }
        else
        {
            VelaPackageResolver.WriteLockFile(graph);
        }

        return graph;

        async ValueTask<VelaLocatedPackage> LocateInSlotAsync(VelaPackageRequest request, CancellationToken stopping)
        {
            await slots.WaitAsync(stopping).ConfigureAwait(false);
            try
            {
                // To check or extract the files of a package is work for the processor, so each one gets a thread.
                return await Task.Run(() => LocateAsync(client, request, offline, stopping), stopping).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }
    }

    private static async Task<VelaLocatedPackage> LocateAsync(
        VelaRestoreClient client, VelaPackageRequest request, bool offline, CancellationToken cancellationToken)
    {
        if (request.Source is null)
        {
            throw new VelaPackageException(
                $"Dependency '{request.Name}' in '{request.ManifestPath}' names no registry, and there is no default one. Write "
                + $"'{request.Name} = {{ version = \"{request.VersionRange}\", source = \"https://HOST/v3/index.json\" }}', or set a default with "
                + "'vela package source https://HOST/v3/index.json'.");
        }

        // What the lock file records needs no registry: its hash says which archive it is.
        if (request.LockedArchive is { } archive && archive.Version == request.LockedVersion && client.FindLocked(request.Name, request.Source, archive, cancellationToken) is { } cached)
        {
            return new VelaLocatedPackage(cached.Path, cached.ArchiveSha256);
        }

        if (offline)
        {
            const string Remedy = "Run 'vela package restore' without --offline";
            var copy = VelaPackageResolver.FindInCache(request, client.Cache, Remedy);
            return client.IsTrustedCopy(request.Name, Path.GetFileName(copy.Directory), copy.ArchiveSha256, request.Source, cancellationToken)
                ? copy
                : throw new VelaPackageException(
                    $"The copy of '{request.Name}' {Path.GetFileName(copy.Directory)} in the package cache was not verified with the root that you trust now for '{request.Source}'. {Remedy}.");
        }

        try
        {
            var restored = await client.RestoreAsync(request.Name, request.Wanted, request.Source, request.LockedArchive, cancellationToken).ConfigureAwait(false);

            // A lock file names its version as much as a range does.
            return new VelaLocatedPackage(restored.Path, restored.ArchiveSha256, restored.IsUnlisted && request.LockedVersion is null);
        }
        catch (VelaLockedArchiveException exception)
        {
            throw new VelaRegistryRestoreException(
                $"{exception.Message} To accept the new archive, delete the entry of '{request.Name}' from vela.lock and run 'vela package restore'. "
                + "A computer that already has the old one in its cache can still build with it.", exception);
        }
        catch (VelaRegistryRestoreException exception) when (request.LockedVersion is not null)
        {
            throw new VelaRegistryRestoreException(
                $"{exception.Message} vela.lock pins '{request.Name}' to {request.LockedVersion}; 'vela package update' may choose another version.", exception);
        }
    }
}
