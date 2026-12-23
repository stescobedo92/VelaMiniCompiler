using System.IO.Compression;
using System.Xml.Linq;

internal sealed partial class PlatformBuild
{
    internal async Task<string> AndroidAsync(AppManifest app, string output, string name)
    {
        var tools = AndroidTools.Find();
        Directory.CreateDirectory(PathTo("assets"));
        Directory.CreateDirectory(PathTo("res/values"));
        await File.WriteAllTextAsync(PathTo("assets/app.json"), app.ToJson(), cancellation);
        var manifest = Template("AndroidManifest.xml").Replace("__PACKAGE__", app.Id, StringComparison.Ordinal);
        await File.WriteAllTextAsync(PathTo("AndroidManifest.xml"), manifest, cancellation);
        await File.WriteAllTextAsync(PathTo("res/values/strings.xml"), new XElement("resources", AndroidText("app_name", app.Title)).ToString(), cancellation);
        await RunAsync(tools.Aapt, ["compile", "--dir", "res", "-o", "resources.zip"]);
        await RunAsync(tools.Aapt, ["link", "-I", tools.AndroidJar, "--manifest", "AndroidManifest.xml", "-A", "assets", "resources.zip", "-o", "base.apk"]);

        await File.WriteAllTextAsync(PathTo("VelaActivity.java"), Template("VelaActivity.java"), cancellation);
        await CompileJavaAsync(tools, "VelaActivity.java");

        await File.WriteAllTextAsync(PathTo("bridge.c"), Template("bridge.c"), cancellation);
        var architectures = new[] { (Abi: "arm64-v8a", Triple: "aarch64"), (Abi: "x86_64", Triple: "x86_64") };
        foreach (var (abi, triple) in architectures)
        {
            await RunAsync(tools.Clang, ["--target=" + triple + "-linux-android24", "-O2", "-Wno-override-module", "-fPIC", "-shared",
                "-Wl,--no-undefined", "-Wl,-z,max-page-size=16384", "-Wl,-soname,libvela.so", "-Wl,-z,relro,-z,now", "-Wl,-s",
                "bridge.c", "module.ll", "-o", abi + ".so"]);
        }

        await using (var zip = await ZipFile.OpenAsync(PathTo("base.apk"), ZipArchiveMode.Update, cancellation))
        {
            zip.CreateEntryFromFile(PathTo("dex/classes.dex"), "classes.dex");
            foreach (var (abi, _) in architectures)
            {
                zip.CreateEntryFromFile(PathTo(abi + ".so"), $"lib/{abi}/libvela.so");
            }
        }

        return await SignAsync(tools, app.Id, output, name);
    }

    /// <summary>A text of the package. In these files a quote and a backslash have a meaning of their own.</summary>
    private static XElement AndroidText(string name, string text) => new("string", new XAttribute("name", name), new XAttribute("formatted", "false"),
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"");
}
