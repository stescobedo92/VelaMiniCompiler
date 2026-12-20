using System.Text;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class RegistrySearchTests
{
    [Fact]
    public async Task FileRegistrySearchRanksPagesAndListsVersions()
    {
        var root = TestRegistry.CreateTempDirectory();
        try
        {
            var registry = Path.Combine(root, "registry");
            TestRegistry.Publish(registry, "acme.http", "1.0.0", TestRegistry.PackPackage(root, "acme.http", "1.0.0"));
            TestRegistry.Publish(registry, "acme.http", "1.2.0", TestRegistry.PackPackage(root, "acme.http", "1.2.0"));
            TestRegistry.Publish(registry, "acme.httpx", "0.9.0", TestRegistry.PackPackage(root, "acme.httpx", "0.9.0"));
            TestRegistry.Publish(registry, "zeta.math", "2.0.0", TestRegistry.PackPackage(root, "zeta.math", "2.0.0"));

            using var client = new VelaRegistrySearchClient();
            var page = await client.SearchAsync(new Uri(registry).AbsoluteUri, "acme.http", skip: 0, take: 1);

            Assert.Equal(2, page.Total);
            var result = Assert.Single(page.Results);
            Assert.Equal("acme.http", result.Name);
            Assert.Equal("1.2.0", result.Version);
            Assert.Equal("SourceLibrary", result.Kind);
            Assert.Equal(["1.2.0", "1.0.0"], result.Versions);
        }
        finally
        {
            TestRegistry.DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task HttpRegistrySearchParsesEndpointPage()
    {
        const string url = "https://registry.example/search?q=math&skip=0&take=20";
        var handler = new FakeRegistryHandler(new Dictionary<string, byte[]>
        {
            [url] = Encoding.UTF8.GetBytes("{\"total\":1,\"results\":[{\"name\":\"acme.math\",\"version\":\"2.0.0\",\"kind\":\"SourceLibrary\",\"versions\":[\"2.0.0\",\"1.0.0\"]}]}")
        });
        using var client = new VelaRegistrySearchClient(handler);

        var page = await client.SearchAsync("https://registry.example", "math");

        Assert.Equal([url], handler.RequestedUris);
        Assert.Equal(1, page.Total);
        Assert.Equal("acme.math", Assert.Single(page.Results).Name);
    }

    [Fact]
    public void CacheFindExtractedPicksNewestSatisfyingVersion()
    {
        var root = TestRegistry.CreateTempDirectory();
        try
        {
            foreach (var version in new[] { "1.0.0", "1.4.0", "2.0.0" })
            {
                var directory = Path.Combine(root, "packages", "acme.math", version);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "vela.toml"), $"[package]\nname = \"acme.math\"\nversion = \"{version}\"\nkind = \"source-library\"\n");
            }

            var cache = new VelaPackageCache(root);

            Assert.Equal(["2.0.0", "1.4.0", "1.0.0"], cache.GetCachedVersions("acme.math"));
            Assert.EndsWith(Path.Combine("1.4.0"), cache.FindExtracted("acme.math", "^1.0.0"), StringComparison.Ordinal);
            Assert.Null(cache.FindExtracted("acme.math", "^3.0.0"));

            // A copy recorded as restored unsigned from an HTTP source is accepted only with the explicit opt-in.
            File.WriteAllText(
                Path.Combine(root, "packages", "acme.math", "1.4.0", ".vela-verified"),
                "unsigned:https://registry.example/");
            var registry = new Uri("https://registry.example");
            var previous = Environment.GetEnvironmentVariable("VELA_ALLOW_UNSIGNED");
            try
            {
                Environment.SetEnvironmentVariable("VELA_ALLOW_UNSIGNED", null);
                Assert.Null(cache.FindExtracted("acme.math", "^1.0.0", registry));
                Environment.SetEnvironmentVariable("VELA_ALLOW_UNSIGNED", "1");
                Assert.EndsWith(Path.Combine("1.4.0"), cache.FindExtracted("acme.math", "^1.0.0", registry), StringComparison.Ordinal);
            }
            finally
            {
                Environment.SetEnvironmentVariable("VELA_ALLOW_UNSIGNED", previous);
            }
        }
        finally
        {
            TestRegistry.DeleteDirectory(root);
        }
    }
}
