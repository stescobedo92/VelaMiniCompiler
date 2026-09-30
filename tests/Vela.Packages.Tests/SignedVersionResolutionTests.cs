using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

/// <summary>For signed HTTP registries the signed targets choose the version; the unsigned index.json never does.</summary>
public sealed class SignedVersionResolutionTests : IDisposable
{
    private const string PackageName = "acme.demo";
    private const string HttpBase = "https://registry.example/vela/";
    private const string IndexUrl = $"{HttpBase}packages/{PackageName}/index.json";

    private readonly string _root = TestRegistry.CreateTempDirectory();
    private readonly TufTestKey _key = TufTestKey.Create("key-a");
    private readonly Dictionary<string, TufTargetFile> _targets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);

    public void Dispose()
    {
        _key.Dispose();
        TestRegistry.DeleteDirectory(_root);
    }

    [Fact]
    public async Task SignedRegistry_PicksTheHighestSatisfyingSignedVersion_WithoutReadingTheIndex()
    {
        Serve("1.0.0", signed: true);
        Serve("1.2.0", signed: true);
        Serve("2.0.0", signed: true);

        // Signed paths that are not archives of acme.demo, or not canonical versions, are never candidates.
        var decoy = new TufTargetFile(4, new TufTargetHashes(new string('a', 64)));
        _targets[$"{PackageName}.extra/1.9.0/package.vlpkg"] = decoy;
        _targets[$"{PackageName}/1.9.0-beta/package.vlpkg"] = decoy;
        _targets[$"{PackageName}/1.8.0/nested/package.vlpkg"] = decoy;
        _targets[$"{PackageName}/1.7.0/package.zip"] = decoy;

        // A hostile index hides 1.2.0 to steer the restore to the older 1.0.0.
        ServeIndex("1.0.0");
        SignMetadata();

        var handler = new FakeRegistryHandler(_responses);
        using var client = CreateClient(handler);
        var restored = await client.RestoreAsync(PackageName, "^1.0.0", HttpBase);

        Assert.Equal("1.2.0", restored.Version);
        Assert.DoesNotContain(IndexUrl, handler.RequestedUris);
        Assert.Single(handler.RequestedUris, uri => uri.EndsWith("package.vlpkg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SignedRegistry_RejectsAVersionThatOnlyTheIndexAdvertises()
    {
        Serve("1.0.0", signed: true);
        Serve("9.9.9", signed: false);
        ServeIndex("1.0.0", "9.9.9");
        SignMetadata();

        var handler = new FakeRegistryHandler(_responses);
        using var client = CreateClient(handler);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(PackageName, "9.9.9", HttpBase));
        Assert.Contains("signed TUF targets metadata", error.Message, StringComparison.Ordinal);

        Assert.Equal("1.0.0", (await client.RestoreAsync(PackageName, ">=1.0.0", HttpBase)).Version);
        Assert.DoesNotContain(handler.RequestedUris, uri => uri.Contains("/9.9.9/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnsignedRegistry_WhenAllowed_StillResolvesFromTheIndex()
    {
        Serve("1.0.0", signed: false);
        Serve("1.1.0", signed: false);
        ServeIndex("1.0.0", "1.1.0");

        var handler = new FakeRegistryHandler(_responses);
        using var client = CreateClient(handler, allowUnsignedHttp: true);

        Assert.Equal("1.1.0", (await client.RestoreAsync(PackageName, ">=1.0.0", HttpBase)).Version);
        Assert.Contains(IndexUrl, handler.RequestedUris);
    }

    private VelaRestoreClient CreateClient(FakeRegistryHandler handler, bool allowUnsignedHttp = false) =>
        new(new VelaPackageCache(Path.Combine(_root, "cache")), TestRegistry.Options(_root, allowUnsignedHttp), handler);

    private void Serve(string version, bool signed)
    {
        var archive = TestRegistry.PackPackage(_root, PackageName, version);
        _responses[$"{HttpBase}packages/{PackageName}/{version}/package.vlpkg"] = File.ReadAllBytes(archive);
        if (signed)
        {
            _targets[TufVerifier.BuildArchiveTargetPath(PackageName, version)] = TestRegistry.TargetFor(archive);
        }
    }

    private void ServeIndex(params string[] versions) =>
        _responses[IndexUrl] = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string[]> { ["versions"] = versions });

    private void SignMetadata()
    {
        _responses[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignRoot(1, [_key], [_key], [_key]));
        _responses[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(1, _targets, [_key]));
    }
}
