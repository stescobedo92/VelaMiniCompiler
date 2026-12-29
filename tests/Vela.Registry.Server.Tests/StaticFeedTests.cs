using System.Text.Json;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class StaticFeedTests : IDisposable
{
    private const string PublicUrl = "https://pages.example/project/v3";
    private readonly string _root = Directory.CreateTempSubdirectory("vela-static-").FullName;

    private string Packages => Path.Combine(_root, "packages");

    private string Feed => Path.Combine(_root, "feed");

    [Fact]
    public async Task ExportReplacesAPreviousFeedAndKeepsItWhenAnArchiveIsInvalid()
    {
        Add("a.vpkg", TestArchive.Create("acme.a"));
        Assert.Contains("UNSIGNED", await ExportAsync(0), StringComparison.Ordinal);
        Add("b.vpkg", TestArchive.Create("acme.b", dependencies: "acme.a = \"^1.0.0\""));
        await ExportAsync(0);

        Assert.Equal(["acme.a", "acme.b"], Read("search.json").GetProperty("results").EnumerateArray().Select(static item => item.GetProperty("name").GetString()));
        Assert.Equal("^1.0.0", Read("packages/acme.b/1.0.0/manifest.json").GetProperty("dependencies").GetProperty("acme.a").GetString());
        Assert.Equal(
            ["PackageBaseAddress/3.0.0", "SearchDocument/1.0.0"],
            Read("index.json").GetProperty("resources").EnumerateArray().Select(static item => item.GetProperty("@type").GetString()));
        Assert.All(Read("index.json").GetProperty("resources").EnumerateArray(), static item => Assert.StartsWith(PublicUrl + "/", item.GetProperty("@id").GetString(), StringComparison.Ordinal));

        Add("copy.vpkg", TestArchive.Create("acme.a"));
        Assert.Contains("twice", await ExportAsync(1), StringComparison.Ordinal);
        Add("copy.vpkg", [1, 2, 3]);
        Assert.Contains("copy.vpkg", await ExportAsync(1), StringComparison.Ordinal);
        Assert.Equal(2, Read("search.json").GetProperty("total").GetInt32());
        Assert.Equal([Feed, Packages], Directory.GetFileSystemEntries(_root).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExportKeepsThePublishedRoots()
    {
        Add("a.vpkg", TestArchive.Create("acme.a"));
        var (trust, clock) = (Path.Combine(_root, "trust"), new TestClock());
        var (keys, published) = (Path.Combine(trust, "keys"), Path.Combine(Feed, "tuf", "2.root.json"));
        RegistryTrustCommands.Initialize(trust, clock, TextWriter.Null);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, clock, TextWriter.Null);
        Export();
        var second = await File.ReadAllBytesAsync(published);

        File.Delete(Path.Combine(keys, "2.root.json"));
        Export();
        Assert.Equal(second, await File.ReadAllBytesAsync(published));

        clock.Advance(TimeSpan.FromDays(1));
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, clock, TextWriter.Null);
        Assert.Contains("The 2.root.json of", Assert.Throws<InvalidOperationException>(Export).Message, StringComparison.Ordinal);
        Assert.Equal(second, await File.ReadAllBytesAsync(published));

        void Export() => StaticFeedExporter.Export(Packages, Feed, PublicUrl, keys, TimeSpan.FromDays(30), clock, TextWriter.Null);
    }

    [Fact]
    public async Task ExportNeverReplacesADirectoryItDidNotWrite()
    {
        Add("a.vpkg", TestArchive.Create("acme.a"));
        Directory.CreateDirectory(Feed);
        await File.WriteAllTextAsync(Path.Combine(Feed, "thesis.txt"), "important");
        await ExportAsync(1);
        Assert.Equal("important", await File.ReadAllTextAsync(Path.Combine(Feed, "thesis.txt")));
        Assert.Single(Directory.GetFileSystemEntries(Feed));
    }

    [Fact]
    public async Task ClientsNeedAnAddressTheyCanTrust()
    {
        Add("a.vpkg", TestArchive.Create("acme.a"));
        Assert.Contains("https", await ExportAsync(1, "http://pages.example/v3"), StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Feed));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Add(string name, byte[] archive)
    {
        Directory.CreateDirectory(Packages);
        File.WriteAllBytes(Path.Combine(Packages, name), archive);
    }

    private JsonElement Read(string path) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(Feed, path)));

    private async Task<string> ExportAsync(int exitCode, string publicUrl = PublicUrl)
    {
        var output = new StringWriter();
        var actual = await RegistryCommands.RunAsync(
            ["export-static", "--packages", Packages, "--out", Feed, "--public-url", publicUrl], TextReader.Null, output, output);
        Assert.True(actual == exitCode, output.ToString());
        return output.ToString();
    }
}
