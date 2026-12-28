using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;

namespace Vela.Packages;

/// <summary>The trust between this user and one registry.</summary>
/// <param name="Source">The normalized registry source.</param>
/// <param name="Fingerprint">The fingerprint of the root the registry serves now.</param>
/// <param name="PreviousFingerprint">The root that was already pinned, or <see langword="null"/> when none was.</param>
/// <param name="RecordPath">Where the trust is stored.</param>
public sealed record VelaRegistryTrust(string Source, string Fingerprint, string? PreviousFingerprint, string RecordPath);

/// <summary>Thrown when registry restore fails.</summary>
public class VelaRegistryRestoreException : Exception
{
    /// <summary>Creates a restore exception.</summary>
    public VelaRegistryRestoreException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a restore exception with an inner cause.</summary>
    public VelaRegistryRestoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets whether the registry answered and has no version that satisfies the ranges.</summary>
    public bool HasNoVersion { get; init; }

    /// <summary>Gets how long to wait before the same request may work, or <see langword="null"/> when it would fail again.</summary>
    internal TimeSpan? RetryAfter { get; init; }
}

/// <summary>The registry has another archive for a version whose archive a lock file records.</summary>
public sealed class VelaLockedArchiveException(string message) : VelaRegistryRestoreException(message);

/// <summary>The archive that a lock file records for one version of a package.</summary>
/// <param name="Version">The locked version.</param>
/// <param name="Sha256">The SHA-256 of its archive, in hexadecimal.</param>
public sealed record VelaLockedArchive(string Version, string Sha256);

/// <summary>Result of restoring one package from a registry.</summary>
public sealed record VelaRestoredPackage(
    string Name,
    string Version,
    string Path,
    VelaPackageManifest Manifest)
{
    /// <summary>Gets the SHA-256 of the restored archive, or <see langword="null"/> for a version kept as a directory.</summary>
    public string? ArchiveSha256 { get; init; }

    /// <summary>Gets whether its registry says that the author unlisted the version. Only a range that names it chooses it.</summary>
    public bool IsUnlisted { get; init; }
}

/// <summary>Registry client supporting local file registries and HTTP(S) registries verified with TUF metadata.</summary>
/// <remarks>
/// Registries must serve TUF metadata unless an explicit unsigned opt-in is set. A file registry is verified when it
/// has a <c>tuf</c> directory. A verified registry of either kind has its version chosen
/// from the signed targets: the unsigned <c>packages/&lt;name&gt;/index.json</c> and the version directories on disk
/// never choose it. Either way, once a root is pinned for a source (see <see cref="VelaRestoreOptions"/>) missing or invalid
/// metadata fails the restore. <c>tuf/root.json</c> is the latest root; rotations are followed one version at a time
/// through <c>tuf/&lt;version&gt;.root.json</c>.
/// </remarks>
public sealed class VelaRestoreClient : IDisposable
{
    private const long MaxMetadataBytes = 32L * 1024 * 1024;
    private const int CopyBufferSize = 81_920;

    // An archive must bring this much in each ProgressLimit, or end. A total time would refuse a large one on a slow network.
    private const int MinimumProgress = 64 * 1024;
    private const string TufDirectoryName = "tuf";
    private const string RootFileName = "root.json";
    private const string TargetsFileName = "targets.json";
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdef");

    private readonly VelaPackageCache _cache;
    private readonly VelaRestoreOptions _options;
    private readonly TufTrustStore _trustStore;
    private readonly HttpClient _http;

    // The registries that are being opened or stay open, by source. It is also the lock of its own content.
    private readonly Dictionary<string, Task<OpenRegistry>> _registries = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _closing = new();
    private TufTrustedRoot? _explicitRoot;

    /// <summary>Initializes a client with the default cache location and options from the environment.</summary>
    public VelaRestoreClient()
        : this(new VelaPackageCache(), VelaRestoreOptions.FromEnvironment(), handler: null)
    {
    }

    /// <summary>Initializes a client with an explicit cache, options from the environment and an optional HTTP handler.</summary>
    public VelaRestoreClient(VelaPackageCache cache, HttpMessageHandler? handler = null)
        : this(cache, VelaRestoreOptions.FromEnvironment(), handler)
    {
    }

    /// <summary>Initializes a client with an explicit cache, trust options and an optional HTTP handler.</summary>
    public VelaRestoreClient(VelaPackageCache cache, VelaRestoreOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        _cache = cache;
        _options = options;
        _trustStore = new TufTrustStore(options.TrustStoreDirectory);
        // Signed targets list every package of a registry, so they are worth compressing.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.MaxResponseContentBufferSize = MaxMetadataBytes;
    }

    /// <summary>Initializes a client with an explicit cache, HTTP handler and trust options (v0.4 constructor order).</summary>
    public VelaRestoreClient(VelaPackageCache cache, HttpMessageHandler? handler, VelaRestoreOptions options)
        : this(cache, options, handler)
    {
    }

    /// <summary>Gets the time in which a download must bring at least 64 KiB or end.</summary>
    internal TimeSpan ProgressLimit { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets the wait before a request that failed is sent again.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets the package cache used by this client.</summary>
    public VelaPackageCache Cache => _cache;

    /// <summary>Restores <paramref name="packageName"/> matching <paramref name="versionRange"/> from <paramref name="registryUrl"/>.</summary>
    /// <exception cref="VelaRegistryRestoreException">
    /// The name or the range is invalid, no version matches, verification fails or the archive is malformed.
    /// </exception>
    public async Task<VelaRestoredPackage> RestoreAsync(
        string packageName,
        string versionRange,
        string registryUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(versionRange);
        return VelaPackageDependencySpec.IsRange(versionRange)
            ? await RestoreAsync(packageName, new VelaVersionRanges(versionRange), registryUrl, locked: null, cancellationToken).ConfigureAwait(false)
            : throw new VelaRegistryRestoreException($"'{versionRange}' is not a range of versions. Write one such as '^1.2.0', '>=1.0.0 <2.0.0' or '1.2.3'.");
    }

    /// <summary>Restores a package and refuses another archive for the version that a lock file records.</summary>
    /// <remarks>Several packages may be restored at the same time: they verify the metadata of their registry only once.</remarks>
    /// <param name="packageName">The package name.</param>
    /// <param name="versions">The accepted versions. The newest one is chosen.</param>
    /// <param name="registryUrl">The registry source.</param>
    /// <param name="locked">The recorded archive; it is compared only when the restore chooses the same version.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <exception cref="VelaLockedArchiveException">The registry has another archive for the locked version.</exception>
    /// <exception cref="VelaRegistryRestoreException">
    /// The name is invalid, no version matches, verification fails or the archive is malformed.
    /// </exception>
    public async Task<VelaRestoredPackage> RestoreAsync(
        string packageName,
        VelaVersionRanges versions,
        string registryUrl,
        VelaLockedArchive? locked,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);

        // The name becomes a directory name and a URL segment, so it is checked before either is built.
        if (!VelaPackageName.IsValid(packageName))
        {
            throw new VelaRegistryRestoreException(VelaPackageName.DescribeInvalidName(packageName));
        }

        var registryUri = VelaRegistrySource.ParseAddress(registryUrl);
        try
        {
            var registry = await OpenAsync(registryUri, cancellationToken).ConfigureAwait(false);
            var cache = _cache.ForRegistry(registryUri);
            return registry.Index is null
                ? await RestoreFromFileRegistryAsync(packageName, versions, registry, registryUri.LocalPath, cache, locked, cancellationToken).ConfigureAwait(false)
                : await RestoreFromHttpRegistryAsync(packageName, versions, registry, registry.Index.Packages, cache, locked, cancellationToken).ConfigureAwait(false);
        }
        catch (TufVerificationException ex)
        {
            throw NotTrusted(registryUri, ex);
        }
        catch (VelaDependencyArchiveException ex)
        {
            throw new VelaRegistryRestoreException(ex.Message, ex);
        }
        catch (InvalidDataException ex)
        {
            throw new VelaRegistryRestoreException($"Package '{packageName}' is malformed: {ex.Message}", ex);
        }
    }

