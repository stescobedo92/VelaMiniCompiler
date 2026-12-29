using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class PublicationTests
{
    [Fact]
    public async Task PublishedArchiveIsReadableEverywhereAndImmutable()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        var archive = TestArchive.Create(files: [("README.md", "# Demo"u8.ToArray()), ("icon.png", TestArchive.Png)], manifest: "icon = \"icon.png\"\n");

        using var created = await registry.PushAsync(archive, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(new Uri(registry.Address, "packages/acme.demo/1.0.0"), created.Headers.Location);

        foreach (var path in new[] { "v3/packages/acme.demo/1.0.0/package.vlpkg", "api/v1/packages/ACME.Demo/1.0.0/download" })
        {
            using var response = await registry.Client.GetAsync(path);
            Assert.Equal(archive, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Contains("immutable", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal("acme.demo.1.0.0.vpkg", response.Content.Headers.ContentDisposition!.FileName);
        }

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_exists", await registry.PushAsync(TestArchive.Create(source: "replacement"), key));
        Assert.Equal(archive, await registry.Client.GetByteArrayAsync("v3/packages/acme.demo/1.0.0/package.vlpkg"));

        var index = await registry.GetJsonAsync("v3/packages/acme.demo/index.json");
        Assert.Equal("1.0.0", Assert.Single(index.GetProperty("versions").EnumerateArray()).GetString());
        var manifest = await registry.GetJsonAsync("v3/packages/acme.demo/1.0.0/manifest.json");
        Assert.Equal("SourceLibrary", manifest.GetProperty("kind").GetString());
        var version = await registry.GetJsonAsync("api/v1/packages/acme.demo/1.0.0");
        Assert.Equal("# Demo", version.GetProperty("readme").GetString());
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
    }

    [Fact]
    public async Task IconIsServedAsAnInertImage()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        using (await registry.PushAsync(TestArchive.Create(files: [("icon.png", TestArchive.Png)], manifest: "icon = \"icon.png\"\n"), key))
        {
        }

        await registry.PublishAsync(key, "acme.plain");
        using var icon = await registry.Client.GetAsync("api/v1/packages/acme.demo/1.0.0/icon");
        Assert.Equal(TestArchive.Png, await icon.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", icon.Content.Headers.ContentType!.MediaType);
        Assert.Equal(RegistryApplication.ContentPolicy + "; sandbox", Assert.Single(icon.Headers.GetValues("Content-Security-Policy")));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await registry.Client.GetAsync("api/v1/packages/acme.plain/1.0.0/icon"));
    }

    [Theory]
    [InlineData("https://packages.example.test", "https", HttpStatusCode.Unauthorized, true)]
    [InlineData("https://packages.example.test", "http", HttpStatusCode.Forbidden, false)]
    [InlineData(null, "https", HttpStatusCode.Unauthorized, false)]
    public async Task EveryAnswerHasTheHeadersThatProtectBrowsers(string? publicUrl, string scheme, HttpStatusCode withoutSession, bool onlyHttps)
    {
        await using var registry = await RegistryFixture.CreateAsync(("TrustedProxies", "127.0.0.1"));
        if (publicUrl is not null)
        {
            await registry.RestartAsync(("PublicUrl", publicUrl));
        }

        foreach (var (path, status) in new[]
        {
            ("health", HttpStatusCode.OK), ("v3/index.json", HttpStatusCode.OK), ("v3/tuf/root.json", HttpStatusCode.OK),
            ("api/v1/auth/me", withoutSession), ("api/v1/packages/nothing", HttpStatusCode.NotFound), ("nothing", HttpStatusCode.NotFound)
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Forwarded-Proto", scheme);
            using var response = await registry.Client.SendAsync(request);
            Assert.Equal((path, status), (path, response.StatusCode));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
            Assert.Equal(
                "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal(onlyHttps, response.Headers.TryGetValues("Strict-Transport-Security", out var transport));
            Assert.Equal(onlyHttps ? ["max-age=31536000"] : [], transport ?? []);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("vela_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("wrong")]
    public async Task MissingOrUnknownKeysAreRejected(string? key)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var response = await registry.PushAsync(TestArchive.Create(), key);
        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        if (key is not null)
        {
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", response);
        }

        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(registry.DataPath, "packages")));
    }

    [Fact]
    public async Task SeveralKeysInOneRequestAreRejected()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v2/package") { Content = new MultipartFormDataContent { { new ByteArrayContent([1]), "package" } } };
        request.Headers.Add("X-Vela-ApiKey", [key, key]);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.Client.SendAsync(request));
    }

    [Fact]
    public async Task KeyScopesPatternAndExpiryAreEnforced()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var newOnly = await ana.CreateKeyAsync(scopes: "push-new");
        var versionOnly = await ana.CreateKeyAsync(scopes: "push-version");
        var acmeOnly = await ana.CreateKeyAsync("acme.*", days: 1);
        var unlistOnly = await ana.CreateKeyAsync(scopes: "unlist");

        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("acme.a"), versionOnly));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("acme.a"), unlistOnly));
        await registry.PublishAsync(newOnly, "acme.a");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("acme.a", "1.1.0"), newOnly));
        await registry.PublishAsync(versionOnly, "acme.a", "1.1.0");
        await registry.PublishAsync(acmeOnly, "acme.b");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("other.c"), acmeOnly));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Forbidden, "scope", await registry.PushAsync(TestArchive.Create("acme"), acmeOnly));

        registry.Clock.Advance(TimeSpan.FromDays(2));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(TestArchive.Create("acme.d"), acmeOnly));
    }

    [Fact]
    public async Task DeletedKeysStopWorkingAndSecretsAreNeverStoredOrLogged()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        var listed = Assert.Single((await ana.GetJsonAsync("api/v1/account/api-keys")).EnumerateArray());
        Assert.False(listed.TryGetProperty("secret", out _));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, listed.GetProperty("lastUsedAt").ValueKind);
        await Browser.SucceedAsync(ana.DeleteAsync("api/v1/account/api-keys/" + listed.GetProperty("id").GetString()));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(TestArchive.Create("acme.other"), key));

        await registry.StopAsync();
        var session = ana.Cookies.GetCookies(registry.Address)["vela-session"]!.Value;
        foreach (var path in Directory.EnumerateFiles(registry.DataPath, "registry.db*"))
        {
            var content = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
            Assert.DoesNotContain(key[5..], content, StringComparison.Ordinal);
            Assert.DoesNotContain(session, content, StringComparison.Ordinal);
            Assert.DoesNotContain(RegistryFixture.Password, content, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(registry.Log, line => line.Contains(key[5..], StringComparison.Ordinal) || line.Contains(RegistryFixture.Password, StringComparison.Ordinal));
        await registry.StartAsync();
    }

    [Theory]
    [InlineData("Acme.Demo", "1.0.0", "", "")]
    [InlineData("autocomplete", "1.0.0", "", "")]
    [InlineData("acme..demo", "1.0.0", "", "")]
    [InlineData("con", "1.0.0", "", "")]
    [InlineData("acme.demo", "01.0.0", "", "")]
    [InlineData("acme.demo", "1.0", "", "")]
    [InlineData("acme.demo", "99999999999999.0.0", "", "")]
    [InlineData("acme.demo", "1.0.0+build.1", "", "")]
    [InlineData("acme.demo", "1.0.0", "project_url = \"javascript:alert(1)\"", "")]
    [InlineData("acme.demo", "1.0.0", "icon = \"missing.png\"", "")]
    [InlineData("acme.demo", "1.0.0", "", "acme.core = { path = \"../core\" }")]
    [InlineData("acme.demo", "1.0.0", "", "acme.core = { version = \"1.0.0\", source = \"https://elsewhere.test/v3/index.json\" }")]
    [InlineData("acme.demo", "1.0.0", "", "acme.core = { version = \"1.0.0\", source = \"file:///registry/%00\" }")]
    [InlineData("acme.demo", "1.0.0", "", "acme.core = \"not a range\"")]
    public async Task InvalidManifestsAreRejected(string name, string version, string manifest, string dependencies)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(name, version, manifest, dependencies), key));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(registry.DataPath, "packages")));
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("/outside.txt")]
    public async Task UnsafeArchivePathsAreRejected(string path)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(files: [(path, [1])]), key));
        Assert.Empty(Directory.GetFiles(registry.Root, "outside.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ArchiveLimitsAreEnforcedWithoutExtracting()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxExpandedBytes", "4096"), ("MaxArchiveEntries", "4"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(source: new string('x', 100_000)), key));
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(files: [("a.txt", []), ("b.txt", [])]), key));
        await registry.PublishAsync(key, "acme.small");
    }

    [Fact]
    public async Task ArchivesWithoutAFileListOrAManifestAreRejected()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(withFileList: false), key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync("not a zip"u8.ToArray(), key));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_package", await registry.PushAsync(TestArchive.Create(), key, field: "file"));
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v2/package") { Content = new ByteArrayContent(TestArchive.Create()) };
        request.Headers.Add("X-Vela-ApiKey", key);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_package", await registry.Client.SendAsync(request));
    }

    [Theory]
    [InlineData(2_000)]
    [InlineData(400_000)]
    [InlineData(8_000_000)]
    public async Task OversizedUploadsAnswer413(int size)
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxPackageBytes", "1024"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.RequestEntityTooLarge, "package_too_large", await registry.PushAsync(new byte[size], key));

        // Without a Content-Length the size is known only while reading.
        using var content = new MultipartFormDataContent { { new ByteArrayContent(new byte[2_000]), "package" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v2/package") { Content = content };
        request.Headers.Add("X-Vela-ApiKey", key);
        request.Headers.TransferEncodingChunked = true;
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.RequestEntityTooLarge, "package_too_large", await registry.Client.SendAsync(request));
        Assert.Empty(Directory.GetFileSystemEntries(registry.UploadsPath));
    }

    [Fact]
    public async Task ARefusedLargeUploadStillGetsItsAnswer()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxPackageBytes", "4000000"));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await RegistryFixture.AssertProblemAsync(
                HttpStatusCode.Unauthorized, "unauthenticated", await registry.PushAsync(new byte[3_000_000], "vela_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
        }
    }

    [Fact]
    public async Task OtherRoutesKeepASmallBodyLimit()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var browser = registry.OpenBrowser();
        await RegistryFixture.AssertProblemAsync(
            HttpStatusCode.RequestEntityTooLarge, "package_too_large", await browser.PostAsync("api/v1/auth/login", new { login = new string('a', 200_000) }));
    }

    [Fact]
    public async Task TruncatedUploadLeavesNothingBehind()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var connection = await StartUploadAsync(registry, await ana.CreateKeyAsync());
        connection.Client.Shutdown(SocketShutdown.Send);
        await WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == 0);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(registry.DataPath, "packages")));
    }

    [Fact]
    public async Task ConcurrentUploadsAreLimited()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxConcurrentUploads", "1"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        using var connection = await StartUploadAsync(registry, key);
        using var rejected = await registry.PushAsync(TestArchive.Create(), key);
        Assert.NotNull(rejected.Headers.RetryAfter);
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", rejected);
        connection.Client.Shutdown(SocketShutdown.Send);
        await WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == 0);
        await registry.PublishAsync(key, "acme.demo");
    }

    [Fact]
    public async Task OneAccountOrNetworkCannotHoldEveryUploadSlot()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxUploadsPerClient", "2"), ("TrustedProxies", "127.0.0.1"));
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (anaKey, beaKey) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        using var first = await StartUploadAsync(registry, anaKey, "198.51.100.1");
        using var second = await StartUploadAsync(registry, anaKey, "198.51.100.2", uploads: 2);

        // Neither a third network nor the network of an open upload gives the account, or the network, another slot.
        await RefusedAsync(anaKey, "198.51.100.3");
        using var third = await StartUploadAsync(registry, beaKey, "198.51.100.1", uploads: 3);
        await RefusedAsync(beaKey, "198.51.100.1");
        using var accepted = await PushFromAsync(beaKey, "198.51.100.4");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);

        first.Client.Shutdown(SocketShutdown.Send);
        await WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == 2);
        using var again = await PushFromAsync(anaKey, "198.51.100.3", "acme.other");
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);

        async Task RefusedAsync(string key, string client)
        {
            using var refused = await PushFromAsync(key, client);
            Assert.NotNull(refused.Headers.RetryAfter);
            await RegistryFixture.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rate_limited", refused);
        }

        async Task<HttpResponseMessage> PushFromAsync(string key, string client, string name = "acme.demo")
        {
            using var content = new MultipartFormDataContent { { new ByteArrayContent(TestArchive.Create(name)), "package", "package.vpkg" } };
            using var request = new HttpRequestMessage(HttpMethod.Put, "api/v2/package") { Content = content };
            request.Headers.Add("X-Vela-ApiKey", key);
            request.Headers.Add("X-Forwarded-For", client);
            return await registry.Client.SendAsync(request);
        }
    }

    [Theory]
    [InlineData("UploadTimeoutSeconds", "3")]
    [InlineData("MinUploadBytesPerSecond", "4000")]
    public async Task AnUploadThatDoesNotFinishInTimeIsGivenUp(string setting, string value)
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxConcurrentUploads", "1"), (setting, value));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        using var connection = await StartUploadAsync(registry, key);
        await WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == 0);
        using var reader = new StreamReader(connection.GetStream());
        Assert.Equal("HTTP/1.1 408 Request Timeout", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        lock (registry.Log)
        {
            Assert.Single(registry.Log, static line => line.Contains("refused code=upload_timeout ", StringComparison.Ordinal));
        }

        // The place is free again. On a busy computer this upload can also need more time than the limit of the test.
        using var next = await registry.PushAsync(TestArchive.Create(), key);
        Assert.Contains(next.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.RequestTimeout });
    }

    [Fact]
    public async Task TwoPushesOfOneVersionHaveOneWinner()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        var archives = Enumerable.Range(0, 4).Select(index => TestArchive.Create(source: "fn demo_value() -> Int { return " + index + "; }")).ToArray();
        var responses = await Task.WhenAll(archives.Select(archive => registry.PushAsync(archive, key)));
        var winner = Assert.Single(Enumerable.Range(0, 4), index => responses[index].StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, responses.Count(static response => response.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(archives[winner], await registry.Client.GetByteArrayAsync("v3/packages/acme.demo/1.0.0/package.vlpkg"));
        var target = (await registry.VerifiedTargetsAsync())[TestArchive.Target("acme.demo", "1.0.0")];
        Assert.Equal(archives[winner].Length, target.Length);
    }

    [Fact]
    public async Task VersionsThatDifferOnlyInCaseAreTheSameVersion()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo", "1.0.0-Beta");
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.Conflict, "version_exists", await registry.PushAsync(TestArchive.Create(version: "1.0.0-beta"), key));
    }

    [Fact]
    public async Task ServiceIndexNamesEveryResourceBelowThePublicUrl()
    {
        await using var registry = await RegistryFixture.CreateAsync(("PublicUrl", "http://localhost:9/base/"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "v3/index.json");
        request.Headers.Host = "attacker.test";
        request.Headers.Add("X-Forwarded-Host", "attacker.test");
        using var response = await registry.Client.SendAsync(request);
        using var index = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var resources = index.RootElement.GetProperty("resources").EnumerateArray()
            .ToDictionary(resource => resource.GetProperty("@type").GetString()!, resource => resource.GetProperty("@id").GetString());
        Assert.Equal("http://localhost:9/base/api/v2/package", resources["PackagePublish/2.0.0"]);
        Assert.Equal("http://localhost:9/base/v3/", resources["PackageBaseAddress/3.0.0"]);
        Assert.Equal("http://localhost:9/base/v3/search", resources["SearchQueryService/3.0.0"]);
        Assert.Equal("http://localhost:9/base/v3/tuf/", resources["TufRepository/1.0.0"]);
        Assert.Equal("http://localhost:9/base/packages/{id}/{version}", resources["PackageDetailsUriTemplate/5.1.0"]);
    }

    [Theory]
    [InlineData("v3/packages/acme%5Cdemo/1.0.0/package.vlpkg")]
    [InlineData("v3/packages/..%2F..%2Ftrust/1.0.0/package.vlpkg")]
    [InlineData("v3/packages/acme.demo/..%5C..%5C1.0.0/package.vlpkg")]
    [InlineData("v3/tuf/02.root.json")]
    [InlineData("v3/tuf/..%5C1.root.json")]
    [InlineData("v3/tuf/targets.key.pem")]
    [InlineData("api/v1/packages/none")]
    [InlineData("api/v1/owners/none")]
    [InlineData("nothing/here")]
    public async Task UnknownAndHostilePathsAnswer404(string path)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.NotFound, "not_found", await registry.Client.GetAsync(path));
    }

    private static async Task<TcpClient> StartUploadAsync(RegistryFixture registry, string key, string client = "127.0.0.1", int uploads = 1)
    {
        var connection = new TcpClient();
        await connection.ConnectAsync(IPAddress.Loopback, registry.Address.Port);
        var body = "--b\r\nContent-Disposition: form-data; name=\"package\"; filename=\"a.vpkg\"\r\n\r\n" + new string('x', 8000);
        await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $"PUT /api/v2/package HTTP/1.1\r\nHost: localhost\r\nX-Vela-ApiKey: {key}\r\nX-Forwarded-For: {client}\r\nContent-Type: multipart/form-data; boundary=b\r\nContent-Length: 100000\r\n\r\n{body}"));
        await WaitUntilAsync(() => Directory.GetDirectories(registry.UploadsPath).Length == uploads);
        return connection;
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
