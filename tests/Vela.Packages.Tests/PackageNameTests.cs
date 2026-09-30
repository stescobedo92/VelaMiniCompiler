using Xunit;

namespace Vela.Packages.Tests;

public sealed class PackageNameTests
{
    [Theory]
    [InlineData("acme.demo")]
    [InlineData("A")]
    [InlineData("a-b_c.d9")]
    [InlineData("console")]
    [InlineData("com10")]
    [InlineData("nullable")]
    public void IsValid_AcceptsPortableNames(string name)
    {
        Assert.True(VelaPackageName.IsValid(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../evil")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("1abc")]
    [InlineData("_abc")]
    [InlineData("a..b")]
    [InlineData("demo.")]
    [InlineData("acme/demo")]
    [InlineData("acme\\demo")]
    [InlineData("acme:demo")]
    [InlineData("acme demo")]
    [InlineData("acmé")]
    [InlineData("con")]
    [InlineData("NUL.lib")]
    [InlineData("com1")]
    [InlineData("Lpt9.demo")]
    public void IsValid_RejectsUnsafeNames(string name)
    {
        Assert.False(VelaPackageName.IsValid(name));
    }

    [Fact]
    public void IsValid_EnforcesMaximumLength()
    {
        Assert.True(VelaPackageName.IsValid(new string('a', VelaPackageName.MaxLength)));
        Assert.False(VelaPackageName.IsValid(new string('a', VelaPackageName.MaxLength + 1)));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("10.20.30-beta.1+build.5", true)]
    [InlineData("", false)]
    [InlineData("v1.0.0", false)]
    [InlineData("../1.0.0", false)]
    [InlineData("1..0", false)]
    [InlineData("1.0.0.", false)]
    [InlineData("1.0.0/x", false)]
    [InlineData("1.0.0\\x", false)]
    public void IsValidVersion_AcceptsOnlySafeVersionSegments(string version, bool expected)
    {
        Assert.Equal(expected, VelaPackageName.IsValidVersion(version));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("")]
    [InlineData("9lives")]
    [InlineData("acme..demo")]
    public async Task RestoreAsync_RejectsInvalidNamesBeforeAnyRequest(string name)
    {
        var root = TestRegistry.CreateTempDirectory();
        using var handler = new FakeRegistryHandler(new Dictionary<string, byte[]>());
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root), handler);

        if (name.Length == 0)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => client.RestoreAsync(name, "1.0.0", "https://registry.example/"));
        }
        else
        {
            var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(name, "1.0.0", "https://registry.example/"));
            Assert.Contains("Package name", error.Message, StringComparison.Ordinal);
        }

        Assert.Empty(handler.RequestedUris);
        TestRegistry.DeleteDirectory(root);
    }

    [Fact]
    public async Task RestoreAsync_RejectsTooLongNameForFileRegistry()
    {
        var root = TestRegistry.CreateTempDirectory();
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(root, "cache")), TestRegistry.Options(root));

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => client.RestoreAsync(new string('a', 129), "1.0.0", new Uri(root).AbsoluteUri));
        Assert.Contains("Package name", error.Message, StringComparison.Ordinal);
        TestRegistry.DeleteDirectory(root);
    }

    [Theory]
    [InlineData("..", "1.0.0")]
    [InlineData("../../outside", "1.0.0")]
    [InlineData("acme", "..")]
    [InlineData("acme", "../../outside")]
    [InlineData("acme", "1.0.0/../../x")]
    public void Cache_RejectsNamesAndVersionsThatEscapeTheCache(string name, string version)
    {
        var root = TestRegistry.CreateTempDirectory();
        var cache = new VelaPackageCache(Path.Combine(root, "cache"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "vela.toml"), "[package]\nname = \"acme\"\nversion = \"1.0.0\"\n");
        var sentinel = Path.Combine(root, "sentinel.txt");
        File.WriteAllText(sentinel, "keep");

        Assert.Throws<ArgumentException>(() => cache.GetPackagePath(name, version));
        Assert.Throws<ArgumentException>(() => cache.GetArchivePath(name, version));
        Assert.Throws<ArgumentException>(() => cache.HasExtracted(name, version));
        Assert.Throws<ArgumentException>(() => cache.StoreExtracted(name, version, source));

        Assert.True(File.Exists(sentinel));
        Assert.False(Directory.Exists(Path.Combine(root, "cache")));
        TestRegistry.DeleteDirectory(root);
    }

    [Fact]
    public void StoreExtracted_ReplacesAnExistingCopyWithoutLeavingStagingDirectories()
    {
        var root = TestRegistry.CreateTempDirectory();
        var cache = new VelaPackageCache(Path.Combine(root, "cache"));
        var first = WritePackageTree(Path.Combine(root, "first"), "first", "stale.vela");
        var second = WritePackageTree(Path.Combine(root, "second"), "second", "fresh.vela");

        cache.StoreExtracted("acme", "1.0.0", first);
        var path = cache.StoreExtracted("acme", "1.0.0", second);

        Assert.Equal(cache.GetPackagePath("acme", "1.0.0"), path);
        Assert.Equal("second", File.ReadAllText(Path.Combine(path, "src", "lib.vela")));
        Assert.False(File.Exists(Path.Combine(path, "src", "stale.vela")));
        Assert.True(File.Exists(Path.Combine(path, "src", "fresh.vela")));
        Assert.Equal(path, Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(path)!)));
        TestRegistry.DeleteDirectory(root);
    }

    [Fact]
    public void StoreExtracted_NeverTrustsAVerificationMarkerFromTheSourceTree()
    {
        var root = TestRegistry.CreateTempDirectory();
        var cache = new VelaPackageCache(Path.Combine(root, "cache"));
        var source = WritePackageTree(Path.Combine(root, "source"), "forged", "lib2.vela");
        File.WriteAllText(Path.Combine(source, VelaPackageCache.VerifiedMarkerFileName), "https://registry.example/vela/");

        cache.StoreExtracted("acme", "1.0.0", source);
        Assert.Null(cache.ReadVerifiedSource("acme", "1.0.0"));

        cache.StoreExtracted("acme", "1.0.0", source, verifiedSource: "https://registry.example/vela/");
        Assert.Equal("https://registry.example/vela/", cache.ReadVerifiedSource("acme", "1.0.0"));
        TestRegistry.DeleteDirectory(root);
    }

    private static string WritePackageTree(string directory, string body, string extraFile)
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "vela.toml"), "[package]\nname = \"acme\"\nversion = \"1.0.0\"\n");
        File.WriteAllText(Path.Combine(directory, "src", "lib.vela"), body);
        File.WriteAllText(Path.Combine(directory, "src", extraFile), body);
        return directory;
    }
}