    /// <summary>Finds the archive that a lock file records in the cache, without asking its registry.</summary>
    /// <remarks>
    /// The copy must come from the same registry, and that registry must have been verified with the root that the user trusts now:
    /// whoever trusted a wrong one and starts again does not keep its packages. The hash says which archive it is, so nothing
    /// that the registry answers now could make it another one. Files that changed are extracted again.
    /// </remarks>
    /// <param name="packageName">The package name.</param>
    /// <param name="registryUrl">The registry source.</param>
    /// <param name="locked">The recorded archive.</param>
    /// <param name="cancellationToken">Stops waiting for another command that repairs a package.</param>
    /// <returns>The package, or <see langword="null"/> when the cache does not have that archive from that registry.</returns>
    /// <exception cref="VelaRegistryRestoreException">The address of the registry is not valid, or neither is what the user trusts.</exception>
    public VelaRestoredPackage? FindLocked(string packageName, string registryUrl, VelaLockedArchive locked, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);
        ArgumentNullException.ThrowIfNull(locked);
        var registryUri = VelaRegistrySource.ParseAddress(registryUrl);
        if (!VelaPackageName.IsValid(packageName) || !VelaPackageName.IsValidVersion(locked.Version))
        {
            return null;
        }

        var cache = _cache.ForRegistry(registryUri);
        var sha256 = locked.Sha256.ToLowerInvariant();

