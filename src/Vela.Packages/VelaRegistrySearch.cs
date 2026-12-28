using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Vela.Packages;

/// <summary>One package found by a registry search.</summary>
/// <param name="Name">The package name.</param>
/// <param name="Version">The newest published version.</param>
/// <param name="Kind">The package kind of the newest version.</param>
/// <param name="Versions">Every published version, newest first.</param>
public sealed record VelaPackageSearchResult(string Name, string Version, string Kind, IReadOnlyList<string> Versions);

/// <summary>One page of registry search results.</summary>
/// <param name="Total">The total number of matching packages before paging.</param>
/// <param name="Results">The packages on this page.</param>
public sealed record VelaPackageSearchPage(int Total, IReadOnlyList<VelaPackageSearchResult> Results);

/// <summary>
/// Searches file and HTTP(S) Vela registries. HTTP registries answer through the search endpoint of their service index, or
/// publish one document that is filtered here; file registries are scanned directly with the same matching and paging rules.
/// Search results are discovery metadata only: restores still choose versions under TUF verification.
/// </summary>
public sealed class VelaRegistrySearchClient(HttpMessageHandler? handler = null) : IDisposable
{
    private const int MaxTake = 100;
    private const long MaxSearchBytes = 8L * 1024 * 1024;

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = MaxSearchBytes
    };

    /// <summary>Searches <paramref name="registryUrl"/> for packages whose name matches <paramref name="query"/>.</summary>
    public async Task<VelaPackageSearchPage> SearchAsync(
        string registryUrl,
        string query,
        int skip = 0,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);
        ArgumentNullException.ThrowIfNull(query);
        ValidatePaging(skip, take);
        if (!Uri.TryCreate(registryUrl, UriKind.Absolute, out var registryUri))
        {
            throw new VelaRegistryRestoreException($"Registry URL '{registryUrl}' is not a valid absolute URI.");
        }

        return registryUri.Scheme switch
        {
            "file" => SearchDirectory(registryUri.LocalPath, query, skip, take),
            "http" or "https" => await SearchHttpAsync(registryUri, query, skip, take, cancellationToken).ConfigureAwait(false),
            _ => throw new VelaRegistryRestoreException($"Registry scheme '{registryUri.Scheme}' is not supported.")
        };
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>Searches a file registry directory using the same rules as the HTTP <c>search</c> endpoint.</summary>
    public static VelaPackageSearchPage SearchDirectory(string registryRoot, string query, int skip = 0, int take = 20)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryRoot);
        ArgumentNullException.ThrowIfNull(query);
        ValidatePaging(skip, take);
        var root = Path.GetFullPath(registryRoot);
        if (!Directory.Exists(root))
        {
            throw new VelaRegistryRestoreException($"File registry root '{root}' does not exist.");
        }

        var matches = new List<(int Rank, VelaPackageSearchResult Result)>();
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(directory);
            if (name is null || name.StartsWith('.') || string.Equals(name, "tuf", StringComparison.OrdinalIgnoreCase)
                || !VelaPackageName.IsValid(name) || Rank(name, query) is not { } rank)
            {
                continue;
            }

            var versions = Directory.EnumerateDirectories(directory)
                .Select(Path.GetFileName)
                .Where(static version => !string.IsNullOrWhiteSpace(version))
                .Select(version => (Text: version!, Parsed: SemVer.TryParse(version!, out var parsed) ? parsed : null))
                .Where(candidate => candidate.Parsed is not null && IsPublishedVersion(Path.Combine(directory, candidate.Text)))
                .OrderByDescending(candidate => candidate.Parsed)
                .Select(candidate => candidate.Text)
                .ToArray();
            if (versions.Length == 0)
            {
                continue;
            }

            matches.Add((rank, new VelaPackageSearchResult(
                name,
                versions[0],
                ReadKind(Path.Combine(directory, versions[0])),
                versions)));
        }

        return Select(matches, skip, take);
    }

    private async Task<VelaPackageSearchPage> SearchHttpAsync(Uri registryUri, string query, int skip, int take, CancellationToken cancellationToken)
    {
        var index = await VelaServiceIndex.LoadAsync(_http, registryUri, cancellationToken).ConfigureAwait(false);
        if (index.Search is null)
        {
            var document = index.SearchDocument
                ?? throw new VelaRegistryRestoreException($"Registry '{registryUri}' does not support search.");
            var everything = await DownloadPageAsync(registryUri, document, cancellationToken).ConfigureAwait(false);
            return Select(
                everything.Results.Select(result => (Rank: Rank(result.Name, query), Result: result))
                    .Where(static match => match.Rank is not null)
                    .Select(static match => (match.Rank!.Value, match.Result)),
                skip,
                take);
        }

        var separator = index.Search.Query.Length == 0 ? '?' : '&';
        return await DownloadPageAsync(registryUri, new Uri(string.Create(
            CultureInfo.InvariantCulture,
            $"{index.Search.AbsoluteUri}{separator}q={Uri.EscapeDataString(query)}&skip={skip}&take={take}")), cancellationToken).ConfigureAwait(false);
    }

    private static VelaPackageSearchPage Select(IEnumerable<(int Rank, VelaPackageSearchResult Result)> matches, int skip, int take)
    {
        var ordered = matches
            .OrderBy(static match => match.Rank)
            .ThenBy(static match => match.Result.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static match => match.Result)
            .ToArray();
        return new VelaPackageSearchPage(ordered.Length, ordered.Skip(skip).Take(take).ToArray());
    }

    private async Task<VelaPackageSearchPage> DownloadPageAsync(Uri registryUri, Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new VelaRegistryRestoreException($"Registry search at '{url}' failed: {exception.Message}", exception);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new VelaRegistryRestoreException($"Registry '{registryUri}' does not support search; upgrade the registry server.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new VelaRegistryRestoreException($"Registry search at '{url}' failed with HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParsePage(json, url);
        }
    }

    private static VelaPackageSearchPage ParsePage(string json, Uri url)
    {
        try
        {
            using var document = UntrustedJson.Parse(json);
            var root = document.RootElement;
            var total = root.TryGetProperty("total", out var totalElement) && totalElement.TryGetInt32(out var totalValue) ? totalValue : 0;
            var results = new List<VelaPackageSearchResult>();
            if (root.TryGetProperty("results", out var resultsElement) && resultsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in resultsElement.EnumerateArray())
                {
                    var versions = entry.TryGetProperty("versions", out var versionsElement) && versionsElement.ValueKind == JsonValueKind.Array
                        ? versionsElement.EnumerateArray().Select(static version => version.GetString() ?? string.Empty).Where(static version => version.Length > 0).ToArray()
                        : [];
                    results.Add(new VelaPackageSearchResult(
                        GetString(entry, "name"),
                        GetString(entry, "version"),
                        GetString(entry, "kind"),
                        versions));
                }
            }

            return new VelaPackageSearchPage(total, results);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // JsonElement throws the second one for a value of another type, such as a number in place of a name.
            throw new VelaRegistryRestoreException($"Registry search at '{url}' returned invalid JSON.", exception);
        }
    }

    private static string GetString(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var element) && element.GetString() is { } value ? value : string.Empty;

    private static int? Rank(string name, string query)
    {
        if (query.Length == 0)
        {
            return 2;
        }

        if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 2 : null;
    }

    private static bool IsPublishedVersion(string versionDirectory) =>
        File.Exists(Path.Combine(versionDirectory, $"package{VelaDependencyArchive.Extension}"))
        || File.Exists(Path.Combine(versionDirectory, "vela.toml"));

    private static string ReadKind(string versionDirectory)
    {
        try
        {
            var manifestJson = Path.Combine(versionDirectory, "manifest.json");
            if (File.Exists(manifestJson))
            {
                using var stream = File.OpenRead(manifestJson);
                var manifest = JsonSerializer.Deserialize(stream, VelaPackageJsonContext.Default.VelaPackageManifest);
                if (manifest is not null)
                {
                    return manifest.Kind.ToString();
                }
            }

            var manifestToml = Path.Combine(versionDirectory, "vela.toml");
            if (File.Exists(manifestToml))
            {
                return VelaPackageManifest.FromToml(manifestToml).Kind.ToString();
            }

            var archivePath = Path.Combine(versionDirectory, $"package{VelaDependencyArchive.Extension}");
            if (File.Exists(archivePath) && ReadArchiveKind(archivePath) is { } archiveKind)
            {
                return archiveKind;
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            // Search stays useful even when one published manifest cannot be read.
        }

        return VelaPackageKind.Library.ToString();
    }

    private static string? ReadArchiveKind(string archivePath)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entry = archive.GetEntry("vela.toml");
        if (entry is null || entry.Length > 1024 * 1024)
        {
            return null;
        }

        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("kind", StringComparison.Ordinal))
            {
                continue;
            }

            var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
            var firstQuote = equals < 0 ? -1 : trimmed.IndexOf('"', equals + 1);
            var lastQuote = trimmed.LastIndexOf('"');
            if (firstQuote < 0 || lastQuote <= firstQuote)
            {
                return null;
            }

            return trimmed[(firstQuote + 1)..lastQuote] switch
            {
                "application" => nameof(VelaPackageKind.Application),
                "library" => nameof(VelaPackageKind.Library),
                "source-library" => nameof(VelaPackageKind.SourceLibrary),
                var other => other
            };
        }

        return null;
    }

    private static void ValidatePaging(int skip, int take)
    {
        if (skip < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(skip), "Skip cannot be negative.");
        }

        if (take is < 1 or > MaxTake)
        {
            throw new ArgumentOutOfRangeException(nameof(take), $"Take must be between 1 and {MaxTake}.");
        }
    }
}
