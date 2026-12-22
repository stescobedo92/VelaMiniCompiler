using System.Text.Json;

internal sealed partial class PlatformBuild
{
    internal async Task<string> WebAsync(AppManifest app, string output, string name)
    {
        await RunAsync(ResolveClang(), ["-Oz", "-Wno-override-module", "--target=wasm32-unknown-unknown", "-nostdlib",
            "-Wl,--no-entry", "-Wl,--strip-all", "-Wl,--export=vela_initial", "-Wl,--export=vela_update",
            "-Wl,--export=vela_view", "module.ll", "-o", "module.wasm"]);
        var site = Path.Combine(output, name + ".web");
        // JSON's default HTML escaping keeps manifest values out of markup and executable source.
        var template = Template("index.html");
        var metadata = JsonSerializer.Serialize(app);
        string Render(string encoded) => template.Replace("__VELA_EMBEDDED__", encoded, StringComparison.Ordinal)
            .Replace("__VELA_MANIFEST__", metadata, StringComparison.Ordinal);
        var offline = Render(Convert.ToBase64String(await File.ReadAllBytesAsync(PathTo("module.wasm"), cancellation)));
        await File.WriteAllTextAsync(PathTo("offline.html"), offline, cancellation);
        await File.WriteAllTextAsync(PathTo("index.html"), Render(""), cancellation);
        Publish("offline.html", site, "offline.html");
        Publish("module.wasm", site, "app.wasm");
        return Publish("index.html", site, "index.html");
    }
}
