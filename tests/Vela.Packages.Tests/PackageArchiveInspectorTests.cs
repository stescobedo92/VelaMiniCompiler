using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class PackageArchiveInspectorTests : IDisposable
{
    private const string Manifest =
        """
        [package]
        name = "acme.math"
        version = "1.0.0-beta.1"
        kind = "source-library"
        title = "Acme # Math"      # a hash inside a string is text
        tags = "math, Numbers"
        icon = "icon.png"

        [dependencies]
        acme.core = "^1.0.0"
        """;

    // A valid 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly string _directory = Directory.CreateTempSubdirectory("vela-inspector-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Inspect_ReadsManifestReadmeIconAndDependencies()
    {
        var package = Inspect(Files());

        Assert.Equal("acme.math", package.Manifest.Name);
        Assert.Equal("Acme # Math", package.Manifest.Metadata.Title);
        Assert.Equal(["math", "numbers"], package.Manifest.Metadata.Tags);
        Assert.Equal("# Read me", package.Readme);
        Assert.Equal(Png, package.Icon);
        var dependency = Assert.Single(package.Dependencies);
        Assert.Equal("acme.core", dependency.Key);
        Assert.Equal("^1.0.0", dependency.Value.VersionRange);
    }

    [Fact]
    public void Inspect_RejectsContentThatDiffersFromTheFileList()
    {
        var files = Files();
        var archive = Write(files, list => list["src/lib.vela"] = new string('0', 64));
        Assert.Throws<InvalidDataException>(() => Inspect(archive));
    }

    [Fact]
    public void Inspect_RejectsUnlistedAndMissingFiles()
    {
        Assert.Throws<InvalidDataException>(() => Inspect(Write(Files(), list => list.Remove("src/lib.vela"))));
        Assert.Throws<InvalidDataException>(() => Inspect(Write(Files(), list => list["src/ghost.vela"] = new string('0', 64))));
    }

    [Fact]
    public void Inspect_RequiresAFileListUnlessTheArchiveIsLegacy()
    {
        var archive = Write(Files(), null);
        Assert.Throws<InvalidDataException>(() => Inspect(archive));
        Assert.Equal("acme.math", VelaPackageArchiveInspector.Inspect(archive, 1 << 20, 100, requireFileList: false).Manifest.Name);
    }

    [Theory]
    [InlineData("GIF89a")]
    [InlineData("\u0089PNG\r\n\u001a\n")]
    [InlineData("<svg onload=\"alert(1)\"/>")]
    public void Inspect_RejectsIconsThatAreNotPng(string content)
    {
        var files = Files();
        files["icon.png"] = Encoding.Latin1.GetBytes(content);
        Assert.Throws<InvalidDataException>(() => Inspect(files));
    }

    [Fact]
    public void Inspect_RejectsDataAppendedToAnIcon()
    {
        var files = Files();
        files["icon.png"] = [.. Png, .. "<script>"u8];
        Assert.Throws<InvalidDataException>(() => Inspect(files));
    }

    [Theory]
    [InlineData("project_url = \"javascript:alert(1)\"")]
    [InlineData("repository_url = \"file:///etc/passwd\"")]
    [InlineData("license = \"<b>MIT</b>\"")]
    [InlineData("readme = \"../secret.md\"")]
    [InlineData("tags = \"a b\"")]
    public void Inspect_RejectsUnsafeMetadata(string line)
    {
        var files = Files();
        files["vela.toml"] = Encoding.UTF8.GetBytes(Manifest.Replace("[dependencies]", line + "\n[dependencies]", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => Inspect(files));
    }

    [Theory]
    [InlineData("../outside.vela")]
    [InlineData("C:/outside.vela")]
    [InlineData("src/con.vela")]
    public void Inspect_RejectsUnsafePaths(string path)
    {
        var files = Files();
        files[path] = [1];
        Assert.Throws<VelaDependencyArchiveException>(() => Inspect(files));
    }

    [Fact]
    public void Inspect_EnforcesSizeAndEntryLimits()
    {
        var files = Files();
        files["src/data.vela"] = new byte[1 << 20];
        var archive = Write(files);
        Assert.Throws<VelaDependencyArchiveException>(() => VelaPackageArchiveInspector.Inspect(archive, 1 << 19, 100));
        Assert.Throws<VelaDependencyArchiveException>(() => VelaPackageArchiveInspector.Inspect(archive, 1 << 22, 3));
    }

    [Fact]
    public void Inspect_RejectsFilesThatAreNotZipArchives()
    {
        var path = Path.Combine(_directory, "noise.vpkg");
        File.WriteAllBytes(path, new byte[4096]);
        Assert.Throws<InvalidDataException>(() => Inspect(path));
        File.WriteAllBytes(path, []);
        Assert.Throws<InvalidDataException>(() => Inspect(path));
    }

    [Theory]
    [InlineData("\"1.0.0\"", null, "1.0.0", null)]
    [InlineData("^1.0.0", null, "^1.0.0", null)]
    [InlineData("{ path = \"../core\" }", "../core", null, null)]
    [InlineData("{ version = \">=1.0.0 <2.0.0\", source = \"https://example.test/v3/index.json\" }", null, ">=1.0.0 <2.0.0", "https://example.test/v3/index.json")]
    public void DependencySpec_ParsesEveryForm(string text, string? path, string? range, string? source)
    {
        Assert.True(VelaPackageDependencySpec.TryParse(text, out var spec));
        Assert.Equal(new VelaPackageDependencySpec(path, range, source), spec);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"not a version\"")]
    [InlineData("{ }")]
    [InlineData("{ version = \"1.0.0\", path = \"../core\" }")]
    [InlineData("{ version = \"1.0.0\", version = \"2.0.0\" }")]
    [InlineData("{ version = \"1.0.0\" extra }")]
    [InlineData("{ git = \"https://example.test\" }")]
    [InlineData("{ version = \"1.0.0\"")]
    public void DependencySpec_RejectsMalformedValues(string text) => Assert.False(VelaPackageDependencySpec.TryParse(text, out _));

    private static Dictionary<string, byte[]> Files() => new(StringComparer.Ordinal)
    {
        ["vela.toml"] = Encoding.UTF8.GetBytes(Manifest),
        ["src/lib.vela"] = "fn math_answer() -> Int { return 42; }"u8.ToArray(),
        ["README.md"] = "# Read me"u8.ToArray(),
        ["icon.png"] = Png
    };

    private VelaInspectedPackage Inspect(Dictionary<string, byte[]> files) => Inspect(Write(files));

    private static VelaInspectedPackage Inspect(string path) => VelaPackageArchiveInspector.Inspect(path, 1 << 20, 100);

    private string Write(Dictionary<string, byte[]> files) => Write(files, static _ => { });

    private string Write(Dictionary<string, byte[]> files, Action<Dictionary<string, string>>? editList)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".vpkg");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            WriteEntry(archive, name, content);
        }

        if (editList is not null)
        {
            var list = files.ToDictionary(file => file.Key, file => Convert.ToHexStringLower(SHA256.HashData(file.Value)), StringComparer.Ordinal);
            editList(list);
            WriteEntry(archive, "vpkg.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                formatVersion = 1,
                name = "acme.math",
                version = "1.0.0-beta.1",
                kind = "source-library",
                files = list.Select(file => new { path = file.Key, sha256 = file.Value })
            }));
        }

        return path;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }
}
