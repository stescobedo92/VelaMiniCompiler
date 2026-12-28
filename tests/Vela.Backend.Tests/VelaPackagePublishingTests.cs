using System.IO.Compression;
using System.Net;
using System.Text;
using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class VelaPackagePublishingTests
{
    [Fact]
    public void PackCreatesArchiveWithManifestSourcesAndMetadata()
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root);

            Assert.True(File.Exists(archivePath));
            Assert.Equal("vela.demo.0.1.0.vpkg", Path.GetFileName(archivePath));

            var manifest = VelaPackageArchive.ReadManifest(archivePath);
            Assert.Equal(VelaPackageArchive.FormatVersion, manifest.FormatVersion);
            Assert.Equal("vela.demo", manifest.Name);
            Assert.Equal("0.1.0", manifest.Version);
            Assert.Equal("source-library", manifest.Kind);
            Assert.Contains(manifest.Files, static file => file.Path == "vela.toml");
            Assert.Contains(manifest.Files, static file => file.Path == "src/lib.vela");
            Assert.All(manifest.Files, static file => Assert.Equal(64, file.Sha256.Length));

            using var archive = ZipFile.OpenRead(archivePath);
            Assert.NotNull(archive.GetEntry("vpkg.json"));
            Assert.NotNull(archive.GetEntry("src/lib.vela"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PackAcceptsVersionOverrideAndRejectsInvalidSemVer()
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root, "1.2.3-beta.1");
            Assert.Equal("vela.demo.1.2.3-beta.1.vpkg", Path.GetFileName(archivePath));
            Assert.Equal("1.2.3-beta.1", VelaPackageArchive.ReadManifest(archivePath).Version);

            var failure = Assert.Throws<VelaRegistryException>(() => VelaPackageArchive.Pack(root, "not-a-version"));
            Assert.Contains("SemVer", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PackPublishesTheLowerCaseNameTheVersionAndTheGalleryFiles()
    {
        var root = CreatePackage("Vela.Demo", "0.1.0", "source-library");
        try
        {
            var manifest = "# header\n[package]\nname = \"Vela.Demo\" # shown name\nversion = \"0.1.0\"\nkind = \"source-library\"\nicon = \"art/icon.png\"\n\n"
                + "[dependencies]\nversion = \"^1.0.0\"\n";
            File.WriteAllText(Path.Combine(root, "vela.toml"), manifest);
            Directory.CreateDirectory(Path.Combine(root, "art"));
            var missing = Assert.Throws<VelaRegistryException>(() => VelaPackageArchive.Pack(root));
            Assert.Contains("art/icon.png", missing.Message, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(root, "art", "icon.png"), "not a PNG");
            Assert.Throws<VelaRegistryException>(() => VelaPackageArchive.Pack(root));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "artifacts")));

            File.WriteAllBytes(Path.Combine(root, "art", "icon.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            var archivePath = VelaPackageArchive.Pack(root, "2.0.0");

            Assert.Equal("vela.demo.2.0.0.vpkg", Path.GetFileName(archivePath));
            Assert.Equal(["vela.toml", "src/lib.vela", "README.md", "art/icon.png"], VelaPackageArchive.ReadManifest(archivePath).Files.Select(static file => file.Path));
            using var archive = ZipFile.OpenRead(archivePath);
            using var reader = new StreamReader(archive.GetEntry("vela.toml")!.Open());
            Assert.Equal(
                manifest.Replace("name = \"Vela.Demo\" # shown name", "name = \"vela.demo\"", StringComparison.Ordinal).Replace("\"0.1.0\"", "\"2.0.0\"", StringComparison.Ordinal),
                reader.ReadToEnd());
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(root, "vela.toml")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("LICENSE", false)]
    [InlineData("README.md", false)]
    [InlineData("vela.toml", false)]
    [InlineData("src/notes.vela", false)]
    [InlineData("src/more", true)]
    [InlineData("src", true)]
    [InlineData("artifacts", true)]
    public void PackRefusesLinks(string link, bool isFolder)
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        var outside = Directory.CreateTempSubdirectory("vela-outside-").FullName;
        try
        {
            var path = Path.GetFullPath(Path.Combine(root, link));
            var target = Path.Combine(outside, "target");
            if (File.Exists(path))
            {
                File.Move(path, target);
            }
            else if (Directory.Exists(path))
            {
                Directory.Move(path, target);
            }
            else if (isFolder)
            {
                Directory.CreateDirectory(target);
                File.WriteAllText(Path.Combine(target, "secret.vela"), "// private");
            }
            else
            {
                File.WriteAllText(target, "// private");
            }

            _ = isFolder ? Directory.CreateSymbolicLink(path, target) : File.CreateSymbolicLink(path, target);
            var before = Directory.GetFileSystemEntries(outside, "*", SearchOption.AllDirectories);
            var failure = Assert.Throws<VelaRegistryException>(() => VelaPackageArchive.Pack(root));

            Assert.Contains($"'{path}' is a link", failure.Message, StringComparison.Ordinal);
            Assert.Equal(before, Directory.GetFileSystemEntries(outside, "*", SearchOption.AllDirectories));
            Assert.False(Directory.Exists(Path.Combine(root, "artifacts")) && Directory.EnumerateFiles(Path.Combine(root, "artifacts"), "*.vpkg").Any());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void PackAcceptsAPackageThatIsOpenedThroughALink()
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        var outside = Directory.CreateTempSubdirectory("vela-outside-").FullName;
        try
        {
            var link = Directory.CreateSymbolicLink(Path.Combine(outside, "package"), root);

            Assert.True(File.Exists(VelaPackageArchive.Pack(link.FullName)));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReadManifestRejectsNonPackageArchives()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vela-not-a-package-{Guid.NewGuid():N}.vpkg");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                _ = archive.CreateEntry("unrelated.txt");
            }

            var failure = Assert.Throws<VelaRegistryException>(() => VelaPackageArchive.ReadManifest(path));
            Assert.Contains("vpkg.json", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CredentialStoreSavesFindsAndRemovesPerNormalizedSource()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vela-credentials-{Guid.NewGuid():N}.json");
        try
        {
            var store = new VelaRegistryCredentialStore(path);
            Assert.Null(store.Find("https://registry.example/v3/index.json"));

            store.Save("https://registry.example/v3/index.json/", "first-key");
            store.Save("https://other.example/v3/index.json", "other-key");
            Assert.Equal("first-key", store.Find("https://registry.example/v3/index.json"));
            Assert.Equal("other-key", store.Find("https://other.example/v3/index.json/"));

            store.Save("https://registry.example/v3/index.json", "rotated-key");
            Assert.Equal("rotated-key", store.Find("https://registry.example/v3/index.json"));

            Assert.True(store.Remove("https://registry.example/v3/index.json"));
            Assert.False(store.Remove("https://registry.example/v3/index.json"));
            Assert.Null(store.Find("https://registry.example/v3/index.json"));
            Assert.Equal("other-key", store.Find("https://other.example/v3/index.json"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CredentialStoreWritesOwnerOnlyFileWithoutLeftovers()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"vela-credentials-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "credentials.json");
        try
        {
            var store = new VelaRegistryCredentialStore(path);
            store.Save("https://registry.example/v3/index.json", "first-key");
            store.Save("https://other.example/v3/index.json", "other-key");
            Assert.True(store.Remove("https://other.example/v3/index.json"));

            Assert.Equal([path], Directory.GetFiles(directory));
            Assert.Equal("first-key", store.Find("https://registry.example/v3/index.json"));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ResolvePublishEndpointReadsServiceIndexAndPassesThroughDirectUrls()
    {
        var handler = new StubHttpHandler(request => request.Method == HttpMethod.Get
            ? Json("""{"version":"3.0.0","resources":[{"@id":"https://registry.example/api/v3/publish","@type":"PackagePublish/3.0.0"}]}""")
            : throw new InvalidOperationException("Unexpected request."));
        using var client = new VelaRegistryClient(handler);

        Assert.Equal(
            "https://registry.example/api/v3/publish",
            await client.ResolvePublishEndpointAsync("https://registry.example/v3/index.json"));
        Assert.Equal(
            "https://registry.example/api/upload",
            await client.ResolvePublishEndpointAsync("https://registry.example/api/upload/"));
    }

    [Fact]
    public async Task ResolvePublishEndpointFailsWhenIndexHasNoPublishResource()
    {
        var handler = new StubHttpHandler(static _ => Json("""{"version":"3.0.0","resources":[]}"""));
        using var client = new VelaRegistryClient(handler);

        var failure = await Assert.ThrowsAsync<VelaRegistryException>(
            () => client.ResolvePublishEndpointAsync("https://registry.example/v3/index.json"));
        Assert.Contains("PackagePublish", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://elsewhere.example/publish", "another origin")]
    [InlineData("http://registry.example/publish", "https")]
    public async Task TheServiceIndexCannotSendTheApiKeyElsewhere(string endpoint, string expectedFragment)
    {
        using var client = new VelaRegistryClient(new StubHttpHandler(
            _ => Json($$"""{"version":"3.0.0","resources":[{"@id":"{{endpoint}}","@type":"PackagePublish/2.0.0"}]}""")));

        var failure = await Assert.ThrowsAsync<VelaRegistryException>(
            () => client.ResolvePublishEndpointAsync("https://registry.example/v3/index.json"));
        Assert.Contains(expectedFragment, failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("""{"code":"invalid_package","detail":"The icon\u001b[2J is too large."}""", " The registry says: The icon[2J is too large.")]
    [InlineData("""{"code":"invalid_package","detail":"The icon\ud800 is too large."}""", "")]
    public async Task PushShowsTheReasonOfTheRegistryWhenItIsText(string answer, string reason)
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root);
            using var client = new VelaRegistryClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/problem+json")
            }));

            var failure = await Assert.ThrowsAsync<VelaRegistryException>(
                () => client.PushAsync(archivePath, "https://registry.example/api/v2/package", "secret-key"));
            Assert.EndsWith(reason, failure.Message, StringComparison.Ordinal);
            Assert.Equal(reason.Length != 0, failure.Message.Contains("The registry says", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PushSendsApiKeyAndArchiveAndMapsRegistryResponses()
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root);
            HttpRequestMessage? observed = null;
            var handler = new StubHttpHandler(request =>
            {
                observed = request;
                return new HttpResponseMessage(HttpStatusCode.Created);
            });
            using var client = new VelaRegistryClient(handler);

            var result = await client.PushAsync(archivePath, "https://registry.example/api/v3/publish", "secret-key");

            Assert.Equal(201, result.StatusCode);
            Assert.Contains("vela.demo v0.1.0", result.Message, StringComparison.Ordinal);
            Assert.NotNull(observed);
            Assert.Equal(HttpMethod.Put, observed!.Method);
            Assert.Equal("secret-key", Assert.Single(observed.Headers.GetValues(VelaRegistryClient.ApiKeyHeader)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "API key")]
    [InlineData(HttpStatusCode.Conflict, "already exists")]
    [InlineData(HttpStatusCode.InternalServerError, "HTTP 500")]
    public async Task PushSurfacesRegistryFailuresAsActionableErrors(HttpStatusCode status, string expectedFragment)
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root);
            var handler = new StubHttpHandler(_ => new HttpResponseMessage(status));
            using var client = new VelaRegistryClient(handler);

            var failure = await Assert.ThrowsAsync<VelaRegistryException>(
                () => client.PushAsync(archivePath, "https://registry.example/api/v3/publish", "secret-key"));
            Assert.Contains(expectedFragment, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A conflict has several causes, so the advice for a repeated version cannot follow the reason of another one.</summary>
    [Fact]
    public async Task PushLeavesTheCauseOfAConflictToTheRegistry()
    {
        var root = CreatePackage("vela.demo", "0.1.0", "source-library");
        try
        {
            var archivePath = VelaPackageArchive.Pack(root);
            using var client = new VelaRegistryClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("{\"detail\":\"The name is too similar to 'vela.dem0'.\"}", Encoding.UTF8, "application/problem+json")
            }));

            var failure = await Assert.ThrowsAsync<VelaRegistryException>(
                () => client.PushAsync(archivePath, "https://registry.example/api/v3/publish", "secret-key"));
            Assert.Equal("The registry cannot add vela.demo v0.1.0. The registry says: The name is too similar to 'vela.dem0'.", failure.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreatePackage(string name, string version, string kind)
    {
        var root = Path.Combine(Path.GetTempPath(), $"vela-package-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "vela.toml"), $"""
            [package]
            name = "{name}"
            version = "{version}"
            kind = "{kind}"
            """);
        File.WriteAllText(Path.Combine(root, "src", "lib.vela"), """
            public fn double(value: Int) -> Int {
                return value * 2;
            }
            """);
        File.WriteAllText(Path.Combine(root, "README.md"), $"# {name}");
        return root;
    }

    private static HttpResponseMessage Json(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
