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

/// <summary>Thrown when registry restore fails.</summary>
public sealed class VelaRegistryRestoreException : Exception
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
}

/// <summary>Result of restoring one package from a registry.</summary>
public sealed record VelaRestoredPackage(
    string Name,
    string Version,
    string Path,
    VelaPackageManifest Manifest);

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
    private const string TufDirectoryName = "tuf";
    private const string RootFileName = "root.json";
    private const string TargetsFileName = "targets.json";

    private readonly VelaPackageCache _cache;
    private readonly VelaRestoreOptions _options;
    private readonly TufTrustStore _trustStore;
    private readonly HttpClient _http;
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
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.MaxResponseContentBufferSize = MaxMetadataBytes;
    }

    /// <summary>Initializes a client with an explicit cache, HTTP handler and trust options (v0.4 constructor order).</summary>
    public VelaRestoreClient(VelaPackageCache cache, HttpMessageHandler? handler, VelaRestoreOptions options)
        : this(cache, options, handler)
    {
    }

    /// <summary>Gets the package cache used by this client.</summary>
    public VelaPackageCache Cache => _cache;

    /// <summary>Restores <paramref name="packageName"/> matching <paramref name="versionRange"/> from <paramref name="registryUrl"/>.</summary>
    /// <exception cref="VelaRegistryRestoreException">
    /// The name is invalid, no version matches, verification fails or the archive is malformed.
    /// </exception>
    public async Task<VelaRestoredPackage> RestoreAsync(
        string packageName,
        string versionRange,
        string registryUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        ArgumentException.ThrowIfNullOrWhiteSpace(versionRange);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);

        // The name becomes a directory name and a URL segment, so it is checked before either is built.
        if (!VelaPackageName.IsValid(packageName))
        {
            throw new VelaRegistryRestoreException(VelaPackageName.DescribeInvalidName(packageName));
        }

        if (!Uri.TryCreate(registryUrl, UriKind.Absolute, out var registryUri))
        {
            throw new VelaRegistryRestoreException($"Registry URL '{registryUrl}' is not a valid absolute URI.");
        }

        try
        {
            await using var trustLock = registryUri.Scheme is "file" or "http" or "https"
                ? await _trustStore.AcquireLockAsync(TufTrustStore.NormalizeSource(registryUri), cancellationToken).ConfigureAwait(false)
                : null;
            var cache = _cache.ForRegistry(registryUri);
            return registryUri.Scheme switch
            {
                "file" => await RestoreFromFileRegistryAsync(packageName, versionRange, registryUri, cache, cancellationToken).ConfigureAwait(false),
                "http" or "https" => await RestoreFromHttpRegistryAsync(packageName, versionRange, WithTrailingSlash(registryUri), cache, cancellationToken).ConfigureAwait(false),
                _ => throw new VelaRegistryRestoreException($"Registry scheme '{registryUri.Scheme}' is not supported.")
            };
        }
        catch (TufVerificationException ex)
        {
            throw new VelaRegistryRestoreException(ex.Message, ex);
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

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    // Relative references replace the base's last segment unless it ends in '/', so "https://host/vela"
    // would otherwise send package and TUF requests to the host root instead of "/vela/".
    private static Uri WithTrailingSlash(Uri registryUri) =>
        registryUri.AbsolutePath.EndsWith('/')
            ? registryUri
            : new Uri(registryUri.GetLeftPart(UriPartial.Path) + "/", UriKind.Absolute);

    private async Task<VelaRestoredPackage> RestoreFromFileRegistryAsync(
        string packageName,
        string versionRange,
        Uri registryUri,
        VelaPackageCache cache,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = registryUri.LocalPath;
        if (!Directory.Exists(root))
        {
            throw new VelaRegistryRestoreException($"File registry root '{root}' does not exist.");
        }

        var packageRoot = Path.Combine(root, packageName);
        if (!Directory.Exists(packageRoot))
        {
            throw new VelaRegistryRestoreException($"Package '{packageName}' was not found in file registry '{root}'.");
        }

        var tufDirectory = Path.Combine(root, TufDirectoryName);
        var hasTufMetadata = Directory.Exists(tufDirectory)
            && Directory.EnumerateFiles(tufDirectory).Any();
        var trust = OpenTrust(registryUri, isHttp: false, sourceRequiresTuf: hasTufMetadata);

        // A verified registry chooses the version from its signed targets, exactly like an HTTP registry: removing the
        // newer version directories must not steer the restore to an older version that is still signed.
        string versionText;
        TufTargetFile? target = null;
        if (trust.Required)
        {
            var rootPath = Path.Combine(tufDirectory, RootFileName);
            var targetsPath = Path.Combine(tufDirectory, TargetsFileName);
            if (File.Exists(rootPath) != File.Exists(targetsPath))
            {
                throw new VelaRegistryRestoreException(
                    $"Registry '{trust.Source}' provides incomplete TUF metadata: root.json and targets.json must be published together.");
            }

            var rootJson = ReadMetadataFile(trust, rootPath);
            var targetsJson = ReadMetadataFile(trust, targetsPath);
            var targets = await VerifyMetadataAsync(trust, registryUri, rootJson, targetsJson, cancellationToken).ConfigureAwait(false);
            if (!TryResolveSignedVersion(targets, packageName, versionRange, out versionText, out var signedTarget))
            {
                var message = NoSignedVersionMessage(trust, packageName, versionRange);
                throw new VelaRegistryRestoreException(HasVersionDirectory(packageRoot, versionRange)
                    ? $"{message} Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), so version "
                      + "directories that its signed targets do not list are ignored; publish the version through the signed registry."
                    : message);
            }

            target = signedTarget;
        }
        else if (!UnsignedAllowed(isHttp: false))
        {
            throw new VelaRegistryRestoreException(
                $"File registry '{trust.Source}' does not provide TUF metadata. Publish signed TUF metadata or set "
                + $"{VelaRestoreOptions.AllowUnsignedVariable}=1 to allow unsigned registries explicitly.");
        }
        else
        {
            versionText = ResolveFileRegistryVersion(packageRoot, versionRange).ToString();
        }

        var versionDirectory = Path.Combine(packageRoot, versionText);
        if (!Directory.Exists(versionDirectory))
        {
            throw new VelaRegistryRestoreException($"Version '{versionText}' of '{packageName}' was not found in file registry.");
        }

        if (TryGetCached(cache, packageName, versionText, trust, target, out var cached))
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

            var manifest = VelaPackageManifest.FromToml(manifestPath);
            var extractedPath = cache.StoreExtracted(
                packageName,
                versionText,
                versionDirectory,
                VelaPackageCache.UnsignedMarkerPrefix + trust.Source);
            return new VelaRestoredPackage(packageName, versionText, extractedPath, manifest);
        }

        using var workspace = RestoreWorkspace.Create();

        // Verify and unpack a private copy, so the registry file cannot change between the two steps.
        await using (var source = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true))
        await using (var copy = new FileStream(workspace.ArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
        {
            await CopyBoundedAsync(source, copy, MaxArchiveBytes(target), archivePath, cancellationToken).ConfigureAwait(false);
        }

        return InstallArchive(cache, trust, packageName, versionText, workspace, target, cacheArchive: true);
    }

    private async Task<VelaRestoredPackage> RestoreFromHttpRegistryAsync(
        string packageName,
        string versionRange,
        Uri registryUri,
        VelaPackageCache cache,
        CancellationToken cancellationToken)
    {
        var trust = OpenTrust(registryUri, isHttp: true, sourceRequiresTuf: !UnsignedAllowed(isHttp: true));

        // Metadata first: the signed targets choose the version, so the unsigned index cannot steer the restore to an
        // older version that is still signed, and the signed length bounds the archive download (TUF endless-data protection).
        var targets = await LoadHttpTargetsAsync(trust, registryUri, cancellationToken).ConfigureAwait(false);
        string versionText;
        TufTargetFile? target = null;
        if (targets is null)
        {
            var version = await ResolveUnsignedHttpVersionAsync(packageName, versionRange, registryUri, cancellationToken).ConfigureAwait(false);
            versionText = version.ToString();
        }
        else
        {
            (versionText, target) = ResolveSignedVersion(trust, targets, packageName, versionRange);
        }

        if (TryGetCached(cache, packageName, versionText, trust, target, out var cached))
        {
            return cached;
        }

        var archiveUrl = new Uri(registryUri, $"packages/{packageName}/{versionText}/package{VelaDependencyArchive.Extension}");
        using var workspace = RestoreWorkspace.Create();
        await DownloadFileAsync(archiveUrl, workspace.ArchivePath, MaxArchiveBytes(target), cancellationToken).ConfigureAwait(false);
        return InstallArchive(cache, trust, packageName, versionText, workspace, target, cacheArchive: true);
    }

    private static VelaRestoredPackage InstallArchive(
        VelaPackageCache cache,
        TrustContext trust,
        string packageName,
        string versionText,
        RestoreWorkspace workspace,
        TufTargetFile? target,
        bool cacheArchive)
    {
        if (target is not null)
        {
            TufVerifier.VerifyArchive(workspace.ArchivePath, target);
        }

        var extractedPath = VelaDependencyArchive.Unpack(workspace.ArchivePath, workspace.ExtractDirectory);
        if (cacheArchive)
        {
            // Cache the archive only after its signed hash and archive structure have both been accepted.
            cache.StoreArchive(packageName, versionText, workspace.ArchivePath);
        }

        // Record where this copy came from: the verified source for signed restores, or explicit
        // unsigned provenance so graph resolution can tell it apart from an unverified planted copy.
        var sourceMarker = target is not null
            ? trust.Source
            : VelaPackageCache.UnsignedMarkerPrefix + trust.Source;
        var cachedPath = cache.StoreExtracted(packageName, versionText, extractedPath, sourceMarker);
        var manifest = VelaPackageManifest.FromToml(Path.Combine(cachedPath, "vela.toml"));
        return new VelaRestoredPackage(packageName, versionText, cachedPath, manifest);
    }

    private static bool TryGetCached(
        VelaPackageCache cache,
        string packageName,
        string versionText,
        TrustContext trust,
        TufTargetFile? target,
        [NotNullWhen(true)] out VelaRestoredPackage? restored)
    {
        restored = null;
        if (!cache.HasExtracted(packageName, versionText))
        {
            return false;
        }

        // The cache is shared by every source, so every restore is scoped to its own provenance: signed
        // restores require the exact verified source, and explicitly unsigned restores require the exact
        // unsigned marker for that same source. Markerless or foreign copies are fetched again.
        var marker = cache.ReadVerifiedSource(packageName, versionText);
        if (!string.Equals(marker, trust.Source, StringComparison.Ordinal)
            && (trust.Required || !string.Equals(marker, VelaPackageCache.UnsignedMarkerPrefix + trust.Source, StringComparison.Ordinal)))
        {
            return false;
        }

        var cachedPath = cache.GetPackagePath(packageName, versionText);
        if (target is not null)
        {
            var cachedArchive = cache.GetArchivePath(packageName, versionText);
            if (!File.Exists(cachedArchive))
            {
                return false;
            }

            try
            {
                TufVerifier.VerifyArchive(cachedArchive, target);
            }
            catch (TufVerificationException)
            {
                return false;
            }

            // Rebuild the extracted tree from the authenticated archive so local tampering cannot survive
            // behind a provenance marker.
            using var workspace = RestoreWorkspace.Create();
            var extractedPath = VelaDependencyArchive.Unpack(cachedArchive, workspace.ExtractDirectory);
            cachedPath = cache.StoreExtracted(packageName, versionText, extractedPath, trust.Source);
        }

        var manifest = VelaPackageManifest.FromToml(Path.Combine(cachedPath, "vela.toml"));
        restored = new VelaRestoredPackage(packageName, versionText, cachedPath, manifest);
        return true;
    }

    private bool UnsignedAllowed(bool isHttp) =>
        _options.AllowUnsigned || (isHttp ? _options.AllowUnsignedHttp : _options.AllowUnsignedFile);

    private TrustContext OpenTrust(Uri registryUri, bool isHttp, bool sourceRequiresTuf)
    {
        var source = TufTrustStore.NormalizeSource(registryUri);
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
    private async Task<TufVerifiedTargets?> LoadHttpTargetsAsync(TrustContext trust, Uri registryUri, CancellationToken cancellationToken)
    {
        var rootUrl = new Uri(registryUri, TufDirectoryName + "/" + RootFileName);
        var targetsUrl = new Uri(registryUri, TufDirectoryName + "/" + TargetsFileName);
        var rootJson = await TryDownloadMetadataAsync(trust, rootUrl, allowMissing: true, cancellationToken).ConfigureAwait(false);
        var targetsJson = await TryDownloadMetadataAsync(trust, targetsUrl, allowMissing: true, cancellationToken).ConfigureAwait(false);
        if (rootJson is null && targetsJson is null)
        {
            if (trust.Required)
            {
                throw new VelaRegistryRestoreException(
                    $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but its TUF metadata could not be downloaded.");
            }

            return null;
        }

        if (rootJson is null || targetsJson is null)
        {
            throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' provides incomplete TUF metadata: root.json and targets.json must be published together.");
        }

        return await VerifyMetadataAsync(trust, registryUri, rootJson, targetsJson, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Downloads TUF metadata; with <paramref name="allowMissing"/> a missing document yields <see langword="null"/>.</summary>
    private async Task<string?> TryDownloadMetadataAsync(TrustContext trust, Uri url, bool allowMissing, CancellationToken cancellationToken)
    {
        try
        {
            return await TryDownloadStringAsync(url, allowMissing, cancellationToken).ConfigureAwait(false);
        }
        catch (VelaRegistryRestoreException ex) when (!trust.Required && !allowMissing)
        {
            _ = ex;
            // Legacy callers may ask for a required document from an explicitly unsigned registry.
            return null;
        }
        catch (VelaRegistryRestoreException ex)
        {
            throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but its TUF metadata "
                + $"could not be downloaded: {ex.Message}",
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

    /// <summary>Verifies the registry's latest root and targets metadata, then persists the new trusted state.</summary>
    private async Task<TufVerifiedTargets> VerifyMetadataAsync(
        TrustContext trust,
        Uri registryUri,
        string rootJson,
        string targetsJson,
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
                    $"Registry '{trust.Source}' does not have a trusted root for its TUF metadata. Provision one with "
                    + $"--trusted-root or {VelaRestoreOptions.TrustedRootVariable}, or explicitly enable TrustOnFirstUse.");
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
            trusted = await WalkRootChainAsync(trust, registryUri, anchor, latest, cancellationToken).ConfigureAwait(false);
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
        if (pinned is not null && !pinned.HasSameRole(trusted, TufVerifier.TargetsRole))
        {
            minimumTargetsVersion = 0;
        }

        var targets = TufVerifier.VerifyTargets(trusted, targetsJson, minimumTargetsVersion);
        var targetsDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(targetsJson)));
        if (trust.Record?.TargetsVersion == targets.Version
            && trust.Record.TargetsDigest is not null
            && !string.Equals(trust.Record.TargetsDigest, targetsDigest, StringComparison.Ordinal))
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

        return targets;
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

            var nextJson = await TryReadVersionedRootAsync(trust, registryUri, trusted.Version + 1, cancellationToken).ConfigureAwait(false);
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
        int version,
        CancellationToken cancellationToken)
    {
        if (trust.IsHttp)
        {
            var url = new Uri(registryUri, string.Create(CultureInfo.InvariantCulture, $"{TufDirectoryName}/{version}.{RootFileName}"));
            return await TryDownloadMetadataAsync(trust, url, allowMissing: true, cancellationToken).ConfigureAwait(false);
        }

        var path = Path.Combine(
            registryUri.LocalPath,
            TufDirectoryName,
            string.Create(CultureInfo.InvariantCulture, $"{version}.{RootFileName}"));
        return File.Exists(path) ? ReadMetadataFile(trust, path) : null;
    }

    /// <summary>Picks the highest version of <paramref name="packageName"/> that the signed targets list and the range accepts.</summary>
    private static (string VersionText, TufTargetFile Target) ResolveSignedVersion(
        TrustContext trust,
        TufVerifiedTargets targets,
        string packageName,
        string versionRange) =>
        TryResolveSignedVersion(targets, packageName, versionRange, out var versionText, out var target)
            ? (versionText, target)
            : throw new VelaRegistryRestoreException(NoSignedVersionMessage(trust, packageName, versionRange));

    private static string NoSignedVersionMessage(TrustContext trust, string packageName, string versionRange) =>
        $"No version of '{packageName}' in the signed TUF targets metadata of '{trust.Source}' satisfies '{versionRange}'.";

    private static bool TryResolveSignedVersion(
        TufVerifiedTargets targets,
        string packageName,
        string versionRange,
        out string versionText,
        [NotNullWhen(true)] out TufTargetFile? target)
    {
        SemVer.VersionCore best = default;
        TufTargetFile? bestTarget = null;
        foreach (var (path, candidateTarget) in targets.Targets)
        {
            // Only canonical major.minor.patch segments count: their text is the archive URL and cache segment.
            if (TufVerifier.TryGetArchiveTargetVersion(path, packageName, out var candidateText)
                && SemVer.TryParseCanonical(candidateText, out var candidate)
                && (bestTarget is null || candidate.CompareTo(best) > 0)
                && SemVer.Satisfies(candidate, versionRange))
            {
                best = candidate;
                bestTarget = candidateTarget;
            }
        }

        target = bestTarget;
        versionText = bestTarget is null ? string.Empty : SemVer.FromCore(best).ToString();
        return bestTarget is not null;
    }

    /// <summary>Only for error messages: whether an on-disk version directory satisfies the range.</summary>
    private static bool HasVersionDirectory(string packageRoot, string versionRange)
    {
        foreach (var directory in Directory.EnumerateDirectories(packageRoot))
        {
            if (SemVer.TryParse(Path.GetFileName(directory), out var version) && SemVer.Satisfies(version, versionRange))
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

    private static SemVer ResolveFileRegistryVersion(string packageRoot, string versionRange)
    {
        var versions = Directory.EnumerateDirectories(packageRoot)
            .Select(Path.GetFileName)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(name => SemVer.TryParse(name!, out var parsed) ? parsed : null)
            .Where(static version => version is not null)
            .Cast<SemVer>()
            .Where(version => SemVer.Satisfies(version, versionRange))
            .OrderDescending()
            .ToList();

        if (versions.Count == 0)
        {
            throw new VelaRegistryRestoreException($"No version of package in '{packageRoot}' satisfies '{versionRange}'.");
        }

        return versions[0];
    }

    // Only for registries allowed to be unsigned: neither the manifest probe nor index.json is signed.
    private async Task<SemVer> ResolveUnsignedHttpVersionAsync(
        string packageName,
        string versionRange,
        Uri registryUri,
        CancellationToken cancellationToken)
    {
        var trimmedRange = versionRange.Trim();
        var isSingleExactRange = trimmedRange.Length > 0
            && !trimmedRange.Contains("||", StringComparison.Ordinal)
            && !trimmedRange.Any(char.IsWhiteSpace)
            && trimmedRange[0] is not ('^' or '~' or '>' or '<' or '*');
        if (isSingleExactRange && SemVer.TryParse(trimmedRange, out var exact))
        {
            var manifestUrl = new Uri(registryUri, $"packages/{packageName}/{exact!.ToString()}/manifest.json");
            try
            {
                _ = await DownloadStringAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
                return exact;
            }
            catch (VelaRegistryRestoreException)
            {
                if (versionRange is not "*" and not "latest" && !versionRange.StartsWith('^') && !versionRange.StartsWith('~') && !versionRange.StartsWith(">=", StringComparison.Ordinal))
                {
                    throw;
                }
            }
        }

        var indexUrl = new Uri(registryUri, $"packages/{packageName}/index.json");
        var indexJson = await DownloadStringAsync(indexUrl, cancellationToken).ConfigureAwait(false);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(indexJson);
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

        var versions = versionsElement.EnumerateArray()
            .Select(element => element.GetString())
            .Where(static text => !string.IsNullOrWhiteSpace(text))
            .Select(text => SemVer.TryParse(text!, out var parsed) ? parsed : null)
            .Where(static version => version is not null)
            .Cast<SemVer>()
            .Where(version => SemVer.Satisfies(version, versionRange))
            .OrderDescending()
            .ToList();

        if (versions.Count == 0)
        {
            throw new VelaRegistryRestoreException($"No published version of '{packageName}' satisfies '{versionRange}'.");
        }

        return versions[0];
    }

    private async Task<string> DownloadStringAsync(Uri url, CancellationToken cancellationToken) =>
        (await TryDownloadStringAsync(url, allowMissing: false, cancellationToken).ConfigureAwait(false))!;

    // With allowMissing, HTTP 404 (and 403, which static object stores return for missing keys) yields null.
    private async Task<string?> TryDownloadStringAsync(Uri url, bool allowMissing, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        // Buffered reads are capped by HttpClient.MaxResponseContentBufferSize (endless-data protection).
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (allowMissing && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new VelaRegistryRestoreException($"Registry request to '{url}' failed with HTTP {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(Uri url, string destinationPath, long maxBytes, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new VelaRegistryRestoreException($"Registry download from '{url}' failed with HTTP {(int)response.StatusCode}.");
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new VelaRegistryRestoreException($"'{url}' is larger than the {maxBytes}-byte limit.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
        await CopyBoundedAsync(stream, file, maxBytes, url.ToString(), cancellationToken).ConfigureAwait(false);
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
        catch (HttpRequestException ex)
        {
            throw new VelaRegistryRestoreException($"Registry request to '{request.RequestUri}' failed: {ex.Message}", ex);
        }
    }

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        string description,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new VelaRegistryRestoreException($"'{description}' is larger than the {maxBytes}-byte limit.");
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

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

        public string ExtractDirectory => Path.Combine(Root, "extract");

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
