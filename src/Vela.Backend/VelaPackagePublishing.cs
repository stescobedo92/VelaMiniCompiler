using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vela.Packages;

namespace Vela.Backend;

/// <summary>Thrown when packing, authentication, or a registry interaction fails.</summary>
public sealed class VelaRegistryException(string message) : Exception(message)
{
}

/// <summary>Describes one file captured inside a <c>.vpkg</c> archive.</summary>
public sealed record VelaPackageArchiveFile(string Path, string Sha256);

/// <summary>Represents the <c>vpkg.json</c> metadata document embedded in every archive.</summary>
public sealed record VelaPackageArchiveManifest(
    int FormatVersion,
    string Name,
    string Version,
    string Kind,
    IReadOnlyList<VelaPackageArchiveFile> Files);

/// <summary>Creates distributable <c>.vpkg</c> archives from local Vela packages.</summary>
public static class VelaPackageArchive
{
    /// <summary>The current <c>.vpkg</c> format version.</summary>
    public const int FormatVersion = 1;

    /// <summary>The file extension used by Vela package archives.</summary>
    public const string Extension = ".vpkg";

    // Zip timestamps cannot represent dates before 1980; a fixed stamp keeps archives reproducible.
    private static readonly DateTimeOffset ArchiveTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly Regex SemVerPattern = new(
        @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-((?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));

    /// <summary>Packs the package at <paramref name="packagePath"/> into a <c>.vpkg</c> archive.</summary>
    /// <remarks>
    /// The archive has the manifest, the sources under <c>src</c>, the license and the readme and icon that the manifest
    /// names. None of them can be a link. Registries compare names ignoring case, so the archive carries the name in lower case. The finished archive
    /// passes the same validation as in a registry, so a mistake is reported here and not after the upload.
    /// </remarks>
    /// <param name="packagePath">A package directory or explicit <c>vela.toml</c> path.</param>
    /// <param name="versionOverride">An optional SemVer 2.0 version replacing the manifest version.</param>
    /// <param name="outputDirectory">The directory receiving the archive; defaults to <c>artifacts</c> under the package root.</param>
    /// <returns>The full path of the created archive.</returns>
    public static string Pack(string packagePath, string? versionOverride = null, string? outputDirectory = null)
    {
        var manifest = VelaPackageResolver.LoadManifest(packagePath);
        var version = versionOverride ?? manifest.Version;
        if (!SemVerPattern.IsMatch(version))
        {
            throw new VelaRegistryException($"Version '{version}' is not a valid SemVer 2.0 version (expected e.g. 1.0.0 or 1.2.3-beta.1).");
        }

        var name = manifest.Name.ToLowerInvariant();
        var destination = Path.GetFullPath(outputDirectory ?? Path.Combine(manifest.RootDirectory, "artifacts"));
        RequireNoLinks(manifest.RootDirectory, manifest.ManifestPath);
        if (outputDirectory is null)
        {
            RequireNoLinks(manifest.RootDirectory, destination);
        }

        Directory.CreateDirectory(destination);
        var archivePath = Path.Combine(destination, $"{name}.{version}{Extension}");
        var staging = $"{archivePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                var files = new List<VelaPackageArchiveFile>
                {
                    AddEntry(archive, "vela.toml", new MemoryStream(RewriteManifest(manifest, name, version)))
                };
                foreach (var (fullPath, relativePath) in CollectFiles(manifest))
                {
                    files.Add(AddEntry(archive, relativePath, File.OpenRead(fullPath)));
                }

                var metadataEntry = archive.CreateEntry("vpkg.json", CompressionLevel.Optimal);
                metadataEntry.LastWriteTime = ArchiveTimestamp;
                using var metadataStream = metadataEntry.Open();
                JsonSerializer.Serialize(
                    metadataStream,
                    new VelaPackageArchiveManifest(FormatVersion, name, version, FormatKind(manifest.Kind), files),
                    VelaJsonSerializerContext.Default.VelaPackageArchiveManifest);
            }

            _ = VelaPackageArchiveInspector.Inspect(staging, VelaDependencyArchive.MaximumUncompressedBytes, VelaDependencyArchive.MaximumEntryCount);
            File.Move(staging, archivePath, overwrite: true);
            return archivePath;
        }
        catch (Exception exception) when (exception is InvalidDataException or VelaDependencyArchiveException)
        {
            throw new VelaRegistryException($"'{manifest.ManifestPath}' cannot be packed: {exception.Message}");
        }
        finally
        {
            File.Delete(staging);
        }
    }

    /// <summary>Reads the embedded <c>vpkg.json</c> metadata from an archive.</summary>
    /// <param name="archivePath">The <c>.vpkg</c> file to inspect.</param>
    /// <returns>The embedded archive manifest.</returns>
    public static VelaPackageArchiveManifest ReadManifest(string archivePath)
    {
        if (!File.Exists(archivePath))
        {
            throw new VelaRegistryException($"Package archive '{archivePath}' was not found.");
        }

        using var archive = ZipFile.OpenRead(archivePath);
        var entry = archive.GetEntry("vpkg.json")
            ?? throw new VelaRegistryException($"'{archivePath}' is not a Vela package archive: vpkg.json is missing.");
        using var stream = entry.Open();
        return JsonSerializer.Deserialize(stream, VelaJsonSerializerContext.Default.VelaPackageArchiveManifest)
            ?? throw new VelaRegistryException($"'{archivePath}' contains an empty vpkg.json.");
    }

    private static List<(string FullPath, string RelativePath)> CollectFiles(VelaPackageManifest manifest)
    {
        var root = manifest.RootDirectory;
        var sources = Path.Combine(root, "src");

        // A folder is returned before it is opened, so this stops before the content of a linked one.
        foreach (var folder in Directory.EnumerateDirectories(sources, "*", SearchOption.AllDirectories).Prepend(sources))
        {
            RequireNoLinks(root, folder);
        }

        var files = Directory.EnumerateFiles(sources, "*.vela", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(source => (source, Path.GetRelativePath(root, source).Replace('\\', '/')))
            .ToList();
        var metadata = Vela.Packages.VelaPackageManifest.FromToml(manifest.ManifestPath).Metadata;
        foreach (var (path, required) in new[]
        {
            (metadata.Readme ?? "README.md", metadata.Readme is not null), (metadata.Icon, true),
            ("LICENSE", false), ("LICENSE.md", false), ("LICENSE.txt", false)
        })
        {
            if (path is null || files.Exists(file => file.Item2 == path))
            {
                continue;
            }

            var fullPath = Path.Combine(root, path);
            if (File.Exists(fullPath))
            {
                files.Add((fullPath, path));
            }
            else if (required)
            {
                throw new InvalidDataException($"it names '{path}', which does not exist.");
            }
        }

        foreach (var (fullPath, _) in files)
        {
            RequireNoLinks(root, fullPath);
        }

        return files;
    }

    /// <summary>
    /// Refuses a link between the package folder and <paramref name="path"/>. Links come with the sources of a project, and
    /// one of them could publish a private file of this computer, or write the archive in another folder.
    /// </summary>
    private static void RequireNoLinks(string root, string path)
    {
        for (var current = Path.GetFullPath(path); current.Length > root.Length; current = Path.GetDirectoryName(current)!)
        {
            // Other reparse points, such as the files of OneDrive, have no target.
            if (new FileInfo(current).LinkTarget is not null)
            {
                throw new VelaRegistryException($"'{current}' is a link, and 'vela package pack' only uses the files of the package. Replace it with a copy, or remove it.");
            }
        }
    }

    /// <summary>Writes one file and returns its path and hash, reading it only once.</summary>
    private static VelaPackageArchiveFile AddEntry(ZipArchive archive, string relativePath, Stream content)
    {
        using (content)
        {
            var entry = archive.CreateEntry(relativePath, CompressionLevel.Optimal);
            entry.LastWriteTime = ArchiveTimestamp;
            using var hash = SHA256.Create();
            using (var target = entry.Open())
            using (var hashing = new CryptoStream(target, hash, CryptoStreamMode.Write))
            {
                content.CopyTo(hashing);
            }

            return new VelaPackageArchiveFile(relativePath, Convert.ToHexStringLower(hash.Hash!));
        }
    }

    /// <summary>Returns the manifest with the published name and version; every other line stays as it is.</summary>
    private static byte[] RewriteManifest(VelaPackageManifest manifest, string name, string version)
    {
        if (manifest.Name == name && manifest.Version == version)
        {
            return File.ReadAllBytes(manifest.ManifestPath);
        }

        var lines = File.ReadAllText(manifest.ManifestPath).ReplaceLineEndings("\n").Split('\n');
        var inPackage = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = VelaManifestText.StripComment(lines[index]).Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inPackage = line[1..^1].Trim() == "package";
            }
            else if (inPackage && line.IndexOf('=') is > 0 and var separator)
            {
                lines[index] = line[..separator].Trim() switch
                {
                    "name" => $"name = \"{name}\"",
                    "version" => $"version = \"{version}\"",
                    _ => lines[index]
                };
            }
        }

        return Encoding.UTF8.GetBytes(string.Join('\n', lines));
    }

    private static string FormatKind(VelaPackageKind kind) => kind switch
    {
        VelaPackageKind.Application => "application",
        VelaPackageKind.Library => "library",
        VelaPackageKind.SourceLibrary => "source-library",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

/// <summary>Represents one stored registry credential.</summary>
public sealed record VelaRegistryCredential(string Source, string ApiKey);

/// <summary>Represents the on-disk credential document.</summary>
public sealed record VelaRegistryCredentialsDocument(int Version, IReadOnlyList<VelaRegistryCredential> Sources);

/// <summary>Stores registry API keys per source under the user profile.</summary>
public sealed class VelaRegistryCredentialStore
{
    private const string ProtectedPrefix = "dpapi:";

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("Vela.Registry.Credentials.v1");

    private readonly string _path;

    /// <summary>Initializes a store rooted at the default per-user location.</summary>
    public VelaRegistryCredentialStore()
        : this(Path.Combine(VelaUserDirectory.Location, "credentials.json"))
    {
    }

    /// <summary>Initializes a store rooted at an explicit file path (used by tests).</summary>
    /// <param name="path">The credential file path.</param>
    public VelaRegistryCredentialStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    /// <summary>Gets the credential file path used by this store.</summary>
    public string Location => _path;

    /// <summary>Saves or replaces the API key for <paramref name="source"/>.</summary>
    /// <param name="source">The registry source URL.</param>
    /// <param name="apiKey">The API key to store.</param>
    public void Save(string source, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var normalized = NormalizeSource(source);
        var entries = Load().Sources
            .Where(entry => !string.Equals(entry.Source, normalized, StringComparison.OrdinalIgnoreCase))
            .Append(new VelaRegistryCredential(normalized, apiKey))
            .OrderBy(static entry => entry.Source, StringComparer.Ordinal)
            .ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Write(new VelaRegistryCredentialsDocument(1, entries));
    }

    /// <summary>Looks up the stored API key for <paramref name="source"/>.</summary>
    /// <param name="source">The registry source URL.</param>
    /// <returns>The API key, or <see langword="null"/> when no credential is stored.</returns>
    public string? Find(string source)
    {
        var normalized = NormalizeSource(source);
        return Load().Sources
            .FirstOrDefault(entry => string.Equals(entry.Source, normalized, StringComparison.OrdinalIgnoreCase))
            ?.ApiKey;
    }

    /// <summary>Removes the stored API key for <paramref name="source"/>.</summary>
    /// <param name="source">The registry source URL.</param>
    /// <returns><see langword="true"/> when a credential was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(string source)
    {
        var normalized = NormalizeSource(source);
        var document = Load();
        var remaining = document.Sources
            .Where(entry => !string.Equals(entry.Source, normalized, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (remaining.Length == document.Sources.Count)
        {
            return false;
        }

        Write(new VelaRegistryCredentialsDocument(1, remaining));
        return true;
    }

    /// <summary>Normalizes a source URL for stable comparison and storage.</summary>
    /// <param name="source">The registry source URL.</param>
    /// <returns>The normalized source.</returns>
    public static string NormalizeSource(string source) => source.Trim().TrimEnd('/');

    private VelaRegistryCredentialsDocument Load()
    {
        if (!File.Exists(_path))
        {
            return new VelaRegistryCredentialsDocument(1, []);
        }

        VelaRegistryCredentialsDocument document;
        try
        {
            using var stream = File.OpenRead(_path);
            document = JsonSerializer.Deserialize(stream, VelaJsonSerializerContext.Default.VelaRegistryCredentialsDocument)
                ?? new VelaRegistryCredentialsDocument(1, []);
        }
        catch (JsonException)
        {
            throw new VelaRegistryException($"Credential file '{_path}' is corrupted. Delete it and run 'vela package login' again.");
        }

        // Keys written on Windows are DPAPI-encrypted for the current user; legacy
        // plaintext entries still load and are re-encrypted on the next write.
        var entries = document.Sources.Select(entry => entry with { ApiKey = UnprotectApiKey(entry.ApiKey) }).ToArray();
        return document with { Sources = entries };
    }

    private string UnprotectApiKey(string stored)
    {
        if (!stored.StartsWith(ProtectedPrefix, StringComparison.Ordinal))
        {
            return stored;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new VelaRegistryException($"Credential file '{_path}' holds Windows DPAPI-encrypted keys that cannot be read on this OS. Delete it and run 'vela package login' again.");
        }

        try
        {
            var encrypted = Convert.FromBase64String(stored[ProtectedPrefix.Length..]);
            var plain = ProtectedData.Unprotect(encrypted, DpapiEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            throw new VelaRegistryException($"Credential file '{_path}' cannot be decrypted for this user. Delete it and run 'vela package login' again.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string ProtectApiKey(string apiKey)
    {
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey), DpapiEntropy, DataProtectionScope.CurrentUser);
        return ProtectedPrefix + Convert.ToBase64String(encrypted);
    }

    private static VelaRegistryCredentialsDocument ProtectDocument(VelaRegistryCredentialsDocument document)
    {
        if (!OperatingSystem.IsWindows())
        {
            return document;
        }

        var entries = new VelaRegistryCredential[document.Sources.Count];
        for (var index = 0; index < entries.Length; index++)
        {
            entries[index] = document.Sources[index] with { ApiKey = ProtectApiKey(document.Sources[index].ApiKey) };
        }

        return document with { Sources = entries };
    }

    private void Write(VelaRegistryCredentialsDocument document)
    {
        var content = JsonSerializer.Serialize(ProtectDocument(document), VelaJsonSerializerContext.Default.VelaRegistryCredentialsDocument)
            + Environment.NewLine;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (OperatingSystem.IsWindows())
        {
            // Content is DPAPI-encrypted; still swap atomically so a crash cannot corrupt the store.
            var windowsTempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(windowsTempPath, content, encoding);
                File.Move(windowsTempPath, _path, overwrite: true);
            }
            finally
            {
                File.Delete(windowsTempPath);
            }

            return;
        }

        // Create the replacement owner-only from the first byte (a chmod after writing leaves a window where
        // other users can read the keys), then swap it in atomically.
        var tempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            };
            using (var stream = new FileStream(tempPath, options))
            {
                stream.Write(encoding.GetBytes(content));
            }

            File.Move(tempPath, _path, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}

/// <summary>Describes the result of a registry push.</summary>
public sealed record VelaRegistryPushResult(int StatusCode, string Message);

/// <summary>Uploads <c>.vpkg</c> archives to a Vela package registry.</summary>
public sealed class VelaRegistryClient : IDisposable
{
    /// <summary>The request header carrying the publisher API key.</summary>
    public const string ApiKeyHeader = "X-Vela-ApiKey";

    private const int MaxResponseBytes = 1024 * 1024;
    private const int MaxDetailLength = 1000;

    private readonly HttpClient _http;

    /// <summary>Initializes a client, optionally with an HTTP handler for tests.</summary>
    public VelaRegistryClient(HttpMessageHandler? handler = null)
    {
        // A redirect could carry the API key to an address that the user did not choose.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, Expect100ContinueTimeout = TimeSpan.FromSeconds(10) })
        {
            Timeout = TimeSpan.FromMinutes(10),
            MaxResponseContentBufferSize = MaxResponseBytes
        };
    }

    /// <summary>Resolves the publish endpoint for <paramref name="source"/>.</summary>
    /// <remarks>
    /// A source ending in <c>.json</c> is a service index whose <c>resources</c> array advertises a <c>PackagePublish</c>
    /// entry on the same origin. Any other source is used directly as the publish endpoint.
    /// </remarks>
    /// <param name="source">The registry source URL.</param>
    /// <param name="cancellationToken">Cancels the index request.</param>
    /// <returns>The absolute publish endpoint URL.</returns>
    public async Task<string> ResolvePublishEndpointAsync(string source, CancellationToken cancellationToken = default)
    {
        var normalized = VelaRegistryCredentialStore.NormalizeSource(source);
        var address = EnsureSecureTransport(normalized, "registry source");
        if (!VelaServiceIndex.IsIndex(address))
        {
            return normalized;
        }

        VelaServiceIndex index;
        try
        {
            index = await VelaServiceIndex.LoadAsync(_http, address, cancellationToken).ConfigureAwait(false);
        }
        catch (VelaRegistryRestoreException exception)
        {
            throw new VelaRegistryException(exception.Message);
        }

        if (index.Publish is null)
        {
            throw new VelaRegistryException(
                $"The registry at {normalized} is read-only: its service index does not advertise a PackagePublish resource. Push to a registry that accepts packages.");
        }

        // The index is not signed, and the API key belongs to the origin that the user named.
        return VelaServiceIndex.HasSameOrigin(address, index.Publish)
            ? VelaRegistryCredentialStore.NormalizeSource(index.Publish.AbsoluteUri)
            : throw new VelaRegistryException(
                $"Refusing to send the API key to another origin: the service index at {normalized} names the publish endpoint '{index.Publish}'.");
    }

    /// <summary>Uploads the archive at <paramref name="archivePath"/> to <paramref name="publishEndpoint"/>.</summary>
    /// <param name="archivePath">The <c>.vpkg</c> file to upload.</param>
    /// <param name="publishEndpoint">The absolute publish endpoint URL.</param>
    /// <param name="apiKey">The publisher API key.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    /// <returns>The registry response summary.</returns>
    public async Task<VelaRegistryPushResult> PushAsync(
        string archivePath,
        string publishEndpoint,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var endpoint = EnsureSecureTransport(publishEndpoint, "publish endpoint");
        var manifest = VelaPackageArchive.ReadManifest(archivePath);

        using var request = new HttpRequestMessage(HttpMethod.Put, endpoint);
        request.Headers.Add(ApiKeyHeader, apiKey);

        // The registry can refuse the key before the archive is sent.
        request.Headers.ExpectContinue = true;
        using var content = new MultipartFormDataContent();
        await using var stream = File.OpenRead(archivePath);
        using var fileContent = new StreamContent(stream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fileContent, "package", Path.GetFileName(archivePath));
        request.Content = content;

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var package = $"{manifest.Name} v{manifest.Version}";
            if (status is 200 or 201 or 202)
            {
                return new VelaRegistryPushResult(status, $"{package} accepted by the registry.");
            }

            var detail = await ReadDetailAsync(response, cancellationToken).ConfigureAwait(false);
            throw new VelaRegistryException(status switch
            {
                401 => "The registry rejected the API key. Run 'vela package login' with a valid key from your publisher profile.",
                403 => "The registry refused to publish this package with this API key.",
                409 when detail is null => $"{package} already exists in the registry. Bump the version and pack again.",
                409 => $"The registry cannot add {package}.",
                413 => "The registry rejected the archive because it is too large.",
                429 or 507 => $"The registry does not accept {package} now.",
                >= 300 and < 400 => $"The registry answered with a redirect to '{response.Headers.Location}', and an API key does not follow redirects. Use the final address as the source.",
                _ => $"The registry returned HTTP {status} for {package}."
            } + (detail is null ? string.Empty : $" The registry says: {detail}"));
        }
        catch (HttpRequestException exception)
        {
            throw new VelaRegistryException($"Unable to reach the registry at {publishEndpoint}: {exception.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VelaRegistryException($"The registry at {publishEndpoint} did not respond in time.");
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>Reads the explanation of an <c>application/problem+json</c> answer.</summary>
    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not "application/problem+json")
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("detail", out var detail) || detail.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            // The text goes to a terminal, where control characters could rewrite what the user sees.
            var text = string.Concat(detail.GetString()!.Where(static character => !char.IsControl(character)));
            return text.Length == 0 ? null : text.Length <= MaxDetailLength ? text : text[..MaxDetailLength] + "...";
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // The second one is for an escape that is half of a character. The HTTP status explains the failure on its own.
            return null;
        }
    }

    private static Uri EnsureSecureTransport(string url, string purpose)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile)
        {
            throw new VelaRegistryException($"The {purpose} '{url}' is not an absolute http or https URL.");
        }

        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            ? uri
            : throw new VelaRegistryException(
                $"Refusing to send registry credentials over insecure transport: the {purpose} '{url}' must use HTTPS (plain HTTP is only allowed for loopback development registries).");
    }
}
