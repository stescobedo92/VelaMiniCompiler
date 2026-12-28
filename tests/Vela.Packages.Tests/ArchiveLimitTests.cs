using System.Buffers.Binary;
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
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void Unpack_AcceptsArchiveAtTheEntryLimit()
    {
        var archive = WriteArchive("limit.vlpkg", entryCount: 3, entryBytes: 16);

        var destination = VelaDependencyArchive.Unpack(archive, Path.Combine(_root, "limit"), maxUncompressedBytes: 1024, maxEntries: 4);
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
            () => VelaDependencyArchive.Unpack(archive, destination, maxUncompressedBytes: 32 * 1024, maxEntries: VelaDependencyArchive.MaxEntryCount));
        Assert.Contains("exceeds its uncompressed byte limit", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(destination));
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

    // ZipArchive reads the last end record in the file, whatever its comment length says, and follows Zip64 records from it.
    // The check before it must look at the same record, or a small upload makes it allocate one object per header.
    [Theory]
    [InlineData("second end record")]
    [InlineData("second end record, Zip64")]
    [InlineData("Zip64")]
    [InlineData("Zip64 behind honest counts")]
    [InlineData("more headers than declared")]
    [InlineData("trailing bytes")]
    [InlineData("other disk")]
    [InlineData("gap before the end record")]
    public void Inspect_RefusesAmbiguousEndRecordsBeforeReadingTheDirectory(string trick)
    {
        const int Headers = 200_000;
        var header = new byte[46];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x02014b50);
        var directory = Enumerable.Repeat(header, Headers).SelectMany(static bytes => bytes).ToArray();
        var size = (uint)directory.Length;
        byte[] tail = trick switch
        {
            "second end record" => [.. EndRecord(1, 46, 0, comment: 23), .. EndRecord(1, size, 0), 0],
            "second end record, Zip64" =>
                [.. Zip64Record(Headers, size), .. EndRecord(1, 46, 0, comment: 43), .. Zip64Locator(size), .. EndRecord(0xFFFF, uint.MaxValue, uint.MaxValue), 0],
            "Zip64" => [.. Zip64Record(Headers, size), .. Zip64Locator(size), .. EndRecord(0xFFFF, uint.MaxValue, uint.MaxValue)],
            "Zip64 behind honest counts" => [.. Zip64Record(Headers, size), .. Zip64Locator(size), .. EndRecord(1, 46, uint.MaxValue)],
            "more headers than declared" => EndRecord(1, size, 0),
            "trailing bytes" => [.. EndRecord(1, 46, 0), 0],
            "other disk" => [.. Zip64Record(Headers, size), .. Zip64Locator(size), .. EndRecord(1, 46, 0, disk: 0xFFFF)],
            _ => [.. new byte[8], .. EndRecord(1, 46, 0)]
        };
        var path = Path.Combine(_root, "ambiguous.vpkg");
        File.WriteAllBytes(path, [.. directory, .. tail]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var error = Record.Exception(() => VelaPackageArchiveInspector.Inspect(path, 1024 * 1024, VelaDependencyArchive.MaxEntryCount));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(error is InvalidDataException or VelaDependencyArchiveException, $"{error}");
        Assert.True(allocated < 1024 * 1024, $"{allocated:N0} bytes were allocated for a refused archive.");
    }

    [Fact]
    public void Unpack_RefusesTooManyRecordsBeforeReadingThem()
    {
        const ushort Headers = 60_000;
        var header = new byte[46];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x02014b50);
        var directory = Enumerable.Repeat(header, Headers).SelectMany(static bytes => bytes).ToArray();
        var path = Path.Combine(_root, "flood.vlpkg");
        File.WriteAllBytes(path, [.. directory, .. EndRecord(Headers, (uint)directory.Length, 0)]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<VelaDependencyArchiveException>(() => VelaDependencyArchive.Unpack(path, Path.Combine(_root, "flood")));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Contains("exceeds the limit of 10000 entries", error.Message, StringComparison.Ordinal);
        Assert.True(allocated < 1024 * 1024, $"{allocated:N0} bytes were allocated for a refused archive.");
    }

    [Fact]
    public void Inspect_AcceptsAnArchiveWithAComment()
    {
        var path = Path.Combine(_root, "comment.vpkg");
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create) { Comment = "made by another tool" })
        {
            foreach (var (name, text) in new[] { ("vela.toml", "[package]\nname = \"acme.demo\"\nversion = \"1.0.0\"\nkind = \"source-library\"\n"), ("src/lib.vela", "") })
            {
                using var entry = new StreamWriter(zip.CreateEntry(name).Open());
                entry.Write(text);
            }
        }

        Assert.Equal("acme.demo", VelaPackageArchiveInspector.Inspect(path, 1024, 4, requireFileList: false).Manifest.Name);
        Assert.True(File.Exists(Path.Combine(VelaDependencyArchive.Unpack(path, Path.Combine(_root, "comment")), "vela.toml")));
    }

    private static byte[] EndRecord(ushort entries, uint size, uint offset, ushort comment = 0, ushort disk = 0)
    {
        var record = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), disk);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), entries);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(10), entries);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), size);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), offset);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(20), comment);
        return record;
    }

    private static byte[] Zip64Record(ulong entries, ulong size)
    {
        var record = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(24), entries);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(32), entries);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(40), size);
        return record;
    }

    private static byte[] Zip64Locator(ulong recordOffset)
    {
        var record = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), recordOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), 1);
        return record;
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
