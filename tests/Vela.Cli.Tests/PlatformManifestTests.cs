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
        var json = manifest.ToJson();
        Assert.DoesNotContain("</script>", json, StringComparison.Ordinal);
        var restored = AppManifest.Parse(json);
        Assert.Equal(manifest.Title, restored.Title);
        Assert.Equal(manifest.Fields, restored.Fields);
        Assert.Equal(manifest.Actions, restored.Actions);
    }

    [Fact]
    public void GeneratedMetadataPreservesTimingReportsAndVerificationFlags()
    {
        var limits = new Vela.Backend.Portable.RealtimeAnalysis(8, 2, 512, 16);
        using var avr = JsonDocument.Parse(JsonSerializer.Serialize(new AvrTimingReport(limits), PlatformJsonContext.Default.AvrTimingReport));
        Assert.Equal(160000, avr.RootElement.GetProperty("PeriodCycles").GetInt32());
        Assert.Equal(8, avr.RootElement.GetProperty("Analysis").GetProperty("ExpandedNodes").GetInt32());
        Assert.False(avr.RootElement.GetProperty("HardwareVerified").GetBoolean());

        var guest = new GuestTimingReport(11932, 8, 2, 512, 16);
        using var report = JsonDocument.Parse(JsonSerializer.Serialize(guest, PlatformJsonContext.Default.GuestTimingReport));
        Assert.Equal(11932, report.RootElement.GetProperty("PeriodCounts").GetInt32());
        Assert.Equal(8, report.RootElement.GetProperty("ExpandedNodes").GetInt32());
        Assert.False(report.RootElement.GetProperty("WcetVerified").GetBoolean());
    }
}
