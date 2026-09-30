using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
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
/// HTTP(S) registries must serve TUF metadata unless <see cref="VelaRestoreOptions.AllowUnsignedHttp"/> is set.
/// A file registry is verified when it has a <c>tuf</c> directory. Either way, once a root is pinned for a source
/// (see <see cref="VelaRestoreOptions"/>) missing or invalid metadata fails the restore.
/// </remarks>
public sealed class VelaRestoreClient : IDisposable
{
    private const long MaxMetadataBytes = 32L * 1024 * 1024;
    private const int CopyBufferSize = 81_920;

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
            return registryUri.Scheme switch
            {
                "file" => await RestoreFromFileRegistryAsync(packageName, versionRange, registryUri, cancellationToken).ConfigureAwait(false),
                "http" or "https" => await RestoreFromHttpRegistryAsync(packageName, versionRange, WithTrailingSlash(registryUri), cancellationToken).ConfigureAwait(false),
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

        var version = ResolveFileRegistryVersion(packageRoot, versionRange);
        var versionText = version.ToString();
        var versionDirectory = Path.Combine(packageRoot, versionText);
        if (!Directory.Exists(versionDirectory))
        {
            throw new VelaRegistryRestoreException($"Version '{version}' of '{packageName}' was not found in file registry.");
        }

        var tufDirectory = Path.Combine(root, "tuf");
        var trust = OpenTrust(registryUri, isHttp: false, sourceRequiresTuf: Directory.Exists(tufDirectory));
        if (TryGetCached(packageName, versionText, trust, out var cached))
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
                    $"Version '{version}' of '{packageName}' has neither package{VelaDependencyArchive.Extension} nor vela.toml.");
            }

            var manifest = VelaPackageManifest.FromToml(manifestPath);
            var extractedPath = _cache.StoreExtracted(packageName, versionText, versionDirectory);
            return new VelaRestoredPackage(packageName, versionText, extractedPath, manifest);
        }

        TufTargetFile? target = null;
        if (trust.Required)
        {
            var rootJson = ReadMetadataFile(trust, Path.Combine(tufDirectory, "root.json"));
            var targetsJson = ReadMetadataFile(trust, Path.Combine(tufDirectory, "targets.json"));
            target = VerifyTarget(trust, rootJson, targetsJson, packageName, versionText);
        }

        using var workspace = RestoreWorkspace.Create();

        // Verify and unpack a private copy, so the registry file cannot change between the two steps.
        await using (var source = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true))
        await using (var copy = new FileStream(workspace.ArchivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
        {
            await CopyBoundedAsync(source, copy, MaxArchiveBytes(target), archivePath, cancellationToken).ConfigureAwait(false);
        }

        return InstallArchive(trust, packageName, versionText, workspace, target, cacheArchive: false);
    }

    private async Task<VelaRestoredPackage> RestoreFromHttpRegistryAsync(
        string packageName,
        string versionRange,
        Uri registryUri,
        CancellationToken cancellationToken)
    {
        var trust = OpenTrust(registryUri, isHttp: true, sourceRequiresTuf: !_options.AllowUnsignedHttp);
        var version = await ResolveHttpRegistryVersionAsync(packageName, versionRange, registryUri, cancellationToken).ConfigureAwait(false);
        var versionText = version.ToString();
        if (TryGetCached(packageName, versionText, trust, out var cached))
        {
            return cached;
        }

        // Metadata first: the signed length bounds the archive download (TUF endless-data protection).
        var target = await VerifyHttpTargetAsync(trust, registryUri, packageName, versionText, cancellationToken).ConfigureAwait(false);
        var archiveUrl = new Uri(registryUri, $"packages/{packageName}/{versionText}/package{VelaDependencyArchive.Extension}");
        using var workspace = RestoreWorkspace.Create();
        await DownloadFileAsync(archiveUrl, workspace.ArchivePath, MaxArchiveBytes(target), cancellationToken).ConfigureAwait(false);
        return InstallArchive(trust, packageName, versionText, workspace, target, cacheArchive: true);
    }

    private VelaRestoredPackage InstallArchive(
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

        if (cacheArchive)
        {
            _cache.StoreArchive(packageName, versionText, workspace.ArchivePath);
        }

        var extractedPath = VelaDependencyArchive.Unpack(workspace.ArchivePath, workspace.ExtractDirectory);
        var cachedPath = _cache.StoreExtracted(packageName, versionText, extractedPath, target is null ? null : trust.Source);
        var manifest = VelaPackageManifest.FromToml(Path.Combine(cachedPath, "vela.toml"));
        return new VelaRestoredPackage(packageName, versionText, cachedPath, manifest);
    }

    private bool TryGetCached(
        string packageName,
        string versionText,
        TrustContext trust,
        [NotNullWhen(true)] out VelaRestoredPackage? restored)
    {
        restored = null;
        if (!_cache.HasExtracted(packageName, versionText))
        {
            return false;
        }

        // The cache is shared by every source, so a copy stored without verification (or verified against a
        // different registry) must not satisfy a source that requires TUF; it is fetched and verified again.
        if (trust.Required
            && !string.Equals(_cache.ReadVerifiedSource(packageName, versionText), trust.Source, StringComparison.Ordinal))
        {
            return false;
        }

        var cachedPath = _cache.GetPackagePath(packageName, versionText);
        var manifest = VelaPackageManifest.FromToml(Path.Combine(cachedPath, "vela.toml"));
        restored = new VelaRestoredPackage(packageName, versionText, cachedPath, manifest);
        return true;
    }

    private TrustContext OpenTrust(Uri registryUri, bool isHttp, bool sourceRequiresTuf)
    {
        var source = TufTrustStore.NormalizeSource(registryUri);
        var record = _trustStore.TryLoad(source);
        var explicitRoot = GetExplicitRoot();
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

    private async Task<TufTargetFile?> VerifyHttpTargetAsync(
        TrustContext trust,
        Uri registryUri,
        string packageName,
        string versionText,
        CancellationToken cancellationToken)
    {
        var rootJson = await TryDownloadMetadataAsync(trust, new Uri(registryUri, "tuf/root.json"), cancellationToken).ConfigureAwait(false);
        if (rootJson is null)
        {
            return null;
        }

        var targetsJson = await TryDownloadMetadataAsync(trust, new Uri(registryUri, "tuf/targets.json"), cancellationToken).ConfigureAwait(false);
        return targetsJson is null ? null : VerifyTarget(trust, rootJson, targetsJson, packageName, versionText);
    }

    private async Task<string?> TryDownloadMetadataAsync(TrustContext trust, Uri url, CancellationToken cancellationToken)
    {
        try
        {
            return await DownloadStringAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (VelaRegistryRestoreException) when (!trust.Required)
        {
            // Unsigned HTTP registries were explicitly allowed and this one publishes no metadata.
            return null;
        }
        catch (VelaRegistryRestoreException ex)
        {
            throw new VelaRegistryRestoreException(
                $"Registry '{trust.Source}' requires TUF verification ({DescribeRequirement(trust)}), but its metadata "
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

    private TufTargetFile VerifyTarget(
        TrustContext trust,
        string rootJson,
        string targetsJson,
        string packageName,
        string versionText)
    {
        // Start from the pinned state when it grew from the configured root (or none is configured), otherwise
        // from the configured root, otherwise from the registry's own root on first use.
        TufTrustedRoot? pinned = null;
        TufTrustedRoot anchor;
        string anchorFingerprint;
        var minimumTargetsVersion = 0;
        if (trust.Record is { } record
            && (trust.ExplicitRoot is null || string.Equals(record.Anchor, trust.ExplicitRoot.Fingerprint, StringComparison.Ordinal)))
        {
            pinned = LoadPinnedRoot(trust, record);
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
            anchor = TufVerifier.LoadTrustedRoot(rootJson);
            anchorFingerprint = anchor.Fingerprint;
        }

        TufTrustedRoot trusted;
        try
        {
            trusted = TufVerifier.UpdateRoot(anchor, rootJson);
        }
        catch (TufVerificationException ex) when (pinned is not null || trust.ExplicitRoot is not null)
        {
            var reset = pinned is not null
                ? $"delete '{trust.RecordPath}' to trust its current root"
                : $"update the root configured by {VelaRestoreOptions.TrustedRootVariable}";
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
        if (trust.Record is null
            || !string.Equals(trust.Record.Anchor, anchorFingerprint, StringComparison.Ordinal)
            || trust.Record.RootVersion != trusted.Version
            || trust.Record.TargetsVersion != targets.Version)
        {
            _trustStore.Save(new TufTrustRecord(
                trust.Source,
                anchorFingerprint,
                trusted.Version,
                targets.Version,
                ToJsonElement(trusted.Json)));
        }

        var targetPath = TufVerifier.BuildArchiveTargetPath(packageName, versionText);
        if (!targets.Targets.TryGetValue(targetPath, out var target))
        {
            throw new VelaRegistryRestoreException($"TUF targets metadata does not list '{targetPath}'.");
        }

        return target;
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
        if (trust.Record is not null)
        {
            return $"its root is pinned in '{trust.RecordPath}'";
        }

        if (trust.ExplicitRoot is not null)
        {
            return $"a trusted root is configured by {VelaRestoreOptions.TrustedRootVariable}";
        }

        return trust.IsHttp
            ? $"HTTP(S) registries must be signed; set {VelaRestoreOptions.AllowUnsignedVariable}=1 to allow unsigned registries"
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

    private async Task<SemVer> ResolveHttpRegistryVersionAsync(
        string packageName,
        string versionRange,
        Uri registryUri,
        CancellationToken cancellationToken)
    {
        if (SemVer.TryParse(versionRange.Trim().TrimStart('^', '~'), out var exact)
            && !versionRange.Contains('*', StringComparison.Ordinal)
            && versionRange is not "latest")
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
        using var document = JsonDocument.Parse(indexJson);
        if (!document.RootElement.TryGetProperty("versions", out var versionsElement) || versionsElement.ValueKind != JsonValueKind.Array)
        {
            throw new VelaRegistryRestoreException($"Registry index at '{indexUrl}' is missing a versions array.");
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

    private async Task<string> DownloadStringAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        // Buffered reads are capped by HttpClient.MaxResponseContentBufferSize (endless-data protection).
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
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
