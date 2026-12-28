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
    [InlineData("version link", false)]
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
            case "version link":
                var elsewhere = Path.Combine(_root, "outside");
                Directory.Move(Copy, elsewhere);
                Directory.CreateSymbolicLink(Copy, elsewhere);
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
    [InlineData("the archive of another copy")]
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
            case "the archive of another copy":
                // The command that brought it could not replace the copy, so nothing says who verified it.
                var other = TestRegistry.PackPackage(_root, Name, Version, "tampered");
                File.Copy(other, Cache.GetArchivePath(Name, Version), overwrite: true);
                locked = locked with { Sha256 = TufVerifier.ComputeSha256Hex(other) };
                break;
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
    public async Task ManyCommandsRepairTheSameCopyAtTheSameTime()
    {
        var locked = new VelaLockedArchive(Version, (await RestoreAsync()).ArchiveSha256!);
        for (var round = 0; round < 10; round++)
        {
            await File.WriteAllTextAsync(Path.Combine(Copy, "src", "lib.vela"), "tampered");

            var found = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                using var client = Client();
                return client.FindLocked(Name, _source, locked);
            })));

            Assert.All(found, package => Assert.Equal((Copy, Version), (package!.Path, package.Manifest.Version)));
            Assert.True(Cache.IsIntact(Name, Version, out _));
        }

        Assert.Equal([Version], Directory.EnumerateDirectories(Path.GetDirectoryName(Copy)!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task APlaceThatAnotherCommandTakesFirstIsTriedAgain()
    {
        var origin = new VelaCopyOrigin(_source, (await RestoreAsync()).ArchiveSha256, TrustAnchor: null);
        for (var round = 0; round < 50; round++)
        {
            await File.WriteAllTextAsync(Path.Combine(Copy, "src", "lib.vela"), "tampered");
            var installed = false;
            var other = Task.Run(() =>
            {
                while (!Volatile.Read(ref installed))
                {
                    if (!Directory.Exists(Copy))
                    {
                        // A link takes the place in one step. When the first command was faster, it fails.
                        _ = Record.Exception(() => Directory.CreateSymbolicLink(Copy, _root));
                        return;
                    }
                }
            });

            Cache.Install(Name, Version, Cache.GetArchivePath(Name, Version), origin);
            Volatile.Write(ref installed, true);
            await other;

            Assert.True(Cache.IsIntact(Name, Version, out _));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACopyThatAnotherCommandReplacesIsWaitedFor(bool isAway)
    {
        var locked = new VelaLockedArchive(Version, (await RestoreAsync()).ArchiveSha256!);
        var (file, retired) = (Path.Combine(Copy, "src", "lib.vela"), Path.Combine(_root, "retired"));
        await File.WriteAllTextAsync(file, "tampered");
        using var client = Client();
        Task<VelaRestoredPackage?> found;
        using (HoldReplaceLock())
        {
            if (isAway)
            {
                Directory.Move(Copy, retired);
            }

            found = Task.Run(() => client.FindLocked(Name, _source, locked));
            Assert.NotSame(found, await Task.WhenAny(found, Task.Delay(300)));
            if (isAway)
            {
                Directory.Move(retired, Copy);
            }

            Assert.Equal("tampered", await File.ReadAllTextAsync(file));
        }

        Assert.Equal(Copy, (await found.WaitAsync(TimeSpan.FromSeconds(30)))!.Path);
        Assert.Equal("original", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.ReadWrite)]
    public async Task WaitingForAnotherCommandHasAnEnd(FileShare share)
    {
        // Whoever lets others read the file still excludes a command that wants it for itself.
        var locked = new VelaLockedArchive(Version, (await RestoreAsync()).ArchiveSha256!);
        await File.WriteAllTextAsync(Path.Combine(Copy, "src", "lib.vela"), "tampered");
        using var client = Client();
        using var impatient = new VelaRestoreClient(new VelaPackageCache(_packages.RootDirectory) { LockTimeout = TimeSpan.FromMilliseconds(50) }, TestRegistry.Options(_root));
        using var stopping = new CancellationTokenSource(50);
        using var held = HoldReplaceLock(share);

        Assert.Contains("is still in use", Assert.Throws<VelaRegistryRestoreException>(() => impatient.FindLocked(Name, _source, locked)).Message, StringComparison.Ordinal);
        Assert.Throws<OperationCanceledException>(() => client.FindLocked(Name, _source, locked, stopping.Token));
    }

    [Fact]
    public async Task AnArchiveThatChangedAfterItWasVerifiedIsNotInstalled()
    {
        var restored = await RestoreAsync();
        var changed = TestRegistry.PackPackage(_root, Name, Version, "tampered");

        Assert.Throws<VelaDependencyArchiveException>(() => Cache.Install(Name, Version, changed, new VelaCopyOrigin(_source, restored.ArchiveSha256, TrustAnchor: null)));

        Assert.True(Cache.IsIntact(Name, Version, out var sha256));
        Assert.Equal(restored.ArchiveSha256, sha256);
        Assert.Equal([Version], Directory.EnumerateDirectories(Path.GetDirectoryName(Copy)!).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(VelaPackageCache.VerifiedMarkerFileName)]
    [InlineData(VelaPackageCache.ArchiveMarkerFileName)]
    public async Task AFolderNamedLikeAMarkerIsNotInstalled(string marker)
    {
        var archive = TestRegistry.PackPackage(_root, Name, Version);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            await using var entry = zip.CreateEntry($"{marker}/file").Open();
            entry.Write("text"u8);
        }

        TestRegistry.Publish(new Uri(_source).LocalPath, Name, Version, archive);

        Assert.Contains("are files of the package cache", (await Assert.ThrowsAsync<VelaRegistryRestoreException>(RestoreAsync)).Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Cache.GetArchivePath(Name, Version)));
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

    private FileStream HoldReplaceLock(FileShare share = FileShare.None) =>
        new(Path.Combine(Cache.RootDirectory, ".replace.lock"), FileMode.OpenOrCreate, share == FileShare.None ? FileAccess.ReadWrite : FileAccess.Read, share);

    private VelaRestoreClient Client() => new(_packages, TestRegistry.Options(_root));

    private async Task<VelaRestoredPackage> RestoreAsync()
    {
        using var client = Client();
        return await client.RestoreAsync(Name, Version, _source);
    }
}
