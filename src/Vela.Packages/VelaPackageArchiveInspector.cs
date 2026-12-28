using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Packages;

/// <summary>The validated content a registry needs from one uploaded archive.</summary>
/// <param name="Manifest">The package's own <c>vela.toml</c>.</param>
/// <param name="Dependencies">Its registry dependencies.</param>
/// <param name="Readme">The readme as raw text, or <see langword="null"/>.</param>
/// <param name="Icon">The PNG icon, or <see langword="null"/>.</param>
public sealed record VelaInspectedPackage(
    VelaPackageManifest Manifest,
    IReadOnlyList<KeyValuePair<string, VelaPackageDependencySpec>> Dependencies,
    string? Readme,
    byte[]? Icon);

/// <summary>Validates an untrusted package archive by streaming it, without extracting anything to disk.</summary>
public static class VelaPackageArchiveInspector
{
    private const string ManifestName = "vela.toml";
    private const string FileListName = "vpkg.json";
    private const int MaxManifestBytes = 256 * 1024;
    private const int MaxFileListBytes = 8 * 1024 * 1024;
    private const int BufferSize = 81_920;

    /// <summary>Reads and validates <paramref name="archivePath"/>.</summary>
    /// <param name="archivePath">The archive to inspect.</param>
    /// <param name="maxUncompressedBytes">The limit on the total decompressed size.</param>
    /// <param name="maxEntries">The limit on files and directories.</param>
    /// <param name="requireFileList">Whether <c>vpkg.json</c> must be present; archives from before 0.8 (<c>.vlpkg</c>) have none.</param>
    /// <exception cref="InvalidDataException">The archive or its manifest is invalid.</exception>
    /// <exception cref="VelaDependencyArchiveException">The archive has unsafe entries or exceeds a limit.</exception>
    public static VelaInspectedPackage Inspect(string archivePath, long maxUncompressedBytes, int maxEntries, bool requireFileList = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
        EnsureBoundedDirectory(stream, maxEntries);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var (entry, relative, isDirectory) in VelaDependencyArchive.ValidateEntries(archive, maxUncompressedBytes, maxEntries))
        {
            if (!isDirectory)
            {
                files.Add(relative, entry);
            }
        }

        var manifestBytes = ReadEntry(files[ManifestName], MaxManifestBytes);
        var manifest = VelaPackageManifest.Read(new StringReader(DecodeText(manifestBytes, ManifestName)), ManifestName);
        if (!VelaPackageName.IsValid(manifest.Name) || !SemVer.TryParse(manifest.Version, out var version))
        {
            throw new InvalidDataException("vela.toml needs a valid package name and a SemVer 2.0 version.");
        }

        var entryPoint = manifest.Kind == VelaPackageKind.Application ? "src/main.vela" : "src/lib.vela";
        if (!files.ContainsKey(entryPoint))
        {
            throw new InvalidDataException($"The archive does not contain '{entryPoint}'.");
        }

        var expected = ReadFileList(files, manifest, version, requireFileList);
        var readmePath = manifest.Metadata.Readme ?? (files.ContainsKey("README.md") ? "README.md" : null);
        string? readme = null;
        byte[]? icon = null;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            foreach (var (path, entry) in files)
            {
                if (path == FileListName)
                {
                    continue;
                }

                byte[]? kept = path == ManifestName ? manifestBytes
                    : path == readmePath ? ReadEntry(entry, VelaPackageMetadata.MaxReadmeBytes)
                    : path == manifest.Metadata.Icon ? ReadEntry(entry, VelaPackageMetadata.MaxIconBytes)
                    : null;
                var digest = kept is null ? HashEntry(entry, buffer) : SHA256.HashData(kept);
                if (expected is not null
                    && (!expected.Remove(path, out var hash) || !digest.AsSpan().SequenceEqual(hash)))
                {
                    throw new InvalidDataException($"'{path}' does not match the SHA-256 listed in {FileListName}.");
                }

                if (path == readmePath)
                {
                    readme = DecodeText(kept!, path);
                }
                else if (path == manifest.Metadata.Icon)
                {
                    icon = VelaPngIcon.IsValid(kept)
                        ? kept
                        : throw new InvalidDataException("[package].icon must be a PNG image of at most 1024 by 1024 pixels.");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (expected is { Count: > 0 })
        {
            throw new InvalidDataException($"{FileListName} lists '{expected.Keys.First()}', which is not in the archive.");
        }

        if ((manifest.Metadata.Readme is not null && readme is null) || (manifest.Metadata.Icon is not null && icon is null))
        {
            throw new InvalidDataException("The readme or icon named in vela.toml is not in the archive.");
        }

        return new VelaInspectedPackage(manifest, ReadDependencies(manifest), readme, icon);
    }

    private static KeyValuePair<string, VelaPackageDependencySpec>[] ReadDependencies(VelaPackageManifest manifest) =>
        manifest.Dependencies
            .OrderBy(static dependency => dependency.Key, StringComparer.Ordinal)
            .Select(static dependency => VelaPackageName.IsValid(dependency.Key)
                && VelaPackageDependencySpec.TryParse(dependency.Value, out var spec)
                    ? KeyValuePair.Create(dependency.Key, spec)
                    : throw new InvalidDataException($"Dependency '{dependency.Key}' is malformed."))
            .ToArray();

    private static Dictionary<string, byte[]>? ReadFileList(
        Dictionary<string, ZipArchiveEntry> files, VelaPackageManifest manifest, SemVer version, bool required)
    {
        if (!files.TryGetValue(FileListName, out var entry))
        {
            return required
                ? throw new InvalidDataException($"The archive has no {FileListName}; create it with 'vela package pack'.")
                : null;
        }

        VelaArchiveFileList? list;
        try
        {
            list = JsonSerializer.Deserialize(ReadEntry(entry, MaxFileListBytes), VelaArchiveJsonContext.Default.VelaArchiveFileList);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{FileListName} is not valid JSON.", exception);
        }

        if (list?.Files is null || list.FormatVersion != 1
            || !string.Equals(list.Name, manifest.Name, StringComparison.Ordinal)
            || list.Version is null || !SemVer.TryParse(list.Version, out var listed) || listed != version)
        {
            throw new InvalidDataException($"{FileListName} and vela.toml must name the same package and version.");
        }

        var hashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in list.Files)
        {
            if (file?.Path is null || file.Sha256 is not { Length: 64 } || !TryDecodeHex(file.Sha256, out var hash) || !hashes.TryAdd(file.Path, hash))
            {
                throw new InvalidDataException($"{FileListName} has a malformed or duplicate file entry.");
            }
        }

        return hashes;
    }

