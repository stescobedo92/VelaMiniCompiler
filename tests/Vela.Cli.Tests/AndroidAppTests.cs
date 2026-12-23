using System.Xml.Linq;
using Vela.Backend;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class AndroidAppTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    [Theory]
    [InlineData(false, false, "")]
    [InlineData(true, false, "INTERNET")]
    [InlineData(true, true, "INTERNET,ACCESS_NETWORK_STATE")]
    public void TheManifestHasOnlyThePermissionsInUse(bool usesNetwork, bool readsConnection, string expected)
    {
        var info = VelaAppInfo.Default("tasks") with { Version = "2.3.4" };
        var manifest = PlatformBuild.Manifest(info, usesNetwork, readsConnection);
        Assert.Equal(expected, string.Join(',', manifest.Elements("uses-permission").Select(static item => item.Attribute(Android + "name")!.Value["android.permission.".Length..])));
        Assert.Equal(("org.vela.tasks", "2003004", "2.3.4"),
            (manifest.Attribute("package")!.Value, manifest.Attribute(Android + "versionCode")!.Value, manifest.Attribute(Android + "versionName")!.Value));
        Assert.Equal(usesNetwork, manifest.Element("application")!.Attribute(Android + "networkSecurityConfig") is not null);
        Assert.Equal("false", manifest.Element("application")!.Attribute(Android + "allowBackup")!.Value);
    }

    [Fact]
    public void OnlyTheComputerOfTheDeveloperCanBeReachedWithoutEncryption()
    {
        var rules = PlatformBuild.NetworkRules();
        Assert.Equal("false", rules.Element("base-config")!.Attribute("cleartextTrafficPermitted")!.Value);
        var exception = Assert.Single(rules.Elements("domain-config"));
        Assert.Equal(["localhost", "127.0.0.1", "10.0.2.2"], exception.Elements("domain").Select(static domain => domain.Value));
        Assert.All(exception.Elements("domain"), static domain => Assert.Null(domain.Attribute("includeSubdomains")));
    }

    [Fact]
    public void TheTitleStaysLiteral()
    {
        var info = VelaAppInfo.Default("tasks") with { Title = "@It's \"A\" \\ <b>" };
        var name = PlatformBuild.Theme(info, isDark: false).Elements("string").Single();
        Assert.Equal("\"@It's \\\"A\\\" \\\\ <b>\"", name.Value);
        Assert.Empty(PlatformBuild.Theme(info, isDark: true).Elements("string"));
    }
}
