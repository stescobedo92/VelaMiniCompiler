using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Backend;
using Vela.Packages;

namespace Vela.Fuzz;

/// <summary>A package archive, as the registry receives it and as the client extracts it.</summary>
/// <remarks>
/// Data that starts with <c>PK</c> is the archive itself. Any other data describes one: each line is
/// <c>path|external attributes in hexadecimal|content</c>. Changes to a line reach the path rules at once, while
/// most changes to the bytes of an archive only break its structure. A description without <c>vpkg.json</c> gets a
/// correct one, because no change can find the SHA-256 of a file.
/// </remarks>
internal sealed class ArchiveTarget : FuzzTarget
{
    private const long MaximumBytes = 4 * 1024 * 1024;
    private const int MaximumEntries = 128;

    // On one line, because a line describes a complete file. "\r" ends a line of vela.toml.
    private const string Manifest = "[package]\rname = \"fuzz\"\rversion = \"1.0.0\"\rkind = \"application\"\r";

    public override void Run(ReadOnlySpan<byte> data)
    {
        using var scratch = new ScratchFolder();
        var archive = scratch.Write("package.vlpkg", data.StartsWith("PK"u8) ? data : Build(Encoding.UTF8.GetString(data)));
        try
        {
            // This also accepts the archives from before 0.8. A list that is present gets the same checks as in the registry.
            _ = VelaPackageArchiveInspector.Inspect(archive, MaximumBytes, MaximumEntries, requireFileList: false);
        }
        catch (Exception exception) when (exception is InvalidDataException or VelaDependencyArchiveException)
        {
        }

        var destination = Path.Combine(scratch.Path, "out");
        try
        {
            _ = VelaDependencyArchive.Unpack(archive, destination, MaximumBytes, MaximumEntries);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or VelaDependencyArchiveException)
        {
        }

        CheckExtraction(scratch.Path, destination);
    }

    public override IEnumerable<byte[]> Seeds(string repository)
    {
        yield return Bytes("vela.toml|0|[package]\nsrc/main.vela|81a40000|fn main() {}\nsrc/|41ed0000|\n");
        yield return Bytes($"vela.toml|0|{Manifest}\nsrc/main.vela|0|fn main() {{}}\nREADME.md|0|# Fuzz\n");
        yield return Bytes($"vela.toml|0|{Manifest}\nsrc/main.vela|0|\nvpkg.json|0|{{\"formatVersion\":1,\"name\":\"fuzz\","
            + $"\"version\":\"1.0.0\",\"files\":[{{\"path\":\"vela.toml\",\"sha256\":\"{new string('0', 64)}\"}}]}}\n");
        yield return Bytes("vela.toml|0|\n../outside|0|x\n/absolute|0|x\nC:\\drive|0|x\na\\..\\b|0|x\n");
        yield return Bytes("vela.toml|0|\nlink|a1ff0000|/etc/passwd\nlink/file|0|x\nCON|0|x\nend. |0|x\n");
        using var scratch = new ScratchFolder();
        foreach (var name in (string[])["vela-math", "tasks-api"])
        {
            var package = Path.Combine(repository, "examples", "packages", name);
            yield return File.ReadAllBytes(VelaPackageArchive.Pack(package, outputDirectory: scratch.Path));
            yield return File.ReadAllBytes(VelaDependencyArchive.Pack(package, Path.Combine(scratch.Path, name + ".vlpkg")));
        }
    }

    private static byte[] Build(string description)
    {
        using var content = new MemoryStream();
        using (var archive = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            var files = new List<VelaPackageArchiveFile>();
            foreach (var line in description.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('|', 3);
                if (fields[0].Length is 0 or > ushort.MaxValue / 4)
                {
                    continue;
                }

                var entry = archive.CreateEntry(fields[0], CompressionLevel.Fastest);
                if (fields.Length > 1 && uint.TryParse(fields[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var attributes))
                {
                    entry.ExternalAttributes = unchecked((int)attributes);
                }

                var text = fields.Length > 2 ? Encoding.UTF8.GetBytes(fields[2]) : [];
                using var output = entry.Open();
                output.Write(text);
                if (!fields[0].EndsWith('/'))
                {
                    files.Add(new(fields[0], Convert.ToHexStringLower(SHA256.HashData(text))));
                }
            }

            if (!files.Exists(static file => file.Path == "vpkg.json"))
            {
                using var output = archive.CreateEntry("vpkg.json", CompressionLevel.Fastest).Open();
                JsonSerializer.Serialize(
                    output,
                    new(VelaPackageArchive.FormatVersion, "fuzz", "1.0.0", "application", files),
                    VelaJsonSerializerContext.Default.VelaPackageArchiveManifest);
            }
        }

        return content.ToArray();
    }

    private static void CheckExtraction(string scratch, string destination)
    {
        Require(
            Directory.EnumerateFileSystemEntries(scratch).All(entry => Path.GetFileName(entry) is "package.vlpkg" or "out"),
            "the extraction wrote outside its destination");
        if (!Directory.Exists(destination))
        {
            return;
        }

        long bytes = 0;
        foreach (var entry in new DirectoryInfo(destination).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            Require(entry.LinkTarget is null, "the extraction created a link");
            bytes += entry is FileInfo file ? file.Length : 0;
        }

        Require(bytes <= MaximumBytes, "the extraction wrote more bytes than its limit");
    }
}
