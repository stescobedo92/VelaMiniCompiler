using System.Net;
using System.Text;
using System.Text.Json;
using Vela.Packages;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class RegistryRestoreRegressionTests : IDisposable
{
    private const string PackageName = "acme.demo";
    private const string Version = "1.0.0";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vela-packages-tests", Guid.NewGuid().ToString("N"));

    private VelaRestoreOptions Options => new()
    {
        AllowUnsigned = true,
        TrustStoreDirectory = Path.Combine(_root, "trust")
    };

    [Fact]
    public async Task FileRegistry_IsolatesSourcesAndIgnoresUnscopedCache()
    {
        var firstRoot = Path.Combine(_root, "first-registry");
        var secondRoot = Path.Combine(_root, "second-registry");
        WritePackage(Path.Combine(firstRoot, PackageName, Version), "first registry");
        WritePackage(Path.Combine(secondRoot, PackageName, Version), "second registry");
        var legacyPackage = WritePackage(Path.Combine(_root, "legacy-source"), "unscoped cache");
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));
        cache.StoreExtracted(PackageName, Version, legacyPackage);

        using var client = new VelaRestoreClient(cache, options: Options);
        var first = await client.RestoreAsync(PackageName, Version, new Uri(firstRoot).AbsoluteUri);
        var second = await client.RestoreAsync(PackageName, Version, new Uri(secondRoot).AbsoluteUri);
        var firstAgain = await client.RestoreAsync(PackageName, Version, new Uri(firstRoot).AbsoluteUri);

        Assert.Equal("first registry", await ReadContentAsync(first));
        Assert.Equal("second registry", await ReadContentAsync(second));
        Assert.NotEqual(first.Path, second.Path);
        Assert.NotEqual(cache.GetPackagePath(PackageName, Version), first.Path);
        Assert.Equal(first.Path, firstAgain.Path);
    }

    [Theory]
    [InlineData("https://first.invalid/", "https://second.invalid/")]
    [InlineData("https://registry.invalid/first/", "https://registry.invalid/second/")]
    public async Task HttpRegistry_IsolatesSourcesAndArchives(string firstUrl, string secondUrl)
    {
        var firstArchive = CreateArchive("first", "first registry");
        var secondArchive = CreateArchive("second", "second registry");
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));
        var firstSource = new Uri(firstUrl);
        var secondSource = new Uri(secondUrl);
        using var handler = new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            return uri.AbsolutePath.EndsWith("package.vlpkg", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(uri.AbsoluteUri.StartsWith(firstSource.AbsoluteUri, StringComparison.Ordinal) ? firstArchive : secondArchive)
                }
                : MetadataResponse(uri.AbsolutePath);
        });
        using var client = new VelaRestoreClient(cache, handler, options: Options);

        var first = await client.RestoreAsync(PackageName, Version, firstSource.AbsoluteUri);
        var second = await client.RestoreAsync(PackageName, Version, secondSource.AbsoluteUri);

        Assert.Equal("first registry", await ReadContentAsync(first));
        Assert.Equal("second registry", await ReadContentAsync(second));
        Assert.NotEqual(first.Path, second.Path);
        Assert.Equal(firstArchive, await File.ReadAllBytesAsync(cache.ForRegistry(firstSource).GetArchivePath(PackageName, Version)));
        Assert.Equal(secondArchive, await File.ReadAllBytesAsync(cache.ForRegistry(secondSource).GetArchivePath(PackageName, Version)));
    }

    [Theory]
    [InlineData(500, 200)]
    [InlineData(200, 500)]
    [InlineData(404, 500)]
    [InlineData(401, 200)]
    [InlineData(200, 403)]
    [InlineData(200, 429)]
    [InlineData(404, 200)]
    [InlineData(200, 404)]
    public async Task HttpRegistry_RejectsUnavailableOrIncompleteTufMetadata(int rootStatus, int targetsStatus)
    {
        var archive = CreateArchive("source", "package content");
        var source = new Uri("https://registry.invalid/");
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));
        using var handler = new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/tuf/root.json" => new HttpResponseMessage((HttpStatusCode)rootStatus) { Content = new StringContent("{}") },
            "/tuf/targets.json" => new HttpResponseMessage((HttpStatusCode)targetsStatus) { Content = new StringContent("{}") },
            var path when path.EndsWith("package.vlpkg", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive)
            },
            var path => MetadataResponse(path)
        });
        using var client = new VelaRestoreClient(cache, handler, options: Options);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() =>
            client.RestoreAsync(PackageName, Version, source.AbsoluteUri));

        Assert.Contains("TUF metadata", error.Message, StringComparison.Ordinal);
        Assert.False(cache.ForRegistry(source).HasExtracted(PackageName, Version));
        Assert.False(File.Exists(cache.ForRegistry(source).GetArchivePath(PackageName, Version)));
    }

    [Theory]
    [InlineData("root.json")]
    [InlineData("targets.json")]
    public async Task FileRegistry_RejectsIncompleteTufMetadata(string presentFile)
    {
        var archive = CreateArchive("source", "package content");
        var registryRoot = Path.Combine(_root, "registry");
        var versionDirectory = Path.Combine(registryRoot, PackageName, Version);
        Directory.CreateDirectory(versionDirectory);
        await File.WriteAllBytesAsync(Path.Combine(versionDirectory, "package.vlpkg"), archive);
        Directory.CreateDirectory(Path.Combine(registryRoot, "tuf"));
        await File.WriteAllTextAsync(Path.Combine(registryRoot, "tuf", presentFile), "{}");
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options: Options);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() =>
            client.RestoreAsync(PackageName, Version, new Uri(registryRoot).AbsoluteUri));

        Assert.Contains("incomplete", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpRegistry_ReportsMalformedTufAsRestoreError()
    {
        var archive = CreateArchive("source", "package content");
        using var handler = new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/tuf/root.json" or "/tuf/targets.json" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"signed\":null,\"signatures\":[]}")
            },
            var path when path.EndsWith("package.vlpkg", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive)
            },
            var path => MetadataResponse(path)
        });
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), handler, options: Options);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() =>
            client.RestoreAsync(PackageName, Version, "https://registry.invalid/"));

        Assert.Contains("TUF metadata", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("^1.0.0", "1.9.0")]
    [InlineData("~1.0.0", "1.0.8")]
    [InlineData(">=1.0.0 <2.0.0", "1.9.0")]
    [InlineData("1.0.0 - 1.0.8", "1.0.8")]
    [InlineData("1.0.0-beta || 1.9.0", "1.9.0")]
    [InlineData("1.0.0+build || 1.9.0", "1.9.0")]
    [InlineData("*", "2.0.0")]
    [InlineData("latest", "2.0.0")]
    [InlineData("1.0.0", "1.0.0")]
    public async Task HttpRegistry_ResolvesVersionsConsistentlyWithFileRegistry(string range, string expected)
    {
        var versions = new[] { "1.0.0", "1.0.8", "1.9.0", "2.0.0" };
        var archives = versions.ToDictionary(version => version, version => CreateArchive("source-" + version, version, version));
        var registryRoot = Path.Combine(_root, "registry");
        foreach (var version in versions)
        {
            WritePackage(Path.Combine(registryRoot, PackageName, version), version, version);
        }

        var indexRequested = false;
        using var handler = new StubHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("index.json", StringComparison.Ordinal))
            {
                indexRequested = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { versions }), Encoding.UTF8, "application/json")
                };
            }

            if (path.StartsWith("/tuf/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var requestedVersion = path.Split('/')[3];
            return path.EndsWith("package.vlpkg", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archives[requestedVersion]) }
                : MetadataResponse(path, requestedVersion);
        });
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), handler, options: Options);

        var http = await client.RestoreAsync(PackageName, range, "https://registry.invalid/");
        var file = await client.RestoreAsync(PackageName, range, new Uri(registryRoot).AbsoluteUri);

        Assert.Equal(expected, http.Version);
        Assert.Equal(file.Version, http.Version);
        Assert.Equal(expected, await ReadContentAsync(http));
        Assert.Equal(range != Version, indexRequested);
    }

    [Theory]
    [InlineData("slow", "is too slow: less than 64 KiB arrived in 0.2 seconds")]
    [InlineData("cut", "could not be read until its end")]
    public async Task ASlowArchiveEndsWithAnError(string failure, string expected)
    {
        var archive = CreateArchive("slow", "slow");
        using var client = NewClient(
            request => request.RequestUri!.AbsolutePath.EndsWith(VelaDependencyArchive.Extension, StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FailingStream(archive, isSlow: failure == "slow")) }
                : MetadataResponse(request.RequestUri.AbsolutePath),
            progressLimit: failure == "slow" ? 0.2 : 30);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(PackageName, Version, "https://registry.example/vela/"));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFewBytesAtATimeDoNotKeepADownloadOpen()
    {
        var archive = CreateArchive("drops", Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(512 * 1024)));
        using var client = NewClient(
            request => request.RequestUri!.AbsolutePath.EndsWith(VelaDependencyArchive.Extension, StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SteadyStream(archive, bytes: 1, milliseconds: 10)) }
                : MetadataResponse(request.RequestUri.AbsolutePath),
            progressLimit: 0.5);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => client.RestoreAsync(PackageName, Version, "https://registry.example/vela/").WaitAsync(TimeSpan.FromSeconds(60)));

        Assert.Contains("is too slow: less than 64 KiB arrived in 0.5 seconds", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALargeArchiveMayTakeLongerThanTheLimit()
    {
        // Random text does not compress, so the archive needs several times the bytes that each limit asks for. Each piece comes
        // far before the limit, because a busy computer can add a long pause.
        var archive = CreateArchive("large", Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(512 * 1024)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var client = NewClient(
            request => request.RequestUri!.AbsolutePath.EndsWith(VelaDependencyArchive.Extension, StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SteadyStream(archive, bytes: 64 * 1024, milliseconds: 400)) }
                : MetadataResponse(request.RequestUri.AbsolutePath),
            progressLimit: 3);

        var restored = await client.RestoreAsync(PackageName, Version, "https://registry.example/vela/");

        Assert.Equal(Version, restored.Version);
        Assert.True(clock.Elapsed > client.ProgressLimit, $"The test took {clock.Elapsed}, so it does not prove anything.");
    }

    [Fact]
    public async Task ARegistryThatDoesNotAnswerIsExplained()
    {
        using var client = NewClient(static _ => throw new TaskCanceledException("The request timed out.", new TimeoutException()));

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(PackageName, Version, "https://registry.example/vela/"));

        Assert.Contains("did not answer 'https://registry.example/vela/", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://someone:hidden-word@registry.example/vela/")]
    [InlineData("https://someone:hidden-word#1@registry.example/vela/")]
    [InlineData("https://someone:hidden-word/1@registry.example/vela/")]
    public async Task AnAddressWithAPasswordIsRefusedWithoutRepeatingIt(string source)
    {
        using var client = NewClient(static _ => throw new InvalidOperationException("Nothing must be asked."));

        var restore = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(PackageName, Version, source));
        var normalize = Assert.Throws<VelaRegistryRestoreException>(() => VelaRegistrySource.Normalize(source));

        Assert.Contains("a user name or a password", restore.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-word", $"{restore}{normalize}", StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private VelaRestoreClient NewClient(Func<HttpRequestMessage, HttpResponseMessage> respond, double progressLimit = 30) =>
        new(new VelaPackageCache(Path.Combine(_root, "cache")), TestRegistry.Options(_root, allowUnsignedHttp: true), new StubHttpHandler(respond))
        {
            ProgressLimit = TimeSpan.FromSeconds(progressLimit)
        };

    private static Task<string> ReadContentAsync(VelaRestoredPackage package) =>
        File.ReadAllTextAsync(Path.Combine(package.Path, "src", "lib.vela"));

    private static string WritePackage(string directory, string content, string version = Version)
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "vela.toml"), $"[package]\nname = \"{PackageName}\"\nversion = \"{version}\"\nkind = \"source-library\"\n");
        File.WriteAllText(Path.Combine(directory, "src", "lib.vela"), content);
        return directory;
    }

    private byte[] CreateArchive(string fixtureName, string content, string version = Version)
    {
        var directory = WritePackage(Path.Combine(_root, fixtureName), content, version);
        var archive = Path.Combine(_root, fixtureName + VelaDependencyArchive.Extension);
        VelaDependencyArchive.Pack(directory, archive);
        return File.ReadAllBytes(archive);
    }

    private static HttpResponseMessage MetadataResponse(string path, string version = Version)
    {
        if (!path.EndsWith("manifest.json", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var manifest = new VelaPackageManifest(PackageName, version, VelaPackageKind.SourceLibrary, new Dictionary<string, string>());
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(manifest, VelaPackageJsonContext.Default.VelaPackageManifest), Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    /// <summary>Gives the first bytes of an archive, and then waits for ever or loses the connection.</summary>
    private sealed class FailingStream(byte[] content, bool isSlow) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0)
            {
                return await base.ReadAsync(buffer[..8], cancellationToken);
            }

            await Task.Delay(isSlow ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, cancellationToken);
            throw new IOException("Connection reset by peer.");
        }
    }

    /// <summary>Gives the content in pieces, with a pause before each one.</summary>
    private sealed class SteadyStream(byte[] content, int bytes, int milliseconds) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(milliseconds, cancellationToken);
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, bytes)], cancellationToken);
        }
    }
}
