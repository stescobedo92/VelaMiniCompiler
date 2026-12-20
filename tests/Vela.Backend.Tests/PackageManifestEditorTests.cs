using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class PackageManifestEditorTests
{
    [Fact]
    public void AddUpdateAndRemoveRegistryDependencyPreservesOtherLines()
    {
        var directory = CreateDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "src", "main.vela"), "fn main() -> Void { }");
            var manifestPath = Path.Combine(directory, "vela.toml");
            File.WriteAllText(
                manifestPath,
                "# application manifest\n[package]\nname = \"demo\"\nversion = \"0.1.0\"\nkind = \"application\"\n");

            Assert.True(VelaPackageManifestEditor.AddOrUpdateRegistryDependency(
                directory, "acme.math", "^1.0.0", "file:///tmp/registry"));
            var added = File.ReadAllText(manifestPath);
            Assert.StartsWith("# application manifest", added, StringComparison.Ordinal);
            Assert.Contains("acme.math = { version = \"^1.0.0\", source = \"file:///tmp/registry\" }", added, StringComparison.Ordinal);
            var dependency = Assert.Single(VelaPackageResolver.LoadManifest(directory).Dependencies);
            Assert.Equal("^1.0.0", dependency.VersionRange);

            Assert.False(VelaPackageManifestEditor.AddOrUpdateRegistryDependency(
                directory, "acme.math", "^1.0.0", "file:///tmp/registry"));
            Assert.True(VelaPackageManifestEditor.AddOrUpdateRegistryDependency(
                directory, "acme.math", "^2.0.0", "file:///tmp/registry"));
            Assert.Contains("\"^2.0.0\"", File.ReadAllText(manifestPath), StringComparison.Ordinal);

            Assert.True(VelaPackageManifestEditor.RemoveDependency(directory, "acme.math"));
            Assert.Empty(VelaPackageResolver.LoadManifest(directory).Dependencies);
            Assert.False(VelaPackageManifestEditor.RemoveDependency(directory, "acme.math"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AddRegistryDependencyRejectsExistingLocalPath()
    {
        var directory = CreateDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            Directory.CreateDirectory(Path.Combine(directory, "local", "src"));
            File.WriteAllText(Path.Combine(directory, "src", "main.vela"), "fn main() -> Void { }");
            File.WriteAllText(Path.Combine(directory, "local", "vela.toml"), "[package]\nname = \"acme.math\"\nversion = \"0.1.0\"\nkind = \"source-library\"\n");
            File.WriteAllText(Path.Combine(directory, "local", "src", "lib.vela"), "fn ok() -> Bool { return true; }");
            File.WriteAllText(
                Path.Combine(directory, "vela.toml"),
                "[package]\nname = \"demo\"\nversion = \"0.1.0\"\nkind = \"application\"\n\n[dependencies]\nacme.math = { path = \"local\" }\n");

            var exception = Assert.Throws<VelaPackageException>(() =>
                VelaPackageManifestEditor.AddOrUpdateRegistryDependency(directory, "acme.math", "^1.0.0", null));
            Assert.Contains("local path", exception.Message, StringComparison.Ordinal);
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
