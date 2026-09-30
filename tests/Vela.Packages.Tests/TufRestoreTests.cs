using Vela.Packages;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class TufRestoreTests
{
    [Fact]
    public async Task FileRegistry_RestoreWithTufMetadataSucceeds()
    {
        var root = CreateTempDirectory();
        var cacheRoot = Path.Combine(root, "cache");
        var registryRoot = Path.Combine(root, "registry");
        var packageRoot = Path.Combine(root, "source", "dogfood.lib");
        Directory.CreateDirectory(Path.Combine(packageRoot, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(packageRoot, "vela.toml"),
            """
            [package]
            name = "dogfood.lib"
            version = "0.1.0"
            kind = "source-library"
            """);
        await File.WriteAllTextAsync(Path.Combine(packageRoot, "src", "lib.vela"), "pub fn greet() -> str { \"hi\" }");

        var archivePath = Path.Combine(root, "dogfood.lib.vlpkg");
        VelaDependencyArchive.Pack(packageRoot, archivePath);

        var versionDirectory = Path.Combine(registryRoot, "dogfood.lib", "0.1.0");
        Directory.CreateDirectory(versionDirectory);
        File.Copy(archivePath, Path.Combine(versionDirectory, "package.vlpkg"));

        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targetPath = TufVerifier.BuildArchiveTargetPath("dogfood.lib", "0.1.0");
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(
                new FileInfo(archivePath).Length,
                new TufTargetHashes(TufVerifier.ComputeSha256Hex(archivePath)))
        };
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var tufDirectory = Path.Combine(registryRoot, "tuf");
        Directory.CreateDirectory(tufDirectory);
        await File.WriteAllTextAsync(Path.Combine(tufDirectory, "root.json"), rootJson);
        await File.WriteAllTextAsync(Path.Combine(tufDirectory, "targets.json"), targetsJson);

        using var client = new VelaRestoreClient(new VelaPackageCache(cacheRoot), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("dogfood.lib", "0.1.0", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("dogfood.lib", restored.Name);
        Assert.Equal("0.1.0", restored.Version);
        Assert.Contains("hi", await File.ReadAllTextAsync(Path.Combine(restored.Path, "src", "lib.vela")), StringComparison.Ordinal);
        privateKey.Dispose();
    }

    [Fact]
    public async Task FileRegistry_RestoreRejectsArchiveWhenTufHashMismatch()
    {
        var root = CreateTempDirectory();
        var cacheRoot = Path.Combine(root, "cache");
        var registryRoot = Path.Combine(root, "registry");
        var versionDirectory = Path.Combine(registryRoot, "dogfood.lib", "0.1.0");
        Directory.CreateDirectory(versionDirectory);
        await File.WriteAllBytesAsync(Path.Combine(versionDirectory, "package.vlpkg"), [1, 2, 3]);

        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targetPath = TufVerifier.BuildArchiveTargetPath("dogfood.lib", "0.1.0");
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(3, new TufTargetHashes("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"))
        };
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var tufDirectory = Path.Combine(registryRoot, "tuf");
        Directory.CreateDirectory(tufDirectory);
        await File.WriteAllTextAsync(Path.Combine(tufDirectory, "root.json"), rootJson);
        await File.WriteAllTextAsync(Path.Combine(tufDirectory, "targets.json"), targetsJson);

        using var client = new VelaRestoreClient(new VelaPackageCache(cacheRoot), TestRegistry.Options(root));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => client.RestoreAsync("dogfood.lib", "0.1.0", new Uri(registryRoot).AbsoluteUri));
        Assert.Contains("SHA-256", error.Message, StringComparison.OrdinalIgnoreCase);
        privateKey.Dispose();
    }

    [Fact]
    public async Task FileRegistry_SignedTargetsChooseTheVersionNotTheDirectories()
    {
        var root = CreateTempDirectory();
        var registryRoot = Path.Combine(root, "registry");
        var older = TestRegistry.PackPackage(root, "dogfood.lib", "0.1.0", "pub fn v() -> str { \"old\" }");
        var newer = TestRegistry.PackPackage(root, "dogfood.lib", "0.1.1", "pub fn v() -> str { \"new\" }");
        TestRegistry.Publish(registryRoot, "dogfood.lib", "0.1.0", older);
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, new Dictionary<string, TufTargetFile>
        {
            [TufVerifier.BuildArchiveTargetPath("dogfood.lib", "0.1.0")] = TestRegistry.TargetFor(older),
            [TufVerifier.BuildArchiveTargetPath("dogfood.lib", "0.1.1")] = TestRegistry.TargetFor(newer)
        });
        TestRegistry.WriteTuf(registryRoot, rootJson, targetsJson);
        privateKey.Dispose();

        // The newest signed version's directory was removed: the restore must fail instead of silently rolling back.
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => client.RestoreAsync("dogfood.lib", "^0.1.0", new Uri(registryRoot).AbsoluteUri));
        Assert.Contains("0.1.1", error.Message, StringComparison.Ordinal);

        TestRegistry.Publish(registryRoot, "dogfood.lib", "0.1.1", newer);
        var restored = await client.RestoreAsync("dogfood.lib", "^0.1.0", new Uri(registryRoot).AbsoluteUri);
        Assert.Equal("0.1.1", restored.Version);
    }

    [Fact]
    public async Task FileRegistry_UnsignedVersionDirectoriesAreIgnored()
    {
        var root = CreateTempDirectory();
        var registryRoot = Path.Combine(root, "registry");
        var signed = TestRegistry.PackPackage(root, "dogfood.lib", "0.1.0");
        var unsigned = TestRegistry.PackPackage(root, "dogfood.lib", "0.9.0");
        TestRegistry.Publish(registryRoot, "dogfood.lib", "0.1.0", signed);
        TestRegistry.Publish(registryRoot, "dogfood.lib", "0.9.0", unsigned);
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, new Dictionary<string, TufTargetFile>
        {
            [TufVerifier.BuildArchiveTargetPath("dogfood.lib", "0.1.0")] = TestRegistry.TargetFor(signed)
        });
        TestRegistry.WriteTuf(registryRoot, rootJson, targetsJson);
        privateKey.Dispose();

        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root));
        var restored = await client.RestoreAsync("dogfood.lib", "*", new Uri(registryRoot).AbsoluteUri);

        Assert.Equal("0.1.0", restored.Version);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "vela-packages-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
