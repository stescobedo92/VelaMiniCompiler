using System.IO.Compression;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class ArchiveLimitTests : IDisposable
{
    private readonly string _root = TestRegistry.CreateTempDirectory();

    public void Dispose() => TestRegistry.DeleteDirectory(_root);

    [Fact]
    public void Unpack_RejectsArchiveWithTooManyEntries()
    {
        var archive = WriteArchive("many.vlpkg", VelaDependencyArchive.MaxEntryCount + 1, entryBytes: 0);
        var destination = Path.Combine(_root, "many");

        var error = Assert.Throws<VelaDependencyArchiveException>(() => VelaDependencyArchive.Unpack(archive, destination));
        Assert.Contains("entries", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public void Unpack_AcceptsArchiveAtTheEntryLimit()
    {
        var archive = WriteArchive("limit.vlpkg", entryCount: 3, entryBytes: 16);

        var destination = VelaDependencyArchive.Unpack(archive, Path.Combine(_root, "limit"), maxEntries: 3, maxUncompressedBytes: 1024);
        Assert.True(File.Exists(Path.Combine(destination, "vela.toml")));
    }

    [Fact]
    public void Unpack_RejectsArchiveThatExpandsBeyondTheSizeLimit()
    {
        // Highly compressible content: a few hundred bytes on disk, 64 KiB once extracted.
        var archive = WriteArchive("bomb.vlpkg", entryCount: 2, entryBytes: 64 * 1024);
        Assert.True(new FileInfo(archive).Length < 4096);
        var destination = Path.Combine(_root, "bomb");

        var error = Assert.Throws<VelaDependencyArchiveException>(
            () => VelaDependencyArchive.Unpack(archive, destination, VelaDependencyArchive.MaxEntryCount, maxUncompressedBytes: 32 * 1024));
        Assert.Contains("expands to more than", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task Restore_RejectsOversizedArchiveFromRegistry()
    {
        var registryRoot = Path.Combine(_root, "registry");
        var archive = WriteArchive("oversized.vlpkg", VelaDependencyArchive.MaxEntryCount + 1, entryBytes: 0);
        TestRegistry.Publish(registryRoot, "acme.bomb", "1.0.0", archive);
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));
        using var client = new VelaRestoreClient(cache, TestRegistry.Options(_root));

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => client.RestoreAsync("acme.bomb", "1.0.0", new Uri(registryRoot).AbsoluteUri));
        Assert.Contains("entries", error.Message, StringComparison.Ordinal);
        Assert.False(cache.HasExtracted("acme.bomb", "1.0.0"));
    }

    private string WriteArchive(string fileName, int entryCount, int entryBytes)
    {
        var path = Path.Combine(_root, fileName);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        using (var manifest = new StreamWriter(zip.CreateEntry("vela.toml").Open()))
        {
            manifest.Write("[package]\nname = \"acme.bomb\"\nversion = \"1.0.0\"\n");
        }

        var payload = new byte[entryBytes];
        for (var i = 1; i < entryCount; i++)
        {
            using var entry = zip.CreateEntry($"src/f{i}.vela", CompressionLevel.Optimal).Open();
            entry.Write(payload);
        }

        return path;
    }
}
