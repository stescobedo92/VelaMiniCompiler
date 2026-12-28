using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

/// <summary>A copy in the cache counts only while its files are the ones of an archive with a known hash.</summary>
public sealed class PackageCacheTests : IDisposable
{
    private const string Name = "acme.demo";
    private const string Version = "1.0.0";
    private readonly string _root = TestRegistry.CreateTempDirectory();
    private readonly VelaPackageCache _packages;
    private readonly string _source;

    public PackageCacheTests()
    {
        var registry = Path.Combine(_root, "registry");
        TestRegistry.Publish(registry, Name, Version, TestRegistry.PackPackage(_root, Name, Version, "original"));
        _packages = new VelaPackageCache(Path.Combine(_root, "cache"));
        _source = new Uri(registry).AbsoluteUri;
    }

    private VelaPackageCache Cache => _packages.ForRegistry(new Uri(_source));

    private string Copy => Cache.GetPackagePath(Name, Version);

    [Theory]
    [InlineData("none", true)]
    [InlineData("changed", false)]
    [InlineData("same length", false)]
    [InlineData("added", false)]
    [InlineData("hidden", false)]
    [InlineData("removed", false)]
    [InlineData("link", false)]
    [InlineData("folder link", false)]
    [InlineData("no archive", false)]
    [InlineData("other archive", false)]
    [InlineData("damaged archive", false)]
    public async Task ACopyIsIntactOnlyWithTheFilesOfItsArchive(string change, bool expected)
    {
        var restored = await RestoreAsync();
        var file = Path.Combine(Copy, "src", "lib.vela");
        var archive = Cache.GetArchivePath(Name, Version);
        switch (change)
        {
            case "changed": await File.AppendAllTextAsync(file, " and more"); break;
            case "same length": await File.WriteAllTextAsync(file, "tampered"); break;
            case "added": await File.WriteAllTextAsync(Path.Combine(Copy, "src", "more.vela"), "more"); break;
            case "hidden": await File.WriteAllTextAsync(Path.Combine(Copy, "src", ".more.vela"), "more"); break;
            case "removed": File.Delete(file); break;
            case "link":
                var outside = Path.Combine(_root, "outside.vela");
                File.Move(file, outside);
                File.CreateSymbolicLink(file, outside);
                break;
            case "folder link":
                var folder = Path.Combine(_root, "outside");
                Directory.Move(Path.Combine(Copy, "src"), folder);
                Directory.CreateSymbolicLink(Path.Combine(Copy, "src"), folder);
                break;
            case "no archive": File.Delete(archive); break;
            case "other archive": File.Copy(TestRegistry.PackPackage(_root, Name, Version, "tampered"), archive, overwrite: true); break;
            case "damaged archive":
                await File.WriteAllTextAsync(archive, "not an archive");
                File.Delete(Path.Combine(Copy, VelaPackageCache.ArchiveMarkerFileName));
                break;
        }

        Assert.Equal(expected, Cache.IsIntact(Name, Version, out var hash));
        Assert.Equal(change is not ("no archive" or "other archive" or "damaged archive"), hash == restored.ArchiveSha256);
    }

    [Fact]
    public async Task TheLockedArchiveNeedsNoRegistry()
    {
        var locked = new VelaLockedArchive(Version, (await RestoreAsync()).ArchiveSha256!);
        await File.WriteAllTextAsync(Path.Combine(Copy, "src", "lib.vela"), "tampered");
        Directory.Delete(new Uri(_source).LocalPath, recursive: true);
        using var client = Client();

        var found = client.FindLocked(Name, _source, locked with { Sha256 = locked.Sha256.ToUpperInvariant() });

        Assert.Equal((Copy, locked.Sha256, Version), (found!.Path, found.ArchiveSha256, found.Manifest.Version));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(Copy, "src", "lib.vela")));
        Assert.True(Cache.IsIntact(Name, Version, out _));
        Assert.Equal([Version], Directory.EnumerateDirectories(Path.GetDirectoryName(Copy)!).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("other hash")]
    [InlineData("other version")]
    [InlineData("version that is a path")]
    [InlineData("other registry")]
    [InlineData("no archive")]
    [InlineData("no marker")]
    [InlineData("directory copy")]
    [InlineData("unsigned copies are not allowed")]
    [InlineData("the registry is trusted now")]
    [InlineData("a root is configured")]
    public async Task WhatTheCacheCannotProveIsNotUsed(string reason)
    {
        var (locked, source, options) = (new VelaLockedArchive(Version, (await RestoreAsync()).ArchiveSha256!), _source, TestRegistry.Options(_root));
        switch (reason)
        {
            case "other hash": locked = locked with { Sha256 = new string('a', 64) }; break;
            case "other version": locked = locked with { Version = "1.0.1" }; break;
            case "version that is a path": locked = locked with { Version = "../1.0.0" }; break;
            case "other registry": source = new Uri(Path.Combine(_root, "other")).AbsoluteUri; break;
            case "no archive": File.Delete(Cache.GetArchivePath(Name, Version)); break;
            case "no marker": File.Delete(Path.Combine(Copy, VelaPackageCache.VerifiedMarkerFileName)); break;
            case "directory copy": await File.WriteAllTextAsync(Path.Combine(Copy, VelaPackageCache.ArchiveMarkerFileName), string.Empty); break;
            case "unsigned copies are not allowed": options = options with { AllowUnsignedFile = false }; break;
            case "the registry is trusted now":
                using (var root = JsonDocument.Parse(SignedRoot()))
                {
                    new TufTrustStore(options.TrustStoreDirectory).Save(new TufTrustRecord(TufTrustStore.NormalizeSource(new Uri(source)), "anchor", 1, 1, root.RootElement));
                }

                break;
            case "a root is configured":
                options = options with { TrustedRootPath = Path.Combine(_root, "root.json") };
                await File.WriteAllTextAsync(options.TrustedRootPath, SignedRoot());
                break;
        }

        using var client = new VelaRestoreClient(_packages, options);

        Assert.Null(client.FindLocked(Name, source, locked));
    }

    [Fact]
    public async Task APackageWithAFileNamedLikeAMarkerStaysIntact()
    {
        var archive = TestRegistry.PackPackage(_root, Name, Version);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            await using var entry = zip.CreateEntry(VelaPackageCache.VerifiedMarkerFileName).Open();
            entry.Write("https://registry.example/"u8);
        }

        TestRegistry.Publish(new Uri(_source).LocalPath, Name, Version, archive);
        await RestoreAsync();

        Assert.True(Cache.IsIntact(Name, Version, out _));
        Assert.StartsWith(VelaPackageCache.UnsignedMarkerPrefix, Cache.ReadVerifiedSource(Name, Version), StringComparison.Ordinal);
    }

    public void Dispose() => TestRegistry.DeleteDirectory(_root);

    private static string SignedRoot()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return TufTestSigner.SignTargets(key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), new Dictionary<string, TufTargetFile>()).Item1;
    }

    private VelaRestoreClient Client() => new(_packages, TestRegistry.Options(_root));

    private async Task<VelaRestoredPackage> RestoreAsync()
    {
        using var client = Client();
        return await client.RestoreAsync(Name, Version, _source);
    }
}