    private static bool TryDecodeHex(string text, out byte[] bytes)
    {
        bytes = new byte[SHA256.HashSizeInBytes];
        return Convert.FromHexString(text, bytes, out _, out _) == OperationStatus.Done;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
        {
            throw new InvalidDataException($"'{entry.FullName}' is larger than {maxBytes} bytes.");
        }

        // The declared length is only a claim: read exactly that many bytes and require the end of the data after them.
        var content = new byte[entry.Length];
        using var stream = entry.Open();
        if (stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false) != content.Length || stream.ReadByte() >= 0)
        {
            throw new InvalidDataException($"'{entry.FullName}' does not have its declared length.");
        }

        return content;
    }

    private static byte[] HashEntry(ZipArchiveEntry entry, byte[] buffer)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = entry.Open();
        long total = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            total += read;
            if (total > entry.Length)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
        }

        return total == entry.Length
            ? hash.GetHashAndReset()
            : throw new InvalidDataException($"'{entry.FullName}' does not have its declared length.");
    }

    private static string DecodeText(byte[] bytes, string name)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith("\uFEFF"u8))
        {
            span = span[3..];
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(span);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"'{name}' is not UTF-8 text.", exception);
        }
    }

    /// <summary>
    /// Rejects an oversized central directory before <see cref="ZipArchive"/> allocates one object per entry: a small
    /// archive can otherwise declare hundreds of thousands of empty entries.
    /// </summary>
    /// <remarks>
    /// <see cref="ZipArchive"/> takes the last end record signature in the file, without looking at its comment length, and
    /// follows a Zip64 record when a field holds a marker. This check reads the same signature and accepts only a record that
    /// ends the file, has no markers and directly follows its directory, so there is no other record to choose.
    /// </remarks>
    internal static void EnsureBoundedDirectory(FileStream stream, int maxEntries)
    {
        const int EndRecordLength = 22;
        ReadOnlySpan<byte> endRecordSignature = "PK\u0005\u0006"u8;
        var tail = new byte[(int)Math.Min(stream.Length, EndRecordLength + ushort.MaxValue)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        stream.Position = 0;
        var position = tail.Length < EndRecordLength
            ? -1
            : tail.AsSpan(0, tail.Length - EndRecordLength + sizeof(uint)).LastIndexOf(endRecordSignature);
        if (position < 0)
        {
            throw new InvalidDataException("The file is not a Zip archive.");
        }

        var record = tail.AsSpan(position);
        var entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        long directoryBytes = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        long directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);

        // The Zip64 marker 0xFFFF is above every accepted limit, so it is refused here too.
        const long MaxHeaderBytes = 46 + 1024 + 1024;
        if (entries > maxEntries || directoryBytes > maxEntries * MaxHeaderBytes)
        {
            throw new VelaDependencyArchiveException($"Archive exceeds the limit of {maxEntries} entries.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length - EndRecordLength
            || BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != entries
            || directoryOffset + directoryBytes != stream.Length - record.Length)
        {
            throw new InvalidDataException("The Zip archive has an ambiguous end record. Create it again with 'vela package pack'.");
        }
    }
}

/// <summary>Structural validation of PNG icons.</summary>
internal static class VelaPngIcon
{
    private const int MaxDimension = 1024;

    /// <summary>Whether <paramref name="data"/> is one complete PNG: signature, IHDR, chunks and IEND with nothing after it.</summary>
    public static bool IsValid(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        if (!data.StartsWith(signature))
        {
            return false;
        }

        var rest = data[signature.Length..];
        var first = true;
        var hasImageData = false;
        while (rest.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            if (length > (uint)(rest.Length - 12))
            {
                return false;
            }

            var type = rest.Slice(4, 4);
            var body = rest.Slice(8, (int)length);
            rest = rest[((int)length + 12)..];
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13
                    || BinaryPrimitives.ReadUInt32BigEndian(body) is 0 or > MaxDimension
                    || BinaryPrimitives.ReadUInt32BigEndian(body[4..]) is 0 or > MaxDimension)
                {
                    return false;
                }

                first = false;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                hasImageData = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                return hasImageData && length == 0 && rest.IsEmpty;
            }
        }

        return false;
    }
}
