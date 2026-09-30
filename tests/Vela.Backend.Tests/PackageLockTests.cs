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

    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
