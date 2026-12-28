using System.Net.Http.Headers;
using System.Text.Json;

namespace Vela.Packages;

/// <summary>
/// Where one registry serves its resources. A source that ends in <c>.json</c> is a service index that names them;
/// any other source is a base URL with the conventional layout below it.
/// </summary>
public sealed class VelaServiceIndex
{
    private const int MaxIndexBytes = 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private VelaServiceIndex(Uri source, Uri packages, Uri tuf, Uri? search, Uri? searchDocument, Uri? publish)
    {
        Source = source;
        Packages = packages;
        Tuf = tuf;
        Search = search;
        SearchDocument = searchDocument;
        Publish = publish;
    }

    /// <summary>Gets the source as the user or the manifest wrote it.</summary>
    public Uri Source { get; }

    /// <summary>Gets the base that has <c>packages/</c> below it.</summary>
    public Uri Packages { get; }

    /// <summary>Gets the directory of the signed metadata.</summary>
    public Uri Tuf { get; }

    /// <summary>Gets the search endpoint, or <see langword="null"/> when the registry only has files.</summary>
    public Uri? Search { get; }

    /// <summary>Gets a document with every package for registries without a search endpoint.</summary>
    public Uri? SearchDocument { get; }

    /// <summary>Gets the publish endpoint, or <see langword="null"/> for a read-only registry.</summary>
    public Uri? Publish { get; }

    /// <summary>Returns whether <paramref name="source"/> names a service index and not a base URL.</summary>
    public static bool IsIndex(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolves the resources of an HTTP(S) registry, downloading its service index when it has one.</summary>
    /// <exception cref="VelaRegistryRestoreException">The index cannot be read or names an unacceptable address.</exception>
    public static async Task<VelaServiceIndex> LoadAsync(HttpClient http, Uri source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!IsIndex(source))
        {
            var root = WithTrailingSlash(source);
            return new VelaServiceIndex(source, root, new Uri(root, "tuf/"), new Uri(root, "search"), null, null);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        try
        {
            using var request = RegistryRequest.Get(source);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new VelaRegistryRestoreException($"Unable to read the service index at {source}: HTTP {(int)response.StatusCode}.") { RetryAfter = RegistryRequest.GetRetryAfter(response) };
            }

            await response.Content.LoadIntoBufferAsync(MaxIndexBytes, deadline.Token).ConfigureAwait(false);
            return Parse(source, await UntrustedJson.ReadTextAsync(response.Content, deadline.Token).ConfigureAwait(false));
        }
        catch (Exception exception) when (UntrustedJson.IsBadAnswer(exception))
        {
            throw new VelaRegistryRestoreException($"Unable to read the service index at {source}: {exception.Message}", exception)
            {
                RetryAfter = RegistryRequest.GetRetryAfter(exception)
            };
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VelaRegistryRestoreException($"The service index at {source} did not respond in time.", exception);
        }
    }

    /// <summary>Reads a service index. Resources that it does not name keep their conventional place next to it.</summary>
    internal static VelaServiceIndex Parse(Uri source, string json)
    {
        var resources = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = UntrustedJson.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("resources", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                throw new VelaRegistryRestoreException($"The service index at {source} has no resources array.");
            }

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("@type", out var type) || type.ValueKind != JsonValueKind.String
                    || !item.TryGetProperty("@id", out var id) || id.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                // "PackagePublish/2.0.0": the first entry of each type wins, whatever its version.
                var name = type.GetString()!.Split('/', 2)[0];
                if (name is "PackageBaseAddress" or "TufRepository" or "SearchQueryService" or "SearchDocument" or "PackagePublish")
                {
                    resources.TryAdd(name, ReadAddress(source, name, id.GetString()!));
                }
            }
        }
        catch (JsonException exception)
        {
            throw new VelaRegistryRestoreException($"The service index at {source} is not valid JSON.", exception);
        }

        var root = resources.TryGetValue("PackageBaseAddress", out var packages) ? WithTrailingSlash(packages) : new Uri(source, "./");
        return new VelaServiceIndex(
            source,
            root,
            resources.TryGetValue("TufRepository", out var tuf) ? WithTrailingSlash(tuf) : new Uri(root, "tuf/"),
            resources.GetValueOrDefault("SearchQueryService"),
            resources.GetValueOrDefault("SearchDocument"),
            resources.GetValueOrDefault("PackagePublish"));
    }

    // The index itself is not signed, so it may not move a client to a weaker transport than the source the user chose.
    private static Uri ReadAddress(Uri source, string resource, string text)
    {
        if (!Uri.TryCreate(source, text, out var address) || address.UserInfo.Length != 0)
        {
            throw new VelaRegistryRestoreException($"The service index at {source} has an invalid {resource} address.");
        }

        return address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && HasSameOrigin(source, address))
            ? address
            : throw new VelaRegistryRestoreException(
                $"The service index at {source} sends {resource} to '{address}'. Only https addresses, or http ones on the same host as an http source, are accepted.");
    }

    /// <summary>Returns whether two addresses have the same scheme, host and port.</summary>
    public static bool HasSameOrigin(Uri left, Uri right) =>
        Uri.Compare(left, right, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;

    // Relative references replace the base's last segment unless it ends in '/', so "https://host/vela"
    // would otherwise send package and TUF requests to the host root instead of "/vela/".
    private static Uri WithTrailingSlash(Uri uri) =>
        uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.GetLeftPart(UriPartial.Path) + "/", UriKind.Absolute);
}
