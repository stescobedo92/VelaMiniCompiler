using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Vela.Packages.Tuf;

namespace Vela.Packages.Tests;

internal static class TestRegistry
{
    public static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "vela-packages-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Options with an isolated trust store, so tests never read or pin roots in the user's profile.</summary>
    public static VelaRestoreOptions Options(string workRoot, bool allowUnsignedHttp = false, string? trustedRootPath = null) =>
        new()
        {
            TrustStoreDirectory = Path.Combine(workRoot, "trust"),
            AllowUnsignedHttp = allowUnsignedHttp,
            AllowUnsignedFile = true,
            TrustOnFirstUse = true,
            TrustedRootPath = trustedRootPath
        };

    /// <summary>Packs a minimal source-library package and returns the archive path.</summary>
    public static string PackPackage(string workRoot, string name, string version, string body = "pub fn ok() -> bool { true }")
    {
        var packageRoot = Path.Combine(workRoot, "source", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(packageRoot, "src"));
        File.WriteAllText(
            Path.Combine(packageRoot, "vela.toml"),
            $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"source-library\"\n");
        File.WriteAllText(Path.Combine(packageRoot, "src", "lib.vela"), body);
        return VelaDependencyArchive.Pack(
            packageRoot,
            Path.Combine(workRoot, "archives", Guid.NewGuid().ToString("N"), $"{name}-{version}{VelaDependencyArchive.Extension}"));
    }

    public static TufTargetFile TargetFor(string archivePath) =>
        new(new FileInfo(archivePath).Length, new TufTargetHashes(TufVerifier.ComputeSha256Hex(archivePath)));

    /// <summary>Copies an archive into a file registry at <c>&lt;name&gt;/&lt;version&gt;/package.vlpkg</c>.</summary>
    public static void Publish(string registryRoot, string name, string version, string archivePath)
    {
        var versionDirectory = Path.Combine(registryRoot, name, version);
        Directory.CreateDirectory(versionDirectory);
        File.Copy(archivePath, Path.Combine(versionDirectory, $"package{VelaDependencyArchive.Extension}"), overwrite: true);
    }

    public static void WriteTuf(string registryRoot, string rootJson, string targetsJson)
    {
        var tufDirectory = Path.Combine(registryRoot, "tuf");
        Directory.CreateDirectory(tufDirectory);
        File.WriteAllText(Path.Combine(tufDirectory, "root.json"), rootJson);
        File.WriteAllText(Path.Combine(tufDirectory, "targets.json"), targetsJson);
    }

    /// <summary>Publishes one step of a root rotation chain as <c>tuf/&lt;version&gt;.root.json</c>.</summary>
    public static void WriteVersionedRoot(string registryRoot, int version, string rootJson)
    {
        var tufDirectory = Path.Combine(registryRoot, "tuf");
        Directory.CreateDirectory(tufDirectory);
        File.WriteAllText(Path.Combine(tufDirectory, $"{version.ToString(CultureInfo.InvariantCulture)}.root.json"), rootJson);
    }

    public static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of temporary test data.
        }
    }
}

/// <summary>Serves fixed responses by absolute URI and records every request.</summary>
internal sealed class FakeRegistryHandler(IReadOnlyDictionary<string, byte[]> responses, Func<byte[], HttpContent>? toContent = null) : HttpMessageHandler
{
    private readonly ConcurrentQueue<string> _requestedUris = [];
    private readonly ConcurrentQueue<Version> _requestedVersions = [];

    public IReadOnlyCollection<string> RequestedUris => _requestedUris;

    /// <summary>Gets the newest version of HTTP that each request accepts.</summary>
    public IReadOnlyCollection<Version> RequestedVersions => _requestedVersions;

    /// <summary>Gets the answer for a document that the registry does not have.</summary>
    public HttpStatusCode MissingStatus { get; init; } = HttpStatusCode.NotFound;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!.AbsoluteUri;
        _requestedUris.Enqueue(uri);
        _requestedVersions.Enqueue(request.Version);
        return Task.FromResult(responses.TryGetValue(uri, out var body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = toContent?.Invoke(body) ?? new ByteArrayContent(body) }
            : new HttpResponseMessage(MissingStatus));
    }
}

/// <summary>Lets a test hold or replace the answers of a registry; <see langword="null"/> means its own answer.</summary>
/// <param name="registry">The registry.</param>
/// <param name="intercept">Gets the address and how many times it was asked for, starting with 1.</param>
internal sealed class InterceptingHandler(FakeRegistryHandler registry, Func<string, int, CancellationToken, Task<HttpResponseMessage?>> intercept) : DelegatingHandler(registry)
{
    private readonly ConcurrentDictionary<string, int> _requests = new(StringComparer.Ordinal);

    public int RequestsOf(string uri) => _requests.GetValueOrDefault(uri);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!.AbsoluteUri;
        return await intercept(uri, _requests.AddOrUpdate(uri, 1, static (_, count) => count + 1), cancellationToken) ?? await base.SendAsync(request, cancellationToken);
    }
}
