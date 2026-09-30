using System.Text;
using System.Text.Json;
using Vela.Packages;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class RegistryClientTests
{
    [Fact]
    public async Task FileRegistry_RestoreArchiveRoundtrip()
    {
        var root = CreateTempDirectory();
        var cacheRoot = Path.Combine(root, "cache");
        var registryRoot = Path.Combine(root, "registry");
        var packageRoot = Path.Combine(root, "source", "acme.demo");
        Directory.CreateDirectory(Path.Combine(packageRoot, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(packageRoot, "vela.toml"),
            """
            [package]
            name = "acme.demo"
            version = "1.2.0"
            kind = "source-library"
            """);
        await File.WriteAllTextAsync(Path.Combine(packageRoot, "src", "lib.vela"), "pub fn ping() -> str { \"pong\" }");

        var archivePath = Path.Combine(root, "acme.demo.vlpkg");
        VelaDependencyArchive.Pack(packageRoot, archivePath);

        var versionDirectory = Path.Combine(registryRoot, "acme.demo", "1.2.0");
        Directory.CreateDirectory(versionDirectory);
        File.Copy(archivePath, Path.Combine(versionDirectory, "package.vlpkg"));

        using var client = new VelaRestoreClient(new VelaPackageCache(cacheRoot), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("acme.demo", "1.2.0", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("acme.demo", restored.Name);
        Assert.Equal("1.2.0", restored.Version);
        Assert.Equal("acme.demo", restored.Manifest.Name);
        Assert.True(File.Exists(Path.Combine(restored.Path, "src", "lib.vela")));
        Assert.Contains("pong", await File.ReadAllTextAsync(Path.Combine(restored.Path, "src", "lib.vela")), StringComparison.Ordinal);

        var cachedAgain = await client.RestoreAsync("acme.demo", "^1.2.0", new Uri(registryRoot).AbsoluteUri);
        Assert.Equal(restored.Path, cachedAgain.Path);
    }

    [Fact]
    public async Task FileRegistry_RestoreExtractedFolder()
    {
        var root = CreateTempDirectory();
        var cacheRoot = Path.Combine(root, "cache");
        var registryRoot = Path.Combine(root, "registry");
        var versionDirectory = Path.Combine(registryRoot, "acme.local", "2.0.0");
        Directory.CreateDirectory(Path.Combine(versionDirectory, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(versionDirectory, "vela.toml"),
            """
            [package]
            name = "acme.local"
            version = "2.0.0"
            kind = "library"
            """);
        await File.WriteAllTextAsync(Path.Combine(versionDirectory, "src", "lib.vela"), "pub fn ok() -> bool { true }");

        using var client = new VelaRestoreClient(new VelaPackageCache(cacheRoot), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("acme.local", ">=2.0.0", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("2.0.0", restored.Version);
        Assert.True(File.Exists(Path.Combine(restored.Path, "vela.toml")));
    }

    [Fact]
    public async Task FileRegistry_SkipsVersionDirectoriesThatOverflow()
    {
        var root = CreateTempDirectory();
        var registryRoot = Path.Combine(root, "registry");
        var versionDirectory = Path.Combine(registryRoot, "acme.local", "1.0.0");
        Directory.CreateDirectory(versionDirectory);
        Directory.CreateDirectory(Path.Combine(registryRoot, "acme.local", "99999999999.0.0"));
        await File.WriteAllTextAsync(
            Path.Combine(versionDirectory, "vela.toml"),
            """
            [package]
            name = "acme.local"
            version = "1.0.0"
            kind = "library"
            """);

        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("acme.local", "*", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("1.0.0", restored.Version);
    }

    [Fact]
    public async Task FileRegistry_CaretOnZeroMajorDoesNotCrossMinorVersions()
    {
        var root = CreateTempDirectory();
        var registryRoot = Path.Combine(root, "registry");
        foreach (var version in new[] { "0.2.3", "0.2.9", "0.9.0" })
        {
            var versionDirectory = Path.Combine(registryRoot, "acme.zero", version);
            Directory.CreateDirectory(versionDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(versionDirectory, "vela.toml"),
                $"[package]\nname = \"acme.zero\"\nversion = \"{version}\"\nkind = \"library\"\n");
        }

        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("acme.zero", "^0.2.3", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("0.2.9", restored.Version);
    }

    [Theory]
    [InlineData("https://registry.example/vela")]
    [InlineData("https://registry.example/vela/")]
    public async Task HttpRegistry_ResolvesPathsBelowRegistryBasePath(string registryUrl)
    {
        const string Base = "https://registry.example/vela/";
        var root = CreateTempDirectory();
        var packageRoot = Path.Combine(root, "source", "acme.demo");
        Directory.CreateDirectory(Path.Combine(packageRoot, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(packageRoot, "vela.toml"),
            """
            [package]
            name = "acme.demo"
            version = "1.2.0"
            kind = "source-library"
            """);
        await File.WriteAllTextAsync(Path.Combine(packageRoot, "src", "lib.vela"), "pub fn ping() -> str { \"pong\" }");
        var archivePath = Path.Combine(root, "acme.demo.vlpkg");
        VelaDependencyArchive.Pack(packageRoot, archivePath);

        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targets = new Dictionary<string, TufTargetFile>
        {
            [TufVerifier.BuildArchiveTargetPath("acme.demo", "1.2.0")] = new(
                new FileInfo(archivePath).Length,
                new TufTargetHashes(TufVerifier.ComputeSha256Hex(archivePath)))
        };
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        privateKey.Dispose();
        var manifestJson = JsonSerializer.Serialize(
            new VelaPackageManifest("acme.demo", "1.2.0", VelaPackageKind.SourceLibrary, new Dictionary<string, string>()),
            VelaPackageJsonContext.Default.VelaPackageManifest);

        using var handler = new FakeRegistryHandler(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"{Base}packages/acme.demo/1.2.0/manifest.json"] = Encoding.UTF8.GetBytes(manifestJson),
            [$"{Base}packages/acme.demo/1.2.0/package.vlpkg"] = await File.ReadAllBytesAsync(archivePath),
            [$"{Base}tuf/root.json"] = Encoding.UTF8.GetBytes(rootJson),
            [$"{Base}tuf/targets.json"] = Encoding.UTF8.GetBytes(targetsJson)
        });
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root), handler);
        var restored = await client.RestoreAsync("acme.demo", "1.2.0", registryUrl);

        Assert.Equal("1.2.0", restored.Version);
        Assert.Contains($"{Base}tuf/targets.json", handler.RequestedUris);
        Assert.All(handler.RequestedUris, uri => Assert.StartsWith(Base, uri, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("10.0.0-beta.1", 10, 0, 0)]
    public void SemVer_Parse(string text, int major, int minor, int patch)
    {
        var version = SemVer.Parse(text);
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
    }

    [Fact]
    public void SemVer_CompareAndSatisfies()
    {
        var left = SemVer.Parse("1.2.3");
        var right = SemVer.Parse("1.2.4");
        Assert.True(SemVer.Compare(left, right) < 0);
        Assert.True(SemVer.Satisfies(SemVer.Parse("1.2.5"), "^1.2.0"));
        Assert.False(SemVer.Satisfies(SemVer.Parse("2.0.0"), "^1.2.0"));
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "vela-packages-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
