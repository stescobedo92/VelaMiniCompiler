using System.Text.Json;
using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class PlatformManifestTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"id":"org.test","title":"t","actions":[],"fields":["a"]}""")]
    [InlineData("""{"id":"org.test","title":"t","actions":[null],"fields":["a"]}""")]
    [InlineData("""{"id":"org.test","title":"t\nx","actions":["x"],"fields":["a"]}""")]
    [InlineData("""{"id":"org.test/../x","title":"t","actions":["x"],"fields":["a"]}""")]
    [InlineData("""{"id":"org..test","title":"t","actions":["x"],"fields":["a"]}""")]
    public void MalformedApplicationContractsFailBeforeRunningTools(string json)
    {
        Assert.Throws<InvalidDataException>(() => AppManifest.Parse(json));
    }

    [Fact]
    public void RejectsUnknownFields()
    {
        Assert.Throws<JsonException>(() => AppManifest.Parse("""{"id":"org.test","script":"run"}"""));
    }

    [Fact]
    public void ManifestLabelsStayLiteralAndDesktopUsesSta()
    {
        var manifest = AppManifest.Parse("""
            {"id":"org.test","title":"Café \"Ok\"","fields":["$ {a} \\ €"],"actions":["</script>","A & B"]}
            """);
        var source = manifest.DesktopSource("""
            public fn initial() -> Int { return 2; }
            public fn update(s: Int, a: Int) -> Int { return s + a; }
            public fn view(s: Int, n: Int) -> Int { return s - n; }
            """);
        var app = VelaCompiler.Compile(new SourceText(source));
        Assert.False(app.HasErrors, string.Join(", ", app.Diagnostics));
        Assert.True(app.RequiresGui);
        Assert.Contains("[System.STAThread]", app.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("</script>", JsonSerializer.Serialize(manifest), StringComparison.Ordinal);
    }
}
