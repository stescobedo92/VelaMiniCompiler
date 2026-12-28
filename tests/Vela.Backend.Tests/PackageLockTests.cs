using System.Security.Cryptography;
using System.Text.Json;
using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class PackageLockTests
{
    [Fact]
    public void ManifestHashIgnoresLineEndingsAndByteOrderMark()
    {
        var directory = CreateDirectory();
        try
        {
            var lf = Path.Combine(directory, "lf.toml");
            var crlf = Path.Combine(directory, "crlf.toml");
            var bom = Path.Combine(directory, "bom.toml");
            File.WriteAllText(lf, "[package]\nname = \"demo\"\n");
            File.WriteAllText(crlf, "[package]\r\nname = \"demo\"\r\n");
            File.WriteAllBytes(bom, [0xEF, 0xBB, 0xBF, .. File.ReadAllBytes(lf)]);

            var expected = VelaPackageResolver.HashManifest(lf);
            Assert.Equal(expected, VelaPackageResolver.HashManifest(crlf));
            Assert.Equal(expected, VelaPackageResolver.HashManifest(bom));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ResolvingAnUnchangedGraphDoesNotRewriteTheLockFile()
    {
        var directory = CreateDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "vela.toml"), "[package]\r\nname = \"demo\"\r\nversion = \"0.1.0\"\r\nkind = \"application\"\r\n");
            File.WriteAllText(Path.Combine(directory, "src", "main.vela"), "fn main() -> Void { }");
            var lockPath = Path.Combine(directory, "vela.lock");

            _ = VelaPackageResolver.Resolve(directory);
            var written = File.ReadAllText(lockPath);
            Assert.DoesNotContain("\r", written, StringComparison.Ordinal);
            var stamp = DateTime.UtcNow.AddDays(-1);
            File.SetLastWriteTimeUtc(lockPath, stamp);

            _ = VelaPackageResolver.Resolve(directory);

            Assert.Equal(stamp, File.GetLastWriteTimeUtc(lockPath));
            Assert.Equal(written, File.ReadAllText(lockPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, true)]
    public void ALockFileThatIsALinkIsNotWritten(bool targetExists, bool toItself = false)
    {
        var directory = CreateDirectory();
        var outside = CreateDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "vela.toml"), "[package]\nname = \"demo\"\nversion = \"0.1.0\"\nkind = \"application\"\n");
            File.WriteAllText(Path.Combine(directory, "src", "main.vela"), "fn main() -> Void { }");
            var target = Path.Combine(outside, "settings.json");
            if (targetExists)
            {
                File.WriteAllText(target, "{}");
            }

            var lockPath = Path.Combine(directory, "vela.lock");
            File.CreateSymbolicLink(lockPath, toItself ? lockPath : target);

            var failure = Assert.Throws<VelaPackageException>(() => VelaPackageResolver.Resolve(directory));

            Assert.Contains("vela.lock' is a link", failure.Message, StringComparison.Ordinal);
            Assert.Equal(targetExists ? "{}" : null, File.Exists(target) ? File.ReadAllText(target) : null);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, "https://a.example/v3/index.json", "1.0.0", "https://a.example/v3/index.json", "v1.0.0 (new)")]
    [InlineData("1.0.0", "https://a.example/v3/index.json", "1.0.0", "https://a.example/v3/index.json", null)]
    [InlineData("1.0.0", "https://a.example/v3/", "1.0.0", "https://a.example/v3/index.json", null)]
    [InlineData("1.0.0", "https://a.example/v3/", "1.1.0", "https://a.example/v3/", "v1.0.0 -> v1.1.0")]
    [InlineData("1.0.0", "https://a.example/", "1.0.0", "https://b.example/", "v1.0.0 from https://a.example/ -> v1.0.0 from https://b.example/")]
    [InlineData("1.0.0", "https://me:secret@a.example/", "1.0.0", "https://b.example/", "v1.0.0 from an address with a user name or a password -> v1.0.0 from https://b.example/")]
    [InlineData("1.0.0", "https://xn--é.example/", "1.0.0", "https://b.example/", "v1.0.0 from https://xn--é.example/ -> v1.0.0 from https://b.example/")]
    [InlineData("1.0.0", "file:///tmp/a%00b", "1.0.0", "https://b.example/", "v1.0.0 from file:///tmp/a%00b -> v1.0.0 from https://b.example/")]
    public void AChangeOfVersionOrRegistryIsDescribed(string? oldVersion, string oldSource, string version, string source, string? expected)
    {
        var before = oldVersion is null ? null : Entry(oldVersion, oldSource);

        Assert.Equal(expected, Entry(version, source).DescribeChange(before));

        static VelaPackageLockPackage Entry(string version, string source) => new("acme.math", version, "source-library", "registry", "", source, "^1.0.0");
    }

    [Fact]
    public void RegistryDependencyResolvesFromCacheAndLocksPortably()
    {
        var directory = CreateDirectory();
        var cacheRoot = CreateDirectory();
        var previous = Environment.GetEnvironmentVariable("VELA_CACHE_DIR");
        try
        {
            Environment.SetEnvironmentVariable("VELA_CACHE_DIR", cacheRoot);
            const string source = "https://registry.example/vela";
            var cached = new Vela.Packages.VelaPackageCache(cacheRoot)
                .ForRegistry(new Uri(source))
                .GetPackagePath("acme.math", "1.2.0");
            Directory.CreateDirectory(Path.Combine(cached, "src"));
            File.WriteAllText(Path.Combine(cached, "vela.toml"), "[package]\nname = \"acme.math\"\nversion = \"1.2.0\"\nkind = \"source-library\"\n");
            File.WriteAllText(Path.Combine(cached, "src", "lib.vela"), "fn answer() -> Int { return 42; }");

            // Registry dependencies may reuse only copies whose provenance names the declared source.
            File.WriteAllText(Path.Combine(cached, ".vela-verified"), source + "/");
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "src", "main.vela"), "include acme.math as math;\nfn main() -> Int { return math.answer(); }");
            File.WriteAllText(
                Path.Combine(directory, "vela.toml"),
                $"[package]\nname = \"demo\"\nversion = \"0.1.0\"\nkind = \"application\"\n\n[dependencies]\nacme.math = {{ version = \"^1.0.0\", source = \"{source}\" }}\n");

            var graph = VelaPackageResolver.Resolve(directory);

            Assert.Equal(["acme.math", "demo"], graph.BuildOrder.Select(static package => package.Name));
            using var document = JsonDocument.Parse(File.ReadAllText(graph.LockFilePath));
            Assert.Equal(2, document.RootElement.GetProperty("LockVersion").GetInt32());
            var entry = document.RootElement.GetProperty("Packages").EnumerateArray()
                .Single(package => package.GetProperty("Name").GetString() == "acme.math");
            Assert.Equal("registry", entry.GetProperty("Path").GetString());
            Assert.Equal(source, entry.GetProperty("Source").GetString());
            Assert.Equal("^1.0.0", entry.GetProperty("VersionRange").GetString());

            // Copies made by older versions have no recorded hash, only the archive beside them.
            Assert.False(entry.TryGetProperty("ArchiveHash", out _));
            var archive = new Vela.Packages.VelaPackageCache(cacheRoot).ForRegistry(new Uri(source)).GetArchivePath("acme.math", "1.2.0");
            _ = Vela.Packages.VelaDependencyArchive.Pack(cached, archive);
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
            _ = VelaPackageResolver.Resolve(directory);
            var locked = File.ReadAllText(graph.LockFilePath);
            Assert.Contains($"\"ArchiveHash\": \"{hash}\"", locked, StringComparison.Ordinal);

            File.WriteAllText(Path.Combine(cached, ".vela-archive"), new string('a', 64));
            var refusal = Assert.Throws<VelaPackageException>(() => VelaPackageResolver.Resolve(directory));
            Assert.Contains("vela package restore", refusal.Message, StringComparison.Ordinal);
            Assert.Equal(locked, File.ReadAllText(graph.LockFilePath));
            File.WriteAllText(Path.Combine(cached, ".vela-archive"), hash);
            _ = VelaPackageResolver.Resolve(directory);

            // The archive is still the one of the lock file, but somebody changed what was extracted from it.
            File.WriteAllText(Path.Combine(cached, "src", "lib.vela"), "fn answer() -> Int { return 43; }");
            refusal = Assert.Throws<VelaPackageException>(() => VelaPackageResolver.Resolve(directory));
            Assert.Contains("'acme.math' 1.2.0 in the package cache is not the one that was restored", refusal.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELA_CACHE_DIR", previous);
            Directory.Delete(directory, recursive: true);
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