        // What is recorded about the copy vouches only for its own archive. The cache can have another one for a moment, or for
        // longer when the command that brought it could not end. Unsigned copies of older versions of vela do not record it.
        return FindTrustedOrigin(cache, registryUri, packageName, locked.Version, cancellationToken) is { } origin
            && (origin.ArchiveSha256 ?? sha256) == sha256
            && cache.TryOpen(packageName, locked.Version, origin with { ArchiveSha256 = sha256 }, cancellationToken)
                ? Describe(packageName, locked.Version, cache.GetPackagePath(packageName, locked.Version), sha256, target: null)
                : null;
    }

    /// <summary>Returns whether the copy of a version in the cache was verified with what the user trusts now, without asking its registry.</summary>
    /// <param name="packageName">The package name.</param>
    /// <param name="version">The version.</param>
    /// <param name="archiveSha256">
    /// The hash of the archive of that copy, or <see langword="null"/> when it has none. Another command can replace the copy after
    /// the caller looked at it, and then the answer is about an archive that the caller does not have.
    /// </param>
    /// <param name="registryUrl">The registry source.</param>
    /// <param name="cancellationToken">Stops waiting for another command that repairs a package.</param>
    /// <exception cref="VelaRegistryRestoreException">The address of the registry is not valid, or neither is what the user trusts.</exception>
    public bool IsTrustedCopy(string packageName, string version, string? archiveSha256, string registryUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);
        var registryUri = VelaRegistrySource.ParseAddress(registryUrl);
        return FindTrustedOrigin(_cache.ForRegistry(registryUri), registryUri, packageName, version, cancellationToken) is { } origin
            && (origin.ArchiveSha256 ?? archiveSha256) == archiveSha256;
    }

    private VelaCopyOrigin? FindTrustedOrigin(
        VelaPackageCache cache, Uri registryUri, string packageName, string version, CancellationToken cancellationToken)
    {
        var source = TufTrustStore.NormalizeSource(registryUri);
        try
        {
            // A root that the user names is read also when the cache has no copy, so a wrong one is always reported.
            var (record, explicitRoot) = ReadTrust(source);
            var origin = cache.WaitForOrigin(packageName, version, cancellationToken);
            if (origin?.Source == source)
            {
                return origin.TrustAnchor is not null && origin.TrustAnchor == (record?.Anchor ?? explicitRoot?.Fingerprint) ? origin : null;
            }

            // A registry with a trusted root never goes back to unsigned copies.
            return origin?.Source == VelaPackageCache.UnsignedMarkerPrefix + source
                && record is null && explicitRoot is null && UnsignedAllowed(isHttp: !registryUri.IsFile) ? origin : null;
        }
        catch (TufVerificationException exception)
        {
            throw NotTrusted(registryUri, exception);
        }
    }

    /// <summary>Pins the root of a registry whose fingerprint the user obtained from a trusted place.</summary>
    /// <param name="registryUrl">The registry source.</param>
    /// <param name="fingerprint">
    /// The expected SHA-256 of a root of the registry, or <see langword="null"/> to only read the one it serves. An
    /// older root of the same registry is accepted too when its rotations lead to the current one.
    /// </param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <exception cref="VelaRegistryRestoreException">The registry has another root, or another root is already pinned.</exception>
    public async Task<VelaRegistryTrust> TrustAsync(string registryUrl, string? fingerprint, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);
        var registryUri = VelaRegistrySource.ParseAddress(registryUrl);
        var expected = fingerprint?.Trim().Replace(":", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        if (expected is not null && (expected.Length != 64 || expected.AsSpan().ContainsAnyExcept(HexDigits)))
        {
            throw new VelaRegistryRestoreException("A root fingerprint is a SHA-256 of 64 hexadecimal digits.");
        }

        var source = TufTrustStore.NormalizeSource(registryUri);
        try
        {
            await using var trustLock = await _trustStore.AcquireLockAsync(source, cancellationToken).ConfigureAwait(false);
            var record = _trustStore.TryLoad(source);
            var trust = new TrustContext(source, _trustStore.GetRecordPath(source), record, ExplicitRoot: null, IsHttp: !registryUri.IsFile, Required: true);
            var tuf = registryUri.IsFile ? null : (await LoadIndexAsync(registryUri, cancellationToken).ConfigureAwait(false)).Tuf;
            var rootJson = tuf is null
                ? ReadMetadataFile(trust, Path.Combine(registryUri.LocalPath, TufDirectoryName, RootFileName))
                : await TryDownloadStringAsync(new Uri(tuf, RootFileName), cancellationToken).ConfigureAwait(false)
                    ?? throw new VelaRegistryRestoreException($"Registry '{source}' is not signed: it has no TUF root.");
            var latest = TufVerifier.ParseRoot(rootJson);
            var served = TufVerifier.LoadTrustedRoot(latest);
            if (expected is null)
            {
                return new VelaRegistryTrust(source, served.Fingerprint, record is null ? null : LoadPinnedRoot(trust, record).Fingerprint, trust.RecordPath);
            }

            if (record is not null)
            {
                var pinned = LoadPinnedRoot(trust, record);
                var current = await WalkRootChainAsync(trust, registryUri, tuf, pinned, latest, cancellationToken).ConfigureAwait(false);
                if (expected != record.Anchor && expected != pinned.Fingerprint && expected != current.Fingerprint)
                {
                    throw new VelaRegistryRestoreException(
                        $"Registry '{source}' is already trusted with root {pinned.Fingerprint}, and {expected} is not that root nor a rotation of it. "
                        + $"Delete '{trust.RecordPath}' only if you checked with the registry's operator that it was replaced.");
                }

                return new VelaRegistryTrust(source, current.Fingerprint, pinned.Fingerprint, trust.RecordPath);
            }

            var anchor = served.Fingerprint == expected
                ? served
                : await FindPublishedRootAsync(trust, registryUri, tuf, expected, latest.Version, cancellationToken).ConfigureAwait(false)
                    ?? throw new VelaRegistryRestoreException(
                        $"Registry '{source}' serves root {served.Fingerprint}, not {expected}. Nothing was trusted. Check the fingerprint with the registry's operator.");
            var trusted = await WalkRootChainAsync(trust, registryUri, tuf, anchor, latest, cancellationToken).ConfigureAwait(false);
            _trustStore.Save(new TufTrustRecord(source, anchor.Fingerprint, trusted.Version, 0, ToJsonElement(trusted.Json)));
            return new VelaRegistryTrust(source, trusted.Fingerprint, null, trust.RecordPath);
        }
        catch (TufVerificationException exception)
        {
            throw NotTrusted(registryUri, exception);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _closing.Cancel();
        _http.Dispose();
    }

    /// <summary>Opens a registry once for all the restores that need it at the same time, which share the result or the error.</summary>
    private Task<OpenRegistry> OpenAsync(Uri registryUri, CancellationToken cancellationToken)
    {
        var source = TufTrustStore.NormalizeSource(registryUri);
        Task<OpenRegistry>? registry;
        lock (_registries)
        {
            if (!_registries.TryGetValue(source, out registry)
                || (registry.IsCompleted && !(registry.IsCompletedSuccessfully && _options.ReuseVerifiedMetadata)))
            {
                // One restore that is cancelled does not stop the others, so only the end of the client stops this.
                registry = Task.Run(() => LoadRegistryAsync(source, registryUri, _closing.Token), _closing.Token);
                _registries[source] = registry;
            }
        }

        return registry.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Reads and verifies the metadata of a registry. Other commands wait only for this, and not for the downloads: what is
    /// verified does not change afterwards.
    /// </summary>
    private async Task<OpenRegistry> LoadRegistryAsync(string source, Uri registryUri, CancellationToken cancellationToken)
    {
        await using var trustLock = await _trustStore.AcquireLockAsync(source, cancellationToken).ConfigureAwait(false);
        if (registryUri.IsFile)
        {
            return await LoadFileRegistryAsync(registryUri, cancellationToken).ConfigureAwait(false);
        }

        var trust = OpenTrust(registryUri, isHttp: true, sourceRequiresTuf: !UnsignedAllowed(isHttp: true));
        var index = await LoadIndexAsync(registryUri, cancellationToken).ConfigureAwait(false);
        return new OpenRegistry(trust, index, await LoadHttpTargetsAsync(trust, registryUri, index.Tuf, cancellationToken).ConfigureAwait(false));
    }

    private Task<VelaServiceIndex> LoadIndexAsync(Uri registryUri, CancellationToken cancellationToken) =>
        RegistryRequest.RetryAsync(() => VelaServiceIndex.LoadAsync(_http, registryUri, cancellationToken), RetryDelay, cancellationToken);

    private async Task<OpenRegistry> LoadFileRegistryAsync(Uri registryUri, CancellationToken cancellationToken)
    {
        var root = registryUri.LocalPath;
        if (!Directory.Exists(root))
        {
            throw new VelaRegistryRestoreException($"File registry root '{root}' does not exist.");
        }

        var tufDirectory = Path.Combine(root, TufDirectoryName);
        var hasTufMetadata = Directory.Exists(tufDirectory)
            && Directory.EnumerateFiles(tufDirectory).Any();
        var trust = OpenTrust(registryUri, isHttp: false, sourceRequiresTuf: hasTufMetadata);
        if (!trust.Required)
        {
            return UnsignedAllowed(isHttp: false)
                ? new OpenRegistry(trust, Index: null, Signed: null)
                : throw new VelaRegistryRestoreException(
                    $"File registry '{trust.Source}' does not provide TUF metadata. Publish signed TUF metadata or set "
                    + $"{VelaRestoreOptions.AllowUnsignedVariable}=1 to allow unsigned registries explicitly.");
        }

        var rootPath = Path.Combine(tufDirectory, RootFileName);
        var targetsPath = Path.Combine(tufDirectory, TargetsFileName);
        // A pinned registry goes on with only a new root, because that root can already retire a key.
        if (File.Exists(rootPath) != File.Exists(targetsPath) && (trust.Record is null || !File.Exists(rootPath)))
        {
            throw IncompleteMetadata(trust);
        }

        return new OpenRegistry(trust, Index: null, await VerifyMetadataAsync(
            trust,
            registryUri,
            tuf: null,
            ReadMetadataFile(trust, rootPath),
            () => File.Exists(targetsPath) ? Task.FromResult(ReadMetadataFile(trust, targetsPath)) : throw IncompleteMetadata(trust),
            cancellationToken).ConfigureAwait(false));
    }

    private static VelaRegistryRestoreException NotTrusted(Uri registryUri, TufVerificationException cause) =>
        new($"Registry '{TufTrustStore.NormalizeSource(registryUri)}' cannot be trusted: {cause.Message}", cause);

    // The operator's fingerprint may be older than the last yearly renewal of the root.
    private async Task<TufTrustedRoot?> FindPublishedRootAsync(
        TrustContext trust, Uri registryUri, Uri? tuf, string fingerprint, int latestVersion, CancellationToken cancellationToken)
    {
        for (var version = latestVersion - 1; version > 0 && latestVersion - version <= TufVerifier.MaxRootRotations; version--)
        {
            var json = await TryReadVersionedRootAsync(trust, registryUri, tuf, version, cancellationToken).ConfigureAwait(false);
            if (json is null)
            {
                return null;
            }

            var root = TufVerifier.LoadTrustedRoot(json);
            if (root.Fingerprint == fingerprint)
            {
                return root;
            }
        }

        return null;
    }

    private async Task<VelaRestoredPackage> RestoreFromFileRegistryAsync(
        string packageName,
        VelaVersionRanges versions,
        OpenRegistry registry,
        string root,
        VelaPackageCache cache,
        VelaLockedArchive? locked,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trust = registry.Trust;
        var packageRoot = Path.Combine(root, packageName);

        // A verified registry chooses the version from its signed targets, exactly like an HTTP registry: removing the
        // newer version directories must not steer the restore to an older version that is still signed.
        string versionText;
        TufTargetFile? target = null;
        if (registry.Signed is { } signed)
        {
            if (!TryResolveSignedVersion(signed.Targets, packageName, versions, out versionText, out var signedTarget))
            {
                var message = NoSignedVersionMessage(trust, packageName, versions);
                throw new VelaRegistryRestoreException(HasVersionDirectory(packageRoot, versions)
                    ? $"{message} Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), so version "
                      + "directories that its signed targets do not list are ignored; publish the version through the signed registry."
                    : message)
                {
                    HasNoVersion = true
                };
            }

            target = signedTarget;
        }
        else if (!Directory.Exists(packageRoot))
        {
            throw new VelaRegistryRestoreException($"Package '{packageName}' was not found in file registry '{root}'.") { HasNoVersion = true };
        }
        else
        {
            versionText = ResolveFileRegistryVersion(packageRoot, versions).ToString();
        }

        var versionDirectory = Path.Combine(packageRoot, versionText);
        if (!Directory.Exists(versionDirectory))
        {
            throw new VelaRegistryRestoreException($"Version '{versionText}' of '{packageName}' was not found in file registry.");
        }

        EnsureLocked(locked, trust, packageName, versionText, target);
        if (TryGetCached(cache, packageName, versionText, registry, target, locked, out var cached, cancellationToken))
        {
            return cached;
        }

        var archivePath = Path.Combine(versionDirectory, $"package{VelaDependencyArchive.Extension}");
        if (!File.Exists(archivePath))
        {
            if (trust.Required)
            {
                throw new VelaRegistryRestoreException(
                    $"Version '{versionText}' of '{packageName}' has no package{VelaDependencyArchive.Extension}, and registry "
                    + $"'{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}); unarchived version "
                    + "directories cannot be verified.");
            }

            var manifestPath = Path.Combine(versionDirectory, "vela.toml");
            if (!File.Exists(manifestPath))
            {
                throw new VelaRegistryRestoreException(
                    $"Version '{versionText}' of '{packageName}' has neither package{VelaDependencyArchive.Extension} nor vela.toml.");
            }

            EnsureLocked(locked, trust, packageName, versionText, sha256: null);
            var manifest = VelaPackageManifest.FromToml(manifestPath);
            var extractedPath = cache.StoreExtracted(
                packageName,
                versionText,
                versionDirectory,
                VelaPackageCache.UnsignedMarkerPrefix + trust.Source,
                cancellationToken);
            return new VelaRestoredPackage(packageName, versionText, extractedPath, manifest);
        }

        using var workspace = RestoreWorkspace.Create();

        // Verify and unpack a private copy, so the registry file cannot change between the two steps.
        await using (var source = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true))
        await using (var copy = new FileStream(workspace.ArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
        {
            await CopyBoundedAsync(source, copy, MaxArchiveBytes(target), archivePath, cancellationToken).ConfigureAwait(false);
        }

        return InstallArchive(cache, registry, packageName, versionText, workspace, target, locked, cancellationToken);
    }

    private async Task<VelaRestoredPackage> RestoreFromHttpRegistryAsync(
        string packageName,
        VelaVersionRanges versions,
        OpenRegistry registry,
        Uri packages,
        VelaPackageCache cache,
        VelaLockedArchive? locked,
        CancellationToken cancellationToken)
    {
        // The signed targets choose the version, so the unsigned index cannot steer the restore to an older version that is
        // still signed, and the signed length bounds the archive download (TUF endless-data protection).
        var trust = registry.Trust;
        string versionText;
        TufTargetFile? target = null;
        if (registry.Signed is not { } signed)
        {
            var version = await ResolveUnsignedHttpVersionAsync(packageName, versions, packages, cancellationToken).ConfigureAwait(false);
            versionText = version.ToString();
        }
        else if (!TryResolveSignedVersion(signed.Targets, packageName, versions, out versionText, out target))
        {
            // Galleries compare names ignoring case and publish them in lower case, so "Acme.Math" finds "acme.math".
            var published = packageName.ToLowerInvariant();
            if (published == packageName || !TryResolveSignedVersion(signed.Targets, published, versions, out versionText, out target))
            {
                throw new VelaRegistryRestoreException(NoSignedVersionMessage(trust, packageName, versions)) { HasNoVersion = true };
            }

            packageName = published;
        }

        EnsureLocked(locked, trust, packageName, versionText, target);
        if (TryGetCached(cache, packageName, versionText, registry, target, locked, out var cached, cancellationToken))
        {
            return cached;
        }

        var archiveUrl = new Uri(packages, $"packages/{packageName}/{versionText}/package{VelaDependencyArchive.Extension}");
        using var workspace = RestoreWorkspace.Create();
        await DownloadFileAsync(archiveUrl, workspace.ArchivePath, MaxArchiveBytes(target), cancellationToken).ConfigureAwait(false);
        return InstallArchive(cache, registry, packageName, versionText, workspace, target, locked, cancellationToken);
    }

    /// <summary>
    /// Compares the signed hash with the recorded one before anything is downloaded or stored: the cache is shared, and
    /// other projects may need the copy that it has. An unsigned archive has no hash before it arrives.
    /// </summary>
    private static void EnsureLocked(VelaLockedArchive? locked, TrustContext trust, string packageName, string versionText, TufTargetFile? target)
    {
        if (target is not null)
        {
            EnsureLocked(locked, trust, packageName, versionText, target.Hashes?.Sha256);
        }
    }

    private static void EnsureLocked(VelaLockedArchive? locked, TrustContext trust, string packageName, string versionText, string? sha256)
    {
        if (locked is not null && locked.Version == versionText && !string.Equals(locked.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new VelaLockedArchiveException(
                $"Registry '{trust.Source}' has another archive for '{packageName}' {versionText} than vela.lock records: "
                + $"its SHA-256 is {sha256 ?? "unknown, because it is not an archive"}, and the lock has {locked.Sha256}. Nothing was restored. A published version never changes, "
                + "so ask the author or the operator of the registry what happened before you trust it.");
        }
    }

    private static VelaRestoredPackage InstallArchive(
        VelaPackageCache cache,
        OpenRegistry registry,
        string packageName,
        string versionText,
        RestoreWorkspace workspace,
        TufTargetFile? target,
        VelaLockedArchive? locked,
        CancellationToken cancellationToken)
    {
        if (target is not null)
        {
            TufVerifier.VerifyArchive(workspace.ArchivePath, target);
        }

        var sha256 = target?.Hashes?.Sha256?.ToLowerInvariant() ?? TufVerifier.ComputeSha256Hex(workspace.ArchivePath);
        EnsureLocked(locked, registry.Trust, packageName, versionText, sha256);
        return Describe(packageName, versionText, cache.Install(packageName, versionText, workspace.ArchivePath, registry.DescribeOrigin(sha256), cancellationToken), sha256, target);
    }

    private static VelaRestoredPackage Describe(string packageName, string versionText, string path, string? archiveSha256, TufTargetFile? target) =>
        new(packageName, versionText, path, VelaPackageManifest.FromToml(Path.Combine(path, "vela.toml")))
        {
            ArchiveSha256 = archiveSha256,
            IsUnlisted = target?.IsUnlisted ?? false
        };

    private static bool TryGetCached(
        VelaPackageCache cache,
        string packageName,
        string versionText,
        OpenRegistry registry,
        TufTargetFile? target,
        VelaLockedArchive? locked,
        [NotNullWhen(true)] out VelaRestoredPackage? restored,
        CancellationToken cancellationToken)
    {
        restored = null;
        var trust = registry.Trust;
        if (!cache.HasExtracted(packageName, versionText))
        {
            return false;
        }

        // The cache is shared by every source, so every restore is scoped to its own provenance: signed
        // restores require the exact verified source, and explicitly unsigned restores require the exact
        // unsigned marker for that same source. Markerless or foreign copies are fetched again.
        if (!IsFrom(cache.ReadVerifiedSource(packageName, versionText), trust.Source, unsignedAllowed: !trust.Required))
        {
            return false;
        }

        string? sha256;
        if (target is not null)
        {
            sha256 = target.Hashes!.Sha256.ToLowerInvariant();
            if (!cache.TryOpen(packageName, versionText, registry.DescribeOrigin(sha256), cancellationToken))
            {
                return false;
            }
        }
        else if (!cache.IsIntact(packageName, versionText, out sha256)
            || (locked is not null && locked.Version == versionText && !string.Equals(locked.Sha256, sha256, StringComparison.OrdinalIgnoreCase)))
        {
            // Another project may have restored it from a registry that changed. Look at what the registry has now.
            return false;
        }

        restored = Describe(packageName, versionText, cache.GetPackagePath(packageName, versionText), sha256, target);
        return true;
    }

    private static bool IsFrom(string? marker, string source, bool unsignedAllowed) =>
        string.Equals(marker, source, StringComparison.Ordinal)
        || (unsignedAllowed && string.Equals(marker, VelaPackageCache.UnsignedMarkerPrefix + source, StringComparison.Ordinal));

    private bool UnsignedAllowed(bool isHttp) =>
        _options.AllowUnsigned || (isHttp ? _options.AllowUnsignedHttp : _options.AllowUnsignedFile);

    /// <summary>Reads what the user trusts for a registry, without asking it and without changing anything.</summary>
    /// <exception cref="VelaRegistryRestoreException">The configured root cannot be read or is not the one of the stored trust.</exception>
    private (TufTrustRecord? Record, TufTrustedRoot? ExplicitRoot) ReadTrust(string source)
    {
        var record = _trustStore.TryLoad(source);
        var explicitRoot = GetExplicitRoot();
        if (record is not null && explicitRoot is not null
            && !string.Equals(record.Anchor, explicitRoot.Fingerprint, StringComparison.Ordinal))
        {
            var pinnedMatchesConfigured = false;
            try
            {
                pinnedMatchesConfigured = string.Equals(
                    TufVerifier.LoadTrustedRoot(record.Root.GetRawText()).Fingerprint,
                    explicitRoot.Fingerprint,
                    StringComparison.Ordinal);
            }
            catch (TufVerificationException)
            {
                // VerifyMetadata reports an invalid pinned root with the record path.
            }

            if (!pinnedMatchesConfigured)
            {
                throw new VelaRegistryRestoreException(
                    $"The configured trusted root does not match the persisted trust for registry '{source}'; trust cannot be reset during restore. "
                    + $"Delete '{_trustStore.GetRecordPath(source)}' only if you intentionally want to establish trust again.");
            }
        }

        return (record, explicitRoot);
    }

    private TrustContext OpenTrust(Uri registryUri, bool isHttp, bool sourceRequiresTuf)
    {
        var source = TufTrustStore.NormalizeSource(registryUri);
        var (record, explicitRoot) = ReadTrust(source);
        if (record is null && explicitRoot is not null)
        {
            // An out-of-band bootstrap is durable configuration, not trust-on-first-use: persist it before
            // contacting the registry so a later change to the configured file cannot silently reset trust.
            record = new TufTrustRecord(
                source,
                explicitRoot.Fingerprint,
                explicitRoot.Version,
                0,
                ToJsonElement(explicitRoot.Json));
            _trustStore.Save(record);
        }
        return new TrustContext(
            source,
            _trustStore.GetRecordPath(source),
            record,
            explicitRoot,
            isHttp,
            sourceRequiresTuf || record is not null || explicitRoot is not null);
    }

    private TufTrustedRoot? GetExplicitRoot()
    {
        var path = _options.TrustedRootPath;
        if (_explicitRoot is not null || string.IsNullOrWhiteSpace(path))
        {
            return _explicitRoot;
        }

        string json;
        try
        {
            if (new FileInfo(path).Length > MaxMetadataBytes)
            {
                throw new VelaRegistryRestoreException($"Trusted root '{path}' exceeds {MaxMetadataBytes} bytes.");
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VelaRegistryRestoreException($"Trusted root '{path}' could not be read: {ex.Message}", ex);
        }

        try
        {
            _explicitRoot = TufVerifier.LoadTrustedRoot(json);
        }
        catch (TufVerificationException ex)
        {
            throw new VelaRegistryRestoreException($"Trusted root '{path}' is invalid: {ex.Message}", ex);
        }

        return _explicitRoot;
    }

    /// <summary>Returns the verified targets, or <see langword="null"/> for an allowed unsigned registry without metadata.</summary>
    private async Task<SignedTargets?> LoadHttpTargetsAsync(TrustContext trust, Uri registryUri, Uri tuf, CancellationToken cancellationToken)
    {
        var rootJson = await TryDownloadMetadataAsync(trust, new Uri(tuf, RootFileName), cancellationToken).ConfigureAwait(false);
        if (rootJson is not null)
        {
            return await VerifyMetadataAsync(
                trust,
                registryUri,
                tuf,
                rootJson,
                async () => await DownloadTargetsAsync().ConfigureAwait(false) ?? throw IncompleteMetadata(trust),
                cancellationToken).ConfigureAwait(false);
        }

        if (await DownloadTargetsAsync().ConfigureAwait(false) is not null)
        {
            throw IncompleteMetadata(trust);
        }

        return trust.Required
            ? throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but its TUF metadata could not be downloaded.")
            : null;

        Task<string?> DownloadTargetsAsync() => TryDownloadMetadataAsync(trust, new Uri(tuf, TargetsFileName), cancellationToken);
    }

    private static VelaRegistryRestoreException IncompleteMetadata(TrustContext trust) =>
        new($"Registry '{trust.Source}' provides incomplete TUF metadata: root.json and targets.json must be published together.");

    /// <summary>Downloads TUF metadata, or returns <see langword="null"/> when the registry does not have the document.</summary>
    private async Task<string?> TryDownloadMetadataAsync(TrustContext trust, Uri url, CancellationToken cancellationToken)
    {
        try
        {
            return await TryDownloadStringAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (VelaRegistryRestoreException ex)
        {
            // An error does not say that the registry is unsigned, so it stops the restore even when unsigned ones are allowed.
            throw new VelaRegistryRestoreException(
                trust.Required
                    ? $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but its TUF metadata could not be downloaded: {ex.Message}"
                    : $"The TUF metadata of registry '{trust.Source}' could not be downloaded, so it is not known whether it is signed: {ex.Message}",
                ex);
        }
    }

    private static string ReadMetadataFile(TrustContext trust, string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but '{path}' does not exist.");
        }

        if (info.Length > MaxMetadataBytes)
        {
            throw new VelaRegistryRestoreException($"TUF metadata '{path}' exceeds {MaxMetadataBytes} bytes.");
        }

        return File.ReadAllText(path);
    }

    /// <summary>
    /// Verifies the registry's latest root and targets metadata, then persists the new trusted state. The targets are read when
    /// the root is already verified and stored, so nothing that happens to them keeps an older root in use.
    /// </summary>
    private async Task<SignedTargets> VerifyMetadataAsync(
        TrustContext trust,
        Uri registryUri,
        Uri? tuf,
        string rootJson,
        Func<Task<string>> readTargetsAsync,
        CancellationToken cancellationToken)
    {
        // Start from the pinned state when it grew from the configured root (or none is configured), otherwise
        // from the configured root, otherwise from the registry's own root on first use.
        TufRootCandidate? latest = null;
        TufTrustedRoot? pinned = null;
        TufTrustedRoot anchor;
        string anchorFingerprint;
        var minimumTargetsVersion = 0;
        if (trust.Record is { } record)
        {
            pinned = LoadPinnedRoot(trust, record);
            if (trust.ExplicitRoot is { } configuredRoot
                && !string.Equals(record.Anchor, configuredRoot.Fingerprint, StringComparison.Ordinal)
                && !string.Equals(pinned.Fingerprint, configuredRoot.Fingerprint, StringComparison.Ordinal))
            {
                throw new VelaRegistryRestoreException(
                    $"The configured trusted root does not match the persisted trust for registry '{trust.Source}'; trust cannot be reset during restore. "
                    + $"Delete '{trust.RecordPath}' only if you intentionally want to establish trust again.");
            }

            anchor = pinned;
            anchorFingerprint = record.Anchor;
            minimumTargetsVersion = record.TargetsVersion;
        }
        else if (trust.ExplicitRoot is { } explicitRoot)
        {
            anchor = explicitRoot;
            anchorFingerprint = explicitRoot.Fingerprint;
        }
        else
        {
            if (!_options.TrustOnFirstUse)
            {
                throw new VelaRegistryRestoreException(
                    $"Registry '{trust.Source}' does not have a trusted root for its TUF metadata. Run 'vela package trust --source "
                    + $"{registryUri} --fingerprint SHA256' with the fingerprint that its operator publishes, or provision a root with "
                    + $"--trusted-root or {VelaRestoreOptions.TrustedRootVariable}.");
            }

            // Anchoring a self-presented root over plain HTTP would let an on-path attacker
            // become the trust anchor, so first trust requires HTTPS (loopback dev registries excepted).
            if (trust.IsHttp
                && string.Equals(registryUri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
                && !registryUri.IsLoopback
                && !_options.AllowInsecureTrustOnFirstUse)
            {
                throw new VelaRegistryRestoreException(
                    $"Refusing to establish first trust for registry '{trust.Source}' over plain HTTP. "
                    + $"Use its HTTPS endpoint, pin a root with {VelaRestoreOptions.TrustedRootVariable}, "
                    + $"or set {VelaRestoreOptions.AllowInsecureTofuVariable}=1 to accept the risk explicitly.");
            }

            latest = TufVerifier.ParseRoot(rootJson);
            anchor = TufVerifier.LoadTrustedRoot(latest);
            anchorFingerprint = anchor.Fingerprint;
        }

        TufTrustedRoot trusted;
        try
        {
            latest ??= TufVerifier.ParseRoot(rootJson);
            trusted = await WalkRootChainAsync(trust, registryUri, tuf, anchor, latest, cancellationToken).ConfigureAwait(false);
        }
        catch (TufVerificationException ex) when (pinned is not null || trust.ExplicitRoot is not null)
        {
            var reset = trust.ExplicitRoot is not null
                ? $"update the root configured by {VelaRestoreOptions.TrustedRootVariable}"
                : $"delete '{trust.RecordPath}' to trust its current root";
            throw new VelaRegistryRestoreException(
                $"{ex.Message} If registry '{trust.Source}' legitimately replaced its keys, {reset}.",
                ex);
        }

        // New targets keys invalidate the old targets version (as TUF does for rotated timestamp/snapshot keys),
        // so a registry recovering from a key compromise can restart its numbering.
        var knownDigest = trust.Record?.TargetsDigest;
        if (pinned is not null && !pinned.HasSameRole(trusted, TufVerifier.TargetsRole))
        {
            minimumTargetsVersion = 0;
            knownDigest = null;
        }

        // A root that follows the pinned one counts from now on, whatever comes after it (TUF 5.3.8): the keys that it retires
        // are not trusted again when its targets fail or cannot be read.
        if (pinned is not null && trusted.Version > pinned.Version)
        {
            _trustStore.Save(new TufTrustRecord(
                trust.Source, anchorFingerprint, trusted.Version, minimumTargetsVersion, ToJsonElement(trusted.Json), knownDigest));
        }

        var targetsJson = await readTargetsAsync().ConfigureAwait(false);
        var targets = TufVerifier.VerifyTargets(trusted, targetsJson, minimumTargetsVersion);
        var targetsDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(targetsJson)));
        if (minimumTargetsVersion == targets.Version
            && knownDigest is not null
            && !string.Equals(knownDigest, targetsDigest, StringComparison.Ordinal))
        {
            throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' changed targets metadata version {targets.Version} without increasing its version; refusing the rollback or same-version replacement.");
        }

        if (trust.Record is null
            || !string.Equals(trust.Record.Anchor, anchorFingerprint, StringComparison.Ordinal)
            || trust.Record.RootVersion != trusted.Version
            || trust.Record.TargetsVersion != targets.Version
            || !string.Equals(trust.Record.TargetsDigest, targetsDigest, StringComparison.Ordinal))
        {
            var isFirstPin = trust.Record is null;
            _trustStore.Save(new TufTrustRecord(
                trust.Source,
                anchorFingerprint,
                trusted.Version,
                targets.Version,
                ToJsonElement(trusted.Json),
                targetsDigest));
            if (isFirstPin)
            {
                _options.OnTrustAnchored?.Invoke(trust.Source, anchorFingerprint);
            }
        }

        return new SignedTargets(targets, anchorFingerprint);
    }

    /// <summary>Moves trust from <paramref name="anchor"/> to the registry's latest root (TUF §5.3).</summary>
    /// <remarks>
    /// Each rotation is published as <c>tuf/&lt;version&gt;.root.json</c> and must be signed by the root before it, so
    /// trust walks them one version at a time up to the latest root's version, at most
    /// <see cref="TufVerifier.MaxRootRotations"/> steps. The first missing version ends the walk; the latest root must
    /// then be the root reached or be signed by it, which also lets a registry that publishes only <c>root.json</c>
    /// rotate once between restores.
    /// </remarks>
    private async Task<TufTrustedRoot> WalkRootChainAsync(
        TrustContext trust,
        Uri registryUri,
        Uri? tuf,
        TufTrustedRoot anchor,
        TufRootCandidate latest,
        CancellationToken cancellationToken)
    {
        var trusted = anchor;
        var rotations = 0;
        while (trusted.Version < latest.Version || (registryUri.IsFile && trusted.Version == latest.Version))
        {
            if (trusted.Version == int.MaxValue)
            {
                break;
            }

            var nextJson = await TryReadVersionedRootAsync(trust, registryUri, tuf, trusted.Version + 1, cancellationToken).ConfigureAwait(false);
            if (nextJson is null)
            {
                break;
            }

            if (rotations == TufVerifier.MaxRootRotations)
            {
                throw new TufVerificationException(
                    $"Registry root metadata version {latest.Version} is more than {TufVerifier.MaxRootRotations} versions "
                    + $"ahead of the trusted version {anchor.Version}.");
            }

            trusted = TufVerifier.RotateRoot(trusted, TufVerifier.ParseRoot(nextJson));
            rotations++;
            if (trusted.Version > latest.Version)
            {
                break;
            }
        }

        return TufVerifier.UpdateRoot(trusted, latest);
    }

    /// <summary>Reads <c>tuf/&lt;version&gt;.root.json</c>, or returns <see langword="null"/> when the registry does not publish it.</summary>
    private async ValueTask<string?> TryReadVersionedRootAsync(
        TrustContext trust,
        Uri registryUri,
        Uri? tuf,
        int version,
        CancellationToken cancellationToken)
    {
        if (tuf is not null)
        {
            var url = new Uri(tuf, string.Create(CultureInfo.InvariantCulture, $"{version}.{RootFileName}"));
            return await TryDownloadMetadataAsync(trust, url, cancellationToken).ConfigureAwait(false);
        }

        var path = Path.Combine(
            registryUri.LocalPath,
            TufDirectoryName,
            string.Create(CultureInfo.InvariantCulture, $"{version}.{RootFileName}"));
        return File.Exists(path) ? ReadMetadataFile(trust, path) : null;
    }

    private static string NoSignedVersionMessage(TrustContext trust, string packageName, VelaVersionRanges versions) =>
        $"No version of '{packageName}' in the signed TUF targets metadata of '{trust.Source}' satisfies {versions}.";

    /// <summary>Picks the highest version of <paramref name="packageName"/> that the signed targets list and the ranges accept.</summary>
    private static bool TryResolveSignedVersion(
        TufVerifiedTargets targets,
        string packageName,
        VelaVersionRanges versions,
        out string versionText,
        [NotNullWhen(true)] out TufTargetFile? target)
    {
        SemVer.VersionCore best = default;
        TufTargetFile? bestTarget = null;
        foreach (var (path, candidateTarget) in targets.Targets)
        {
            // Only canonical version segments count: their text is the archive URL and cache segment.
            if (TufVerifier.TryGetArchiveTargetVersion(path, packageName, out var candidateText)
                && SemVer.TryParseCanonical(candidateText, out var candidate)
                && (bestTarget is null || candidate.CompareTo(best) > 0)
                && versions.Accept(candidate, candidateTarget.IsUnlisted))
            {
                best = candidate;
                bestTarget = candidateTarget;
            }
        }

        target = bestTarget;
        versionText = bestTarget is null ? string.Empty : SemVer.FromCore(best).ToString();
        return bestTarget is not null;
    }

    /// <summary>Only for error messages: whether an on-disk version directory satisfies the ranges.</summary>
    private static bool HasVersionDirectory(string packageRoot, VelaVersionRanges versions)
    {
        foreach (var directory in Directory.Exists(packageRoot) ? Directory.EnumerateDirectories(packageRoot) : [])
        {
            if (SemVer.TryParse(Path.GetFileName(directory), out var version) && versions.Accept(version))
            {
                return true;
            }
        }

        return false;
    }

    private static TufTrustedRoot LoadPinnedRoot(TrustContext trust, TufTrustRecord record)
    {
        try
        {
            var root = TufVerifier.LoadTrustedRoot(record.Root.GetRawText());
            return root.Version == record.RootVersion
                ? root
                : throw new TufVerificationException($"it records version {record.RootVersion} but holds version {root.Version}");
        }
        catch (TufVerificationException ex)
        {
            throw new VelaRegistryRestoreException(
                $"The pinned root in '{trust.RecordPath}' is invalid ({ex.Message}). Delete the file to trust the registry's current root again.",
                ex);
        }
    }

    private static string DescribeRequirement(TrustContext trust)
    {
        if (trust.ExplicitRoot is not null)
        {
            return $"a trusted root is configured by {VelaRestoreOptions.TrustedRootVariable}";
        }

        if (trust.Record is not null)
        {
            return $"its root is pinned in '{trust.RecordPath}'";
        }

        return trust.IsHttp
            ? $"registries must be signed; set {VelaRestoreOptions.AllowUnsignedVariable}=1 to allow unsigned registries"
            : "the registry has a tuf directory";
    }

    private static JsonElement ToJsonElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static long MaxArchiveBytes(TufTargetFile? target) =>
        target is null ? VelaDependencyArchive.MaxUncompressedBytes : Math.Min(target.Length, VelaDependencyArchive.MaxUncompressedBytes);

    private static SemVer ResolveFileRegistryVersion(string packageRoot, VelaVersionRanges versions)
    {
        var newest = Directory.EnumerateDirectories(packageRoot)
            .Select(Path.GetFileName)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(name => SemVer.TryParse(name!, out var parsed) ? parsed : null)
            .Where(static version => version is not null)
            .Cast<SemVer>()
            .Where(versions.Accept)
            .Max();
        return newest ?? throw new VelaRegistryRestoreException($"No version of package in '{packageRoot}' satisfies {versions}.") { HasNoVersion = true };
    }

    // Only for registries allowed to be unsigned: neither the manifest probe nor index.json is signed.
    private async Task<SemVer> ResolveUnsignedHttpVersionAsync(
        string packageName,
        VelaVersionRanges versions,
        Uri registryUri,
        CancellationToken cancellationToken)
    {
        if (versions.FindExact() is { } exact && versions.Accept(exact))
        {
            _ = await DownloadOfPackageAsync($"packages/{packageName}/{exact}/manifest.json").ConfigureAwait(false);
            return exact;
        }

        var indexUrl = new Uri(registryUri, $"packages/{packageName}/index.json");
        var indexJson = await DownloadOfPackageAsync($"packages/{packageName}/index.json").ConfigureAwait(false);
        JsonDocument document;
        try
        {
            document = UntrustedJson.Parse(indexJson);
        }
        catch (JsonException ex)
        {
            throw new VelaRegistryRestoreException($"Registry index at '{indexUrl}' is malformed: {ex.Message}", ex);
        }

        using var _document = document;
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("versions", out var versionsElement)
            || versionsElement.ValueKind != JsonValueKind.Array)
        {
            throw new VelaRegistryRestoreException($"Registry index at '{indexUrl}' is missing a versions array.");
        }

        if (versionsElement.EnumerateArray().Any(static element => element.ValueKind != JsonValueKind.String))
        {
            throw new VelaRegistryRestoreException($"Registry index at '{indexUrl}' contains a non-string version entry.");
        }

        var newest = versionsElement.EnumerateArray()
            .Select(element => element.GetString())
            .Where(static text => !string.IsNullOrWhiteSpace(text))
            .Select(text => SemVer.TryParse(text!, out var parsed) ? parsed : null)
            .Where(static version => version is not null)
            .Cast<SemVer>()
            .Where(versions.Accept)
            .Max();
        return newest ?? throw new VelaRegistryRestoreException($"No published version of '{packageName}' satisfies {versions}.") { HasNoVersion = true };

        async Task<string> DownloadOfPackageAsync(string path)
        {
            var url = new Uri(registryUri, path);
            return await TryDownloadStringAsync(url, cancellationToken).ConfigureAwait(false)
                ?? throw new VelaRegistryRestoreException($"Package '{packageName}' {versions} was not found: the registry does not have '{url}', or does not let you read it.") { HasNoVersion = true };
        }
    }

    // HTTP 404 (and 403, which static object stores return for missing keys) yields null.
    private Task<string?> TryDownloadStringAsync(Uri url, CancellationToken cancellationToken) =>
        RegistryRequest.RetryAsync(() => TryDownloadStringOnceAsync(url, cancellationToken), RetryDelay, cancellationToken);

    private async Task<string?> TryDownloadStringOnceAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = RegistryRequest.Get(url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        // Buffered reads are capped by HttpClient.MaxResponseContentBufferSize (endless-data protection).
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new VelaRegistryRestoreException($"Registry request to '{url}' failed with HTTP {(int)response.StatusCode}.")
            {
                RetryAfter = RegistryRequest.GetRetryAfter(response)
            };
        }

        return await UntrustedJson.ReadTextAsync(response.Content, cancellationToken).ConfigureAwait(false);
    }

    private Task<long> DownloadFileAsync(Uri url, string destinationPath, long maxBytes, CancellationToken cancellationToken) =>
        RegistryRequest.RetryAsync(() => DownloadFileOnceAsync(url, destinationPath, maxBytes, cancellationToken), RetryDelay, cancellationToken);

    private async Task<long> DownloadFileOnceAsync(Uri url, string destinationPath, long maxBytes, CancellationToken cancellationToken)
    {
        using var request = RegistryRequest.Get(url);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new VelaRegistryRestoreException($"Registry download from '{url}' failed with HTTP {(int)response.StatusCode}.")
            {
                RetryAfter = RegistryRequest.GetRetryAfter(response)
            };
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new VelaRegistryRestoreException($"'{url}' is larger than the {maxBytes}-byte limit.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
        return await CopyBoundedAsync(stream, file, maxBytes, url.ToString(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _http.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (UntrustedJson.IsBadAnswer(ex))
        {
            throw new VelaRegistryRestoreException($"Registry request to '{request.RequestUri}' failed: {ex.Message}", ex) { RetryAfter = RegistryRequest.GetRetryAfter(ex) };
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VelaRegistryRestoreException($"The registry did not answer '{request.RequestUri}' in {_http.Timeout.TotalSeconds:0} seconds.", ex);
        }
    }

    private async Task<long> CopyBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        string description,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stalled.CancelAfter(ProgressLimit);
        long total = 0;
        try
        {
            long checkpoint = 0;
            int read;
            while ((read = await ReadAsync().ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new VelaRegistryRestoreException($"'{description}' is larger than the {maxBytes}-byte limit.");
                }

                if (total - checkpoint >= MinimumProgress)
                {
                    checkpoint = total;
                    stalled.CancelAfter(ProgressLimit);
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return total;

        // Only the reads: an error of the destination, such as a full disk, is not one of the registry.
        async ValueTask<int> ReadAsync()
        {
            try
            {
                return await source.ReadAsync(buffer.AsMemory(), stalled.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (UntrustedJson.IsBadAnswer(ex) || ex is IOException)
            {
                throw new VelaRegistryRestoreException($"'{description}' could not be read until its end: {ex.Message}", ex) { RetryAfter = RegistryRequest.GetRetryAfter(ex) };
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new VelaRegistryRestoreException(
                    $"'{description}' is too slow: less than {MinimumProgress / 1024} KiB arrived in {ProgressLimit.TotalSeconds:0.#} seconds.", ex);
            }
        }
    }

    /// <summary>A registry whose metadata was read and verified.</summary>
    /// <param name="Trust">Why it is trusted.</param>
    /// <param name="Index">Its addresses, or <see langword="null"/> for a directory.</param>
    /// <param name="Signed">What it signed, or <see langword="null"/> for an unsigned registry that the user allows.</param>
    private sealed record OpenRegistry(TrustContext Trust, VelaServiceIndex? Index, SignedTargets? Signed)
    {
        /// <summary>
        /// Describes a copy from this registry: verified, or unsigned on purpose, so that the resolution of a graph can tell it from
        /// a copy that somebody put there.
        /// </summary>
        public VelaCopyOrigin DescribeOrigin(string sha256) => Signed is null
            ? new VelaCopyOrigin(VelaPackageCache.UnsignedMarkerPrefix + Trust.Source, sha256, TrustAnchor: null)
            : new VelaCopyOrigin(Trust.Source, sha256, Signed.TrustAnchor);
    }

    /// <summary>The verified targets of a registry.</summary>
    /// <param name="Targets">The targets.</param>
    /// <param name="TrustAnchor">The fingerprint of the root that the trust started with.</param>
    private sealed record SignedTargets(TufVerifiedTargets Targets, string TrustAnchor);

    private sealed record TrustContext(
        string Source,
        string RecordPath,
        TufTrustRecord? Record,
        TufTrustedRoot? ExplicitRoot,
        bool IsHttp,
        bool Required);

    /// <summary>A private, uniquely named temporary directory (mode 0700 on Unix) deleted on dispose.</summary>
    private sealed class RestoreWorkspace : IDisposable
    {
        private RestoreWorkspace(string root)
        {
            Root = root;
        }

        public string Root { get; }

        public string ArchivePath => Path.Combine(Root, $"package{VelaDependencyArchive.Extension}");

        public static RestoreWorkspace Create() =>
            new(Directory.CreateTempSubdirectory("vela-restore-").FullName);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a leftover temporary directory does not affect the restore result.
            }
        }
    }
}
