using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class CatalogTests
{
    [Fact]
    public async Task SearchCoversTextFiltersAndSorting()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var bea = await registry.SignUpAsync("bea");
        var (anaKey, beaKey) = (await ana.CreateKeyAsync(), await bea.CreateKeyAsync());
        await registry.PublishAsync(anaKey, "acme.http", "1.0.0", "summary = \"Sends requests\"\ntags = \"web, client\"\nauthors = \"Ana Ruiz\"");
        await registry.PublishAsync(anaKey, "acme.json", "1.0.0", "title = \"JSON for http services\"\ntargets = \"linux\"");
        await registry.PublishAsync(beaKey, "http", "1.0.0", "description = \"The short one\"");
        await registry.PublishAsync(beaKey, "preview.http", "1.0.0-beta.1");

        Assert.Equal(["http", "acme.http", "acme.json"], await SearchAsync(registry, "q=http"));
        Assert.Equal(["acme.http"], await SearchAsync(registry, "q=requests"));
        Assert.Equal(["acme.http"], await SearchAsync(registry, "q=REQ%20cli"));
        Assert.Equal(["acme.http"], await SearchAsync(registry, "q=tag:Web"));
        Assert.Equal(["acme.http"], await SearchAsync(registry, "q=author:%22ana%20ruiz%22"));
        Assert.Equal(["acme.http", "acme.json"], (await SearchAsync(registry, "q=owner:ana")).Order(StringComparer.Ordinal));
        Assert.Equal(["acme.http"], await SearchAsync(registry, "q=owner:ana%20id:htt"));
        Assert.Equal(["acme.json"], await SearchAsync(registry, "q=jso"));
        Assert.Equal(["acme.json"], await SearchAsync(registry, "q=cme.js"));
        Assert.Contains("preview.http", await SearchAsync(registry, "q=http&prerelease=true"));
        Assert.Equal(["acme.http", "http"], (await SearchAsync(registry, "target=windows")).Order(StringComparer.Ordinal));
        Assert.Equal(3, (await SearchAsync(registry, "target=linux")).Length);
        Assert.Empty(await SearchAsync(registry, "kind=application"));
        Assert.Equal(["http", "acme.json", "acme.http"], await SearchAsync(registry, "sort=created"));
        var page = await registry.GetJsonAsync("api/v1/packages?sort=created&skip=1&take=1");
        Assert.Equal(3, page.GetProperty("total").GetInt64());
        Assert.Equal("acme.json", Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await registry.Client.GetAsync("api/v1/packages?sort=random"));
        await RegistryFixture.AssertProblemAsync(HttpStatusCode.BadRequest, "invalid_request", await registry.Client.GetAsync("api/v1/packages?take=many"));

        Assert.Equal(["acme.http", "acme.json"], (await registry.GetJsonAsync("api/v1/packages/autocomplete?q=acm")).EnumerateArray().Select(static item => item.GetString()));
        Assert.Equal(["acme.json"], (await registry.GetJsonAsync("api/v1/packages/autocomplete?q=js")).EnumerateArray().Select(static item => item.GetString()));
        Assert.Equal(["http", "acme.http"], (await registry.GetJsonAsync("api/v1/packages/autocomplete?q=http")).EnumerateArray().Select(static item => item.GetString()));
    }

    [Theory]
    [InlineData("%22")]
    [InlineData("a%22%20OR%20%22b")]
    [InlineData("NEAR(a%20b)")]
    [InlineData("name:%20*")]
    [InlineData("tag:%27%3B%20DROP%20TABLE%20packages%3B--")]
    [InlineData("id:%25")]
    [InlineData("author:%22%22%22")]
    [InlineData("%00")]
    [InlineData("%F0%9F%9A%80%20-%20*")]
    public async Task HostileQueriesAreOnlyText(string query)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        await registry.GetJsonAsync("api/v1/packages?q=" + query);
        await registry.GetJsonAsync("api/v1/packages/autocomplete?q=" + query);
        await registry.GetJsonAsync("v3/search?q=" + query);
        await registry.GetJsonAsync("api/v1/packages/acme.demo");
    }

    [Fact]
    public async Task DetailOrdersVersionsAndPrefersTheLatestStable()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        foreach (var version in new[] { "1.0.0", "1.10.0", "1.9.0", "2.0.0-rc.1", "2.0.0-beta.2" })
        {
            await registry.PublishAsync(key, "acme.demo", version);
        }

        var detail = await registry.GetJsonAsync("api/v1/packages/acme.demo");
        Assert.Equal("1.10.0", detail.GetProperty("version").GetString());
        Assert.Equal("1.10.0", detail.GetProperty("latest").GetProperty("version").GetString());
        Assert.Equal(["2.0.0-rc.1", "2.0.0-beta.2", "1.10.0", "1.9.0", "1.0.0"], Versions(detail));
        Assert.Equal(["1.0.0", "1.9.0", "1.10.0", "2.0.0-beta.2", "2.0.0-rc.1"],
            (await registry.GetJsonAsync("v3/packages/acme.demo/index.json")).GetProperty("versions").EnumerateArray().Select(static item => item.GetString()));
        var preview = await registry.GetJsonAsync("api/v1/packages?prerelease=true");
        Assert.Equal("2.0.0-rc.1", preview.GetProperty("items")[0].GetProperty("version").GetString());
        var restore = (await registry.GetJsonAsync("v3/search?q=acme")).GetProperty("results")[0];
        Assert.Equal("1.10.0", restore.GetProperty("version").GetString());
        Assert.Equal("SourceLibrary", restore.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task DependenciesAndDependentsAreLinked()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.core");
        await registry.PublishAsync(key, "acme.demo", dependencies: $"acme.core = {{ version = \"^1.0.0\", source = \"{registry.Address}v3/index.json\" }}");
        var dependency = Assert.Single((await registry.GetJsonAsync("api/v1/packages/acme.demo/1.0.0")).GetProperty("dependencies").EnumerateArray());
        Assert.Equal("^1.0.0", dependency.GetProperty("range").GetString());
        var dependents = await registry.GetJsonAsync("api/v1/packages/acme.core/dependents");
        Assert.Equal("acme.demo", Assert.Single(dependents.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var manifest = await registry.GetJsonAsync("v3/packages/acme.demo/1.0.0/manifest.json");
        Assert.Equal("^1.0.0", manifest.GetProperty("dependencies").GetProperty("acme.core").GetString());
    }

    [Fact]
    public async Task DownloadsAreCountedOnceAndSurviveARestart()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
        const string Path = "v3/packages/acme.demo/1.0.0/package.vlpkg";
        await registry.Client.GetByteArrayAsync(Path);
        using var download = await registry.Client.GetAsync("api/v1/packages/acme.demo/1.0.0/download");
        using var head = await registry.Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, Path));
        Assert.Equal(download.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, Path);
        conditional.Headers.IfNoneMatch.Add(download.Headers.ETag!);
        using var unchanged = await registry.Client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var ranged = new HttpRequestMessage(HttpMethod.Get, Path);
        ranged.Headers.Range = new RangeHeaderValue(0, 9);
        using var part = await registry.Client.SendAsync(ranged);
        Assert.Equal(10, part.Content.Headers.ContentLength);

        await registry.Services.GetRequiredService<DownloadCounter>().FlushAsync();
        Assert.Equal(2, (await registry.GetJsonAsync("api/v1/packages/acme.demo")).GetProperty("totalDownloads").GetInt64());
        await registry.Client.GetByteArrayAsync(Path);
        await registry.RestartAsync();
        Assert.Equal(3, (await registry.GetJsonAsync("api/v1/packages/acme.demo")).GetProperty("totalDownloads").GetInt64());
        var history = await registry.GetJsonAsync("api/v1/packages/acme.demo/downloads?days=7");
        Assert.Equal(3, history.GetProperty("daily").EnumerateArray().Sum(static day => day.GetProperty("downloads").GetInt64()));
        Assert.Equal("1.0.0", Assert.Single(history.GetProperty("versions").EnumerateArray()).GetProperty("version").GetString());
        var stats = await registry.GetJsonAsync("api/v1/stats");
        Assert.Equal((1, 1, 1, 3, 3), (
            stats.GetProperty("packages").GetInt32(), stats.GetProperty("versions").GetInt32(), stats.GetProperty("owners").GetInt32(),
            stats.GetProperty("downloads").GetInt32(), stats.GetProperty("downloadsLast24Hours").GetInt32()));
    }

    private static async Task<string[]> SearchAsync(RegistryFixture registry, string query) =>
        (await registry.GetJsonAsync("api/v1/packages?" + query)).GetProperty("items").EnumerateArray().Select(static item => item.GetProperty("id").GetString()!).ToArray();

    private static IEnumerable<string?> Versions(JsonElement detail) =>
        detail.GetProperty("versions").EnumerateArray().Select(static version => version.GetProperty("version").GetString());
}
