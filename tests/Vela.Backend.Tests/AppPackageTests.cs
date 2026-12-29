using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The description of an application and the files that each platform gets from it.</summary>
public sealed class AppPackageTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vela-app-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string PathTo(string name) => Path.Combine(_folder.FullName, name);

    private VelaAppInfo Read(string json)
    {
        File.WriteAllText(PathTo("tasks.app.json"), json);
        return VelaAppInfo.Read(PathTo("tasks.app.json"), "tasks");
    }

    [Fact]
    public void AnApplicationWithoutADescriptionHasADefaultOne()
    {
        var info = VelaAppInfo.Read(PathTo("missing.app.json"), "My-app");
        Assert.Equal(("org.vela.my_app", "My-app", "1.0.0", 1_000_000), (info.Id, info.Title, info.Version, info.VersionCode));
        Assert.Equal("org.vela.app_7days", VelaAppInfo.Default("7days").Id);
    }

    [Fact]
    public void ADescriptionReplacesTheDefaults()
    {
        Directory.CreateDirectory(PathTo("images/small"));
        File.WriteAllText(PathTo("images/logo.png"), "a");
        File.WriteAllText(PathTo("images/small/logo.png"), "b");
        File.WriteAllBytes(PathTo("icon.png"), VelaAppIcon.Draw("#123456", 512));

        var info = Read("""{"id":"org.example.tasks","title":"Tareas \"&<b>","version":"1.4.12","color":"#A1B2C3","language":"es-PE","icon":"icon.png","assets":"images"}""");

        Assert.Equal(("org.example.tasks", "Tareas \"&<b>", 1_004_012, "#a1b2c3", "Volver"), (info.Id, info.Title, info.VersionCode, info.Color, info.BackLabel));
        Assert.NotNull(info.Icon);
        Assert.Equal(["images/logo.png", "images/small/logo.png"], info.Assets.Select(static file => file.Key));
        info.CopyFiles(PathTo("out"));
        Assert.Equal("b", File.ReadAllText(PathTo("out/images/small/logo.png")));
        var before = info.FilesFingerprint();
        File.WriteAllText(PathTo("images/logo.png"), "c");
        Assert.NotEqual(before, info.FilesFingerprint());
    }

    [Theory]
    [InlineData("[]", "It must be an object")]
    [InlineData("""{"id":"tasks"}""", "'id' must be")]
    [InlineData("""{"id":"org.Example"}""", "'id' must be")]
    [InlineData("""{"id":"org..tasks"}""", "'id' must be")]
    [InlineData("""{"title":" "}""", "'title' must have")]
    [InlineData("""{"title":"a\nb"}""", "'title' must have")]
    [InlineData("""{"version":"1.0"}""", "'version' must be")]
    [InlineData("""{"version":"1.0.1000"}""", "'version' must be")]
    [InlineData("""{"color":"red"}""", "'color' must have")]
    [InlineData("""{"color":"#12345g"}""", "'color' must have")]
    [InlineData("""{"language":"\"><b>"}""", "'language' must be")]
    [InlineData("""{"icon":"../icon.png"}""", "must be a file next to it")]
    [InlineData("""{"icon":"note.txt"}""", "must be a square PNG")]
    [InlineData("""{"assets":".."}""", "must be below the folder")]
    [InlineData("""{"assets":"bad"}""", "can only have letters")]
    [InlineData("""{"name":"x"}""", "There is no setting 'name'")]
    [InlineData("""{"id":1}""", "'id' must be a text")]
    [InlineData("""{"id":"org.a","id":"org.b"}""", "is not valid")]
    public void EachMistakeInADescriptionIsExplained(string json, string message)
    {
        File.WriteAllText(PathTo("note.txt"), "text");
        Directory.CreateDirectory(PathTo("bad"));
        File.WriteAllText(PathTo("bad/a b.png"), "");
        var error = Assert.Throws<InvalidDataException>(() => Read(json));
        Assert.StartsWith("tasks.app.json is not valid. ", error.Message, StringComparison.Ordinal);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#ffffff")]
    [InlineData("#000000")]
    [InlineData("#f2c14e")]
    [InlineData("#2456c8")]
    [InlineData("#808080")]
    public void TextsCanBeReadWithAnyColor(string color)
    {
        Assert.True(VelaAppIcon.Contrast(color, VelaAppIcon.TextColor(color)) >= 4.5);
        Assert.True(VelaAppIcon.Contrast(VelaAppIcon.LightPage, VelaAppIcon.Readable(color, VelaAppIcon.LightPage)) >= 4.5);
        Assert.True(VelaAppIcon.Contrast(VelaAppIcon.DarkSurface, VelaAppIcon.Readable(color, VelaAppIcon.DarkSurface)) >= 4.5);
    }

    [Fact]
    public void TheIconOfWindowsContainsTheImage()
    {
        var png = VelaAppIcon.Draw("#2456c8", 256);
        Assert.Equal((256, 256), (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))));
        var icon = VelaAppIcon.ToIco(png);
        Assert.Equal((1, 1), (icon[2], icon[4]));
        Assert.Equal(png.Length, BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(14)));
        Assert.Equal(png, icon[BinaryPrimitives.ReadInt32LittleEndian(icon.AsSpan(18))..]);
    }

    [Fact]
    public void TheSiteStoresEveryFileForUseWithoutAConnection()
    {
        Directory.CreateDirectory(PathTo("images"));
        File.WriteAllText(PathTo("images/logo.png"), "a");
        var info = Read("""{"id":"org.example.tasks","title":"A \"&<b>","assets":"images"}""");
        var site = Directory.CreateDirectory(PathTo("site")).FullName;
        VelaAppSite.Write(site, info, "const loader = 1;");

        var page = File.ReadAllText(Path.Combine(site, "index.html"));
        Assert.DoesNotContain("<b>", page, StringComparison.Ordinal);
        Assert.Contains("A &quot;&amp;&lt;b&gt;", page, StringComparison.Ordinal);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(site, "manifest.webmanifest")));
        Assert.Equal("A \"&<b>", manifest.RootElement.GetProperty("name").GetString());
        var worker = File.ReadAllText(Path.Combine(site, "vela-worker.js"));
        foreach (var file in new[] { "./", "images/logo.png", "vela-app.css", "vela-main.js", "icon-192.png", "manifest.webmanifest" })
        {
            Assert.Contains($"\"{file}\": \"sha256-", worker, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Directory.EnumerateFiles(site), static file => !file.EndsWith(".png", StringComparison.Ordinal)
            && File.ReadAllText(file) is var text && (text.Contains("__TITLE__", StringComparison.Ordinal) || text.Contains("__FILES__", StringComparison.Ordinal)
                || text.Contains("__CACHE__", StringComparison.Ordinal) || text.Contains("__STORAGE__", StringComparison.Ordinal) || text.Contains("ACCENT__", StringComparison.Ordinal)));
    }

    // The runtime ends the process when it looks for language data that the site does not have, so a failed request was enough
    // to stop the application.
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void LanguageDataIsRemovedOnlyWhenTheRuntimeDoesNotExpectIt(string isInvariant, bool isRemoved)
    {
        var framework = Directory.CreateDirectory(PathTo("site/_framework")).FullName;
        var data = Path.Combine(framework, "icudt_EFIGS.dat");
        File.WriteAllText(data, "");
        File.WriteAllText(Path.Combine(framework, "dotnet.js"), $"\"System.Globalization.Invariant\": {isInvariant},");
        var failure = Record.Exception(() => VelaAppSite.RemoveUnusedFiles(PathTo("site")));
        Assert.Equal(isRemoved, failure is null);
        Assert.Equal(!isRemoved, File.Exists(data));
        Assert.Contains("VelaWithoutLanguageData", VelaAppProject.Items(VelaAppPlatform.Web), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnchangedApplicationKeepsTheDatesOfItsFiles()
    {
        var info = VelaAppInfo.Default("tasks") with { Title = "Say \"hi\" \\ {0}" };
        var first = VelaAppProject.Write(_folder.FullName, info, VelaAppPlatform.Desktop, PathTo(""));
        Assert.Contains("\"Say \\\"hi\\\" \\\\ {0}\"", File.ReadAllText(PathTo("App.g.cs")), StringComparison.Ordinal);
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(PathTo("App.g.cs"), old);
        Assert.Equal(first, VelaAppProject.Write(_folder.FullName, info, VelaAppPlatform.Desktop, PathTo("")));
        Assert.Equal(old, File.GetLastWriteTimeUtc(PathTo("App.g.cs")));
        Assert.NotEqual(first, VelaAppProject.Write(_folder.FullName, info with { Color = "#101010" }, VelaAppPlatform.Desktop, PathTo("")));
        Assert.Equal("", VelaAppProject.Write(_folder.FullName, info, VelaAppPlatform.Web, null));
    }

    [Theory]
    [InlineData("Tasks", "Tasks")]
    [InlineData("100% $(HOME) @(a) %41;*?", "100%25 %24%28HOME%29 %40%28a%29 %2541%3B%2A%3F")]
    [InlineData("It's <b> & \"é\"", "It%27s &lt;b&gt; &amp; &quot;é&quot;")]
    public void TheProjectHasTheTitleAsItIs(string title, string expected)
    {
        var properties = VelaAppProject.Properties(VelaAppInfo.Default("tasks") with { Title = title }, VelaAppPlatform.Desktop);

        Assert.Contains($"<AssemblyTitle>{expected}</AssemblyTitle><Product>{expected}</Product>", properties, StringComparison.Ordinal);
    }

    /// <summary>Java finds each function by a name that both files have to spell in the same way.</summary>
    [Fact]
    public void TheAndroidFunctionsHaveTheNamesOfTheJavaClass()
    {
        VelaAppProject.Write(_folder.FullName, VelaAppInfo.Default("tasks"), VelaAppPlatform.Android, null);
        var source = File.ReadAllText(PathTo("App.g.cs"));
        foreach (var name in new[] { "start", "handle", "back", "runWork", "next", "respond", "setOnline" })
        {
            Assert.Contains($"\"Java_org_vela_app_VelaActivity_{name}\"", source, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("app.text(\"a\")", false, false)]
    [InlineData("app.image(\"images/logo.png\", \"Logo\")", false, false)]
    [InlineData("app.image(\"https://example.com/logo.png\", \"Logo\")", true, false)]
    [InlineData("app.image(state, \"Logo\")", true, false)]
    [InlineData("app.text(if app.is_online() { \"on\" } else { \"off\" })", false, true)]
    public void AnApplicationAsksOnlyForThePermissionsThatItUses(string view, bool usesNetwork, bool readsConnection)
    {
        var compilation = VelaCompiler.Compile(new SourceText(string.Create(CultureInfo.InvariantCulture, $$"""
            include vela.core.app as app;
            enum Action { Nothing }
            fn update(state: Text, action: Action) -> Text { return state; }
            fn view(state: Text) -> View<Action> { return {{view}}; }
            fn main() -> Int { return app.run("a", update, view); }
            """)));
        Assert.False(compilation.HasErrors, string.Join(", ", compilation.Diagnostics));
        Assert.Equal((usesNetwork, readsConnection), (compilation.AppUsesNetwork, compilation.AppReadsConnection));
    }
}
