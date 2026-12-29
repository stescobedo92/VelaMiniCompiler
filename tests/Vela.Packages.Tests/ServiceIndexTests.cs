using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

/// <summary>One source URL, the service index, is enough for restore, search and trust, also below a sub-path and on static hosts.</summary>
public sealed class ServiceIndexTests : IDisposable
{
    private const string Base = "https://pages.example/project/registry/v3/";
    private const string Index = Base + "index.json";

    private readonly string _root = TestRegistry.CreateTempDirectory();
    private readonly TufTestKey _rootKey = TufTestKey.Create("root");
    private readonly TufTestKey _targetsKey = TufTestKey.Create("targets");
    private readonly Dictionary<string, TufTargetFile> _targets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);

    public void Dispose()
    {
        _rootKey.Dispose();
        _targetsKey.Dispose();
        TestRegistry.DeleteDirectory(_root);
    }

    [Fact]
    public async Task RestoresThroughTheIndexBelowASubPathWithoutQueryStrings()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex(("PackageBaseAddress/3.0.0", Base), ("TufRepository/1.0.0", Base + "tuf/"));
        Sign();
        var handler = new FakeRegistryHandler(_responses);
        using var client = CreateClient(handler);
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "^1.0.0", Index)).Version);
        Assert.All(handler.RequestedUris, static uri => Assert.StartsWith(Base, uri, StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedUris, static uri => uri.Contains('?', StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResourcesMayLiveOnAnotherHttpsHost()
    {
        const string Files = "https://files.example/vela";
        Publish("acme.math", "1.0.0", Files + "/");
        ServeIndex(("PackageBaseAddress/3.0.0", Files), ("TufRepository/1.0.0", Files + "/meta"));
        Sign(baseUrl: Files + "/meta/");
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
    }

    [Theory]
    [InlineData("http://pages.example/project/registry/v3/")]
    [InlineData("file:///C:/registry/")]
    [InlineData("https://user:secret@pages.example/")]
    public async Task ResourcesMayNotLeaveHttps(string address)
    {
        ServeIndex(("PackageBaseAddress/3.0.0", address));
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains("PackageBaseAddress", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"resources\":{}}")]
    public async Task MalformedIndexesAreReported(string content)
    {
        _responses[Index] = Encoding.UTF8.GetBytes(content);
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains("service index", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnsignedStaticFeedNeedsTheExplicitOptIn()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex(("PackageBaseAddress/3.0.0", Base));
        _responses[Base + "packages/acme.math/index.json"] = "{\"name\":\"acme.math\",\"versions\":[\"1.0.0\"]}"u8.ToArray();
        using (var strict = CreateClient(new FakeRegistryHandler(_responses)))
        {
            var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => strict.RestoreAsync("acme.math", "*", Index));
            Assert.Contains(VelaRestoreOptions.AllowUnsignedVariable, error.Message, StringComparison.Ordinal);
        }

        using var client = CreateClient(new FakeRegistryHandler(_responses), allowUnsignedHttp: true);
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
    }

    [Fact]
    public async Task UnlistedVersionsResolveOnlyByTheirExactVersion()
    {
        Publish("acme.math", "1.0.0");
        Publish("acme.math", "1.1.0", unlisted: true);
        Publish("acme.math", "2.0.0-rc.1");
        ServeIndex();
        Sign();
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "^1.0.0", Index)).Version);
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
        Assert.False((await client.RestoreAsync("acme.math", "*", Index)).IsUnlisted);

        // The second time it comes from the cache, and the registry still says that it is unlisted.
        foreach (var range in new[] { "1.1.0", "1.1.0 || 3.0.0" })
        {
            var unlisted = await client.RestoreAsync("acme.math", range, Index);
            Assert.Equal(("1.1.0", true), (unlisted.Version, unlisted.IsUnlisted));
        }

        Assert.Equal("2.0.0-rc.1", (await client.RestoreAsync("acme.math", ">=2.0.0-rc.0", Index)).Version);
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", ">1.0.0 <2.0.0", Index));
    }

    [Fact]
    public async Task NamesInAnotherCaseFindThePublishedPackage()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        Assert.Equal("acme.math", (await client.RestoreAsync("Acme.Math", "*", Index)).Name);
    }

    [Fact]
    public async Task ReusingMetadataDownloadsItOnce()
    {
        Publish("acme.a", "1.0.0");
        Publish("acme.b", "1.0.0");
        ServeIndex();
        Sign();
        var handler = new FakeRegistryHandler(_responses);
        var options = new VelaRestoreOptions
        {
            TrustStoreDirectory = Path.Combine(_root, "trust"),
            TrustOnFirstUse = true,
            ReuseVerifiedMetadata = true
        };
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options, handler);
        await client.RestoreAsync("acme.a", "*", Index);
        await client.RestoreAsync("acme.b", "*", Index);
        Assert.Single(handler.RequestedUris, static uri => uri.EndsWith("targets.json", StringComparison.Ordinal));
        Assert.Single(handler.RequestedUris, static uri => uri == Index);
    }

    [Fact]
    public async Task RestoresAtTheSameTimeVerifyTheRegistryOnce()
    {
        var names = Enumerable.Range(0, 12).Select(static number => $"acme.p{number}").ToArray();
        Array.ForEach(names, name => Publish(name, "1.0.0"));
        ServeIndex();
        Sign();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), static async (_, _, _) =>
        {
            await Task.Yield();
            return null;
        });
        using var client = CreateSharingClient(handler);

        var restored = await Task.WhenAll(names.Select(name => Task.Run(() => client.RestoreAsync(name, "*", Index))));

        Assert.Equal(names, restored.Select(static package => package.Name));
        Assert.All(restored, static package => Assert.True(File.Exists(Path.Combine(package.Path, "vela.toml"))));
        Assert.Equal(1, handler.RequestsOf(Index));
        Assert.Equal(1, handler.RequestsOf(Base + "tuf/targets.json"));
    }

    [Fact]
    public async Task RestoresAtTheSameTimeShareTheErrorAndTheNextOneAsksAgain()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var answer = new TaskCompletionSource<HttpResponseMessage?>();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), (uri, count, _) => uri == Index && count == 1 ? answer.Task : Task.FromResult<HttpResponseMessage?>(null));
        using var client = CreateSharingClient(handler);
        using var cancelled = new CancellationTokenSource();

        // Each call returns when it waits for the answer, so all of them wait for the same one.
        var restores = Enumerable.Range(0, 5).Select(_ => client.RestoreAsync("acme.math", "*", Index)).ToArray();
        var stopped = client.RestoreAsync("acme.math", "*", Index, cancelled.Token);
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
        answer.SetResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        foreach (var restore in restores)
        {
            Assert.Contains("HTTP 404", (await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => restore)).Message, StringComparison.Ordinal);
        }

        Assert.Equal(1, handler.RequestsOf(Index));
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, HttpRequestError.Unknown)]
    [InlineData(HttpStatusCode.InternalServerError, HttpRequestError.Unknown)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpRequestError.Unknown)]
    [InlineData(null, HttpRequestError.ConnectionError)]
    [InlineData(null, HttpRequestError.ResponseEnded)]
    public async Task AFailureThatPassesIsTriedAgain(HttpStatusCode? status, HttpRequestError error)
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), (_, count, _) => count <= 2 ? Fail(status, error) : Task.FromResult<HttpResponseMessage?>(null));
        using var client = CreateSharingClient(handler);

        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
        Assert.Equal(3, handler.RequestsOf(Index));
        Assert.Equal(3, handler.RequestsOf(Base + "packages/acme.math/1.0.0/package.vlpkg"));
    }

    [Fact]
    public async Task ARestoreKeepsTheCopyThatAnotherOneMadeMeanwhile()
    {
        const string Archive = Base + "packages/acme.math/1.0.0/package.vlpkg";
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var (held, answer) = (new TaskCompletionSource(), new TaskCompletionSource<HttpResponseMessage?>());
        using var slow = CreateSharingClient(new InterceptingHandler(new FakeRegistryHandler(_responses), (uri, _, _) =>
        {
            if (uri != Archive)
            {
                return Task.FromResult<HttpResponseMessage?>(null);
            }

            held.SetResult();
            return answer.Task;
        }));
        using var fast = CreateSharingClient(new FakeRegistryHandler(_responses));

        var second = slow.RestoreAsync("acme.math", "*", Index);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var first = await fast.RestoreAsync("acme.math", "*", Index);
        var manifest = new FileInfo(Path.Combine(first.Path, "vela.toml")) { LastWriteTimeUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        answer.SetResult(null);

        Assert.Equal(first.Path, (await second).Path);
        manifest.Refresh();
        Assert.Equal(2020, manifest.LastWriteTimeUtc.Year);
    }

    [Theory]
    [InlineData(Index, false)]
    [InlineData(Base + "tuf/targets.json", false)]
    [InlineData(Base + "packages/acme.math/1.0.0/package.vlpkg", false)]
    [InlineData(Base + "tuf/targets.json", true)]
    [InlineData(Base + "packages/acme.math/1.0.0/package.vlpkg", true)]
    public async Task AnAnswerThatBreaksInTheMiddleIsAskedForAgain(string document, bool isReset)
    {
        // A server that ends too early and a connection that somebody resets are different exceptions.
        var problem = isReset ? new IOException("Connection reset by peer.") : new HttpIOException(HttpRequestError.ResponseEnded);
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), (uri, count, _) => Task.FromResult(uri == document && count <= 2
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream(_responses[document].AsMemory(0, _responses[document].Length / 2), problem)) }
            : null));
        using var client = CreateSharingClient(handler);

        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
        Assert.Equal(3, handler.RequestsOf(document));
    }

    [Fact]
    public async Task ARegistryThatAsksForAShortWaitGetsIt()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var waiting = new Stopwatch();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), (uri, count, _) =>
        {
            if (uri != Index || count > 1)
            {
                waiting.Stop();
                return Task.FromResult<HttpResponseMessage?>(null);
            }

            waiting.Start();
            return Fail(HttpStatusCode.ServiceUnavailable, HttpRequestError.Unknown, retryAfter: 1);
        });
        using var client = CreateSharingClient(handler);

        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
        Assert.InRange(waiting.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task EveryRequestAcceptsHttp2()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var handler = new FakeRegistryHandler(_responses);
        using var client = CreateSharingClient(handler);

        await client.RestoreAsync("acme.math", "*", Index);

        Assert.All(handler.RequestedVersions, static version => Assert.Equal(HttpVersion.Version20, version));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpRequestError.Unknown, 0, 3)]
    [InlineData(null, HttpRequestError.ConnectionError, 0, 3)]
    [InlineData(HttpStatusCode.TooManyRequests, HttpRequestError.Unknown, 60, 1)]
    [InlineData(HttpStatusCode.NotFound, HttpRequestError.Unknown, 0, 1)]
    [InlineData(HttpStatusCode.Unauthorized, HttpRequestError.Unknown, 0, 1)]
    [InlineData(null, HttpRequestError.SecureConnectionError, 0, 1)]
    [InlineData(null, HttpRequestError.NameResolutionError, 0, 1)]
    public async Task AFailureThatStaysIsReported(HttpStatusCode? status, HttpRequestError error, int retryAfter, int requests)
    {
        ServeIndex();
        var handler = new InterceptingHandler(new FakeRegistryHandler(_responses), (_, _, _) => Fail(status, error, retryAfter));
        using var client = CreateSharingClient(handler);

        var failure = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));

        Assert.Contains(status is { } code ? $"HTTP {(int)code}" : error.ToString(), failure.Message, StringComparison.Ordinal);
        Assert.Equal(requests, handler.RequestsOf(Index));
    }

    [Fact]
    public async Task SearchUsesTheEndpointOrFiltersTheDocument()
    {
        ServeIndex(("SearchQueryService/3.0.0", "https://pages.example/find"));
        _responses["https://pages.example/find?q=ma%20th&skip=0&take=20"] =
            "{\"total\":1,\"results\":[{\"name\":\"acme.math\",\"version\":\"1.0.0\",\"kind\":\"SourceLibrary\",\"versions\":[\"1.0.0\"]}]}"u8.ToArray();
        using (var dynamic = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses)))
        {
            Assert.Equal("acme.math", Assert.Single((await dynamic.SearchAsync(Index, "ma th")).Results).Name);
        }

        ServeIndex(("SearchDocument/1.0.0", Base + "search.json"));
        _responses[Base + "search.json"] =
            """
            {"total":3,"results":[
              {"name":"acme.math","version":"1.0.0","kind":"SourceLibrary","versions":["1.0.0"]},
              {"name":"math","version":"1.0.0","kind":"SourceLibrary","versions":["1.0.0"]},
              {"name":"other","version":"1.0.0","kind":"SourceLibrary","versions":["1.0.0"]}]}
            """u8.ToArray();
        var handler = new FakeRegistryHandler(_responses);
        using var fixedFiles = new VelaRegistrySearchClient(handler);
        var page = await fixedFiles.SearchAsync(Index, "MATH");
        Assert.Equal(2, page.Total);
        Assert.Equal(["math", "acme.math"], page.Results.Select(static result => result.Name));
        Assert.Equal(["acme.math"], (await fixedFiles.SearchAsync(Index, "math", skip: 1, take: 1)).Results.Select(static result => result.Name));
        Assert.DoesNotContain(handler.RequestedUris, static uri => uri.Contains('?', StringComparison.Ordinal));

        ServeIndex();
        using var none = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => none.SearchAsync(Index, "math"));
        Assert.Contains("does not support search", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"results":[{"name":"acme\ud800"}]}""")]
    [InlineData("""{"results":[{"na\udc00me":"acme.math"}]}""")]
    [InlineData("""{"results":[{"name":5}]}""")]
    [InlineData("""{"results":["acme.math"]}""")]
    public async Task SearchExplainsAnAnswerThatItCannotRead(string answer)
    {
        ServeIndex(("SearchDocument/1.0.0", Base + "search.json"));
        _responses[Base + "search.json"] = Encoding.UTF8.GetBytes(answer);
        using var client = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.SearchAsync(Index, "math"));
        Assert.Contains("search.json", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"resources":[{"@type":"Package\ud800","@id":"https://pages.example/"}]}""")]
    [InlineData("""{"resources":[{"@type":"PackageBaseAddress/3.0.0","@id":"https://pages.example/\udfff"}]}""")]
    public async Task AnIndexWithHalfOfACharacterIsInvalid(string index)
    {
        _responses[Index] = Encoding.UTF8.GetBytes(index);
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains("is not valid JSON", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("root.json", """{"signed":{"_type":"root\ud800"},"signatures":[]}""")]
    [InlineData("root.json", "")]
    [InlineData("targets.json", """{"signed":{"_type":"targets"},"signatures":[{"keyid":"\ud800"}]}""")]
    [InlineData("targets.json", " ")]
    public async Task MetadataThatNobodyCanReadNamesTheRegistry(string file, string content)
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        _responses[Base + "tuf/" + file] = Encoding.UTF8.GetBytes(content);
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.StartsWith($"Registry '{Base}' cannot be trusted: TUF metadata is not valid JSON", error.Message, StringComparison.Ordinal);
        if (file == "root.json")
        {
            error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(Index, null));
            Assert.StartsWith($"Registry '{Base}' cannot be trusted", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("\"\"")]
    public async Task TheCharacterSetThatARegistryDeclaresDoesNotMatter(string charset)
    {
        Publish("acme.math", "1.0.0");
        ServeIndex(("SearchDocument/1.0.0", Base + "search.json"));
        Sign();
        _responses[Base + "search.json"] = """{"results":[{"name":"acme.math","version":"1.0.0","kind":"SourceLibrary"}]}"""u8.ToArray();
        HttpContent Declare(byte[] body)
        {
            var content = new ByteArrayContent(body);
            content.Headers.TryAddWithoutValidation("Content-Type", $"application/json; charset={charset}");
            return content;
        }

        using var client = CreateClient(new FakeRegistryHandler(_responses, Declare));
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
        using var search = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses, Declare));
        Assert.Single((await search.SearchAsync(Index, "math")).Results);
    }

    [Theory]
    [InlineData(Index, "gzip")]
    [InlineData(Base, "gzip")]
    [InlineData(Index, "br")]
    [InlineData(Base, "br")]
    public async Task ABodyThatCannotBeDecompressedNamesItsAddress(string source, string encoding)
    {
        _responses[Index] = _responses[Base + "tuf/root.json"] = _responses[Base + "search?q=math&skip=0&take=20"] = "not compressed"u8.ToArray();
        using var client = CreateClient(new FakeRegistryHandler(_responses, body => Decompress(body, encoding)));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(source, null));
        Assert.Contains(source, error.Message, StringComparison.Ordinal);
        using var search = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses, body => Decompress(body, encoding)));
        error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => search.SearchAsync(source, "math"));
        Assert.Contains(source, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task AnArchiveThatCannotBeDecompressedNamesItsAddress(string encoding)
    {
        const string Archive = Base + "packages/acme.math/1.0.0/package.vlpkg";
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var broken = _responses[Archive] = "not compressed"u8.ToArray();
        using var client = CreateClient(new FakeRegistryHandler(_responses, body => body == broken ? Decompress(body, encoding) : new ByteArrayContent(body)));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains(Archive, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("file:///tmp/a%00b", "has a null character")]
    [InlineData("https://xn--é.example/", "has an invalid host name")]
    [InlineData("ftp://pages.example/", "is not supported")]
    [InlineData("feed", "is not a valid absolute URI")]
    public async Task AnAddressThatCannotBeARegistryIsExplained(string source, string reason)
    {
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        using var search = new VelaRegistrySearchClient(new FakeRegistryHandler(_responses));
        foreach (var use in new Func<Task>[]
        {
            () => client.RestoreAsync("acme.math", "*", source),
            () => client.TrustAsync(source, null),
            () => search.SearchAsync(source, "math")
        })
        {
            var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(use);
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnEmptySourceIsExplained() =>
        Assert.Contains("is empty", Assert.Throws<VelaRegistryRestoreException>(() => VelaRegistrySource.Normalize(" ")).Message, StringComparison.Ordinal);

    [Fact]
    public async Task AVersionListWithHalfOfACharacterIsMalformed()
    {
        ServeIndex();
        _responses[Base + "packages/acme.math/index.json"] = """{"versions":["1.0.0\ud800"]}"""u8.ToArray();
        using var client = CreateClient(new FakeRegistryHandler(_responses), allowUnsignedHttp: true);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains("is malformed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrustPinsOnlyTheExpectedRoot()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        Sign();
        var options = new VelaRestoreOptions { TrustStoreDirectory = Path.Combine(_root, "trust") };
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options, new FakeRegistryHandler(_responses));
        var refusal = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
        Assert.Contains("vela package trust", refusal.Message, StringComparison.Ordinal);

        var served = await client.TrustAsync(Index, null);
        Assert.Null(served.PreviousFingerprint);
        Assert.False(File.Exists(served.RecordPath));
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(Index, new string('0', 64)));
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(Index, "short"));
        Assert.False(File.Exists(served.RecordPath));

        // Fingerprints are often shown in upper case or in pairs.
        var spelled = string.Join(':', served.Fingerprint.ToUpperInvariant().Chunk(2).Select(static pair => new string(pair)));
        Assert.Equal(served.Fingerprint, (await client.TrustAsync(Index, spelled)).Fingerprint);
        Assert.Equal(served.Fingerprint, (await client.TrustAsync(Base, served.Fingerprint)).PreviousFingerprint);
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);
    }

    [Fact]
    public async Task TrustFollowsRotationsAndRefusesAnotherRegistry()
    {
        Publish("acme.math", "1.0.0");
        ServeIndex();
        var first = Sign();
        var second = TufTestSigner.SignRoot(2, [_rootKey], [_targetsKey], [_rootKey]);
        _responses[Base + "tuf/1.root.json"] = Encoding.UTF8.GetBytes(first);
        _responses[Base + "tuf/2.root.json"] = Encoding.UTF8.GetBytes(second);
        _responses[Base + "tuf/root.json"] = Encoding.UTF8.GetBytes(second);
        var (old, current) = (TufVerifier.LoadTrustedRoot(first).Fingerprint, TufVerifier.LoadTrustedRoot(second).Fingerprint);
        var options = new VelaRestoreOptions { TrustStoreDirectory = Path.Combine(_root, "trust") };
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options, new FakeRegistryHandler(_responses));

        // A fingerprint printed before the yearly renewal still leads to the current root.
        var trusted = await client.TrustAsync(Index, old);
        Assert.Equal(current, trusted.Fingerprint);
        Assert.Equal(current, (await client.TrustAsync(Index, current)).PreviousFingerprint);
        Assert.Equal("1.0.0", (await client.RestoreAsync("acme.math", "*", Index)).Version);

        using var attacker = TufTestKey.Create("attacker");
        var replaced = TufTestSigner.SignRoot(3, [attacker], [attacker], [attacker]);
        _responses[Base + "tuf/root.json"] = Encoding.UTF8.GetBytes(replaced);
        _responses[Base + "tuf/3.root.json"] = Encoding.UTF8.GetBytes(replaced);
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(Index, TufVerifier.LoadTrustedRoot(replaced).Fingerprint));
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync("acme.math", "*", Index));
    }

    [Fact]
    public async Task UnsignedRegistriesCannotBeTrusted()
    {
        ServeIndex();
        using var client = CreateClient(new FakeRegistryHandler(_responses));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.TrustAsync(Index, null));
        Assert.Contains("not signed", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://registry.example/v3/index.json", "https://registry.example/v3/index.json")]
    [InlineData("  https://registry.example/v3/  ", "https://registry.example/v3/")]
    public void SourcesAreKeptAsWritten(string text, string expected) => Assert.Equal(expected, VelaRegistrySource.Normalize(text));

    [Fact]
    public void DirectoriesBecomeFileUrlsAndOtherTextIsRefused()
    {
        Assert.Equal(new Uri(_root).AbsoluteUri, VelaRegistrySource.Normalize(_root));
        Assert.Throws<VelaRegistryRestoreException>(() => VelaRegistrySource.Normalize("ftp://registry.example/"));
        Assert.Throws<VelaRegistryRestoreException>(() => VelaRegistrySource.Normalize("packages.example"));
    }

    // What the handler of the real client does with an answer that declares an encoding.
    private static StreamContent Decompress(byte[] body, string encoding)
    {
        var stream = new MemoryStream(body);
        return new StreamContent(encoding == "br" ? new BrotliStream(stream, CompressionMode.Decompress) : new GZipStream(stream, CompressionMode.Decompress));
    }

    /// <summary>Gives some bytes and then fails, like a connection that ends in the middle of an answer.</summary>
    private sealed class BrokenStream(ReadOnlyMemory<byte> start, Exception problem) : MemoryStream(start.ToArray())
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            await base.ReadAsync(buffer, cancellationToken) is > 0 and var read ? read : throw problem;

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) => Task.FromException(problem);
    }

    private VelaRestoreClient CreateClient(FakeRegistryHandler handler, bool allowUnsignedHttp = false) =>
        new(new VelaPackageCache(Path.Combine(_root, "cache")), TestRegistry.Options(_root, allowUnsignedHttp), handler);

    private VelaRestoreClient CreateSharingClient(HttpMessageHandler handler) =>
        new(new VelaPackageCache(Path.Combine(_root, "cache")), TestRegistry.Options(_root) with { ReuseVerifiedMetadata = true }, handler) { RetryDelay = TimeSpan.Zero };

    private static Task<HttpResponseMessage?> Fail(HttpStatusCode? status, HttpRequestError error, int retryAfter = 0)
    {
        if (status is not { } code)
        {
            return Task.FromException<HttpResponseMessage?>(new HttpRequestException(error, error.ToString()));
        }

        var response = new HttpResponseMessage(code);
        response.Headers.RetryAfter = retryAfter == 0 ? null : new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter));
        return Task.FromResult<HttpResponseMessage?>(response);
    }

    private void Publish(string name, string version, string baseUrl = Base, bool unlisted = false)
    {
        var archive = TestRegistry.PackPackage(_root, name, version);
        _responses[$"{baseUrl}packages/{name}/{version}/package.vlpkg"] = File.ReadAllBytes(archive);
        _targets[TufVerifier.BuildArchiveTargetPath(name, version)] = TestRegistry.TargetFor(archive) with { Custom = JsonSerializer.SerializeToElement(new { unlisted }) };
    }

    private void ServeIndex(params (string Type, string Id)[] resources) => _responses[Index] = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = "3.0.0",
        resources = resources.Select(static resource => new Dictionary<string, string> { ["@id"] = resource.Id, ["@type"] = resource.Type })
    });

    private string Sign(string baseUrl = Base + "tuf/")
    {
        var root = TufTestSigner.SignRoot(1, [_rootKey], [_targetsKey], [_rootKey]);
        _responses[baseUrl + "root.json"] = Encoding.UTF8.GetBytes(root);
        _responses[baseUrl + "targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(1, _targets, [_targetsKey]));
        return root;
    }
}
