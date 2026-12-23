using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Backend;

/// <summary>Writes the page around an application of <c>vela.core.app</c>, which can be installed and works without a connection.</summary>
internal static class VelaAppSite
{
    /// <summary>The published files that a browser never asks for.</summary>
    private static readonly string[] Unused = ["*.map", "*.symbols", "icudt*", "dotnet.diagnostics*"];

    /// <summary>What decides the content of the page, for the fingerprint of a build.</summary>
    internal static string Fingerprint(VelaAppInfo info) => string.Join('\n',
        info.Id, info.Title, info.Version, info.Color, info.Language,
        info.Icon is null ? "" : Convert.ToHexString(SHA256.HashData(info.Icon)), info.FilesFingerprint(),
        Resource("app.html"), Resource("app.css"), Resource("app.js"), Resource("app-worker.js"));

    /// <exception cref="InvalidDataException">The runtime expects the language data that this method removes.</exception>
    internal static void RemoveUnusedFiles(string directory)
    {
        var framework = Path.Combine(directory, "_framework");
        if (!File.ReadAllText(Path.Combine(framework, "dotnet.js")).Contains("\"System.Globalization.Invariant\": true", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The .NET SDK did not turn off the language data of the web application.");
        }

        foreach (var file in Unused.SelectMany(pattern => Directory.EnumerateFiles(framework, pattern)).ToArray())
        {
            File.Delete(file);
        }
    }

    /// <param name="directory">The published site, whose modules are already packed.</param>
    /// <param name="info">The description of the application.</param>
    /// <param name="loader">The script that unpacks the modules.</param>
    internal static void Write(string directory, VelaAppInfo info, string loader)
    {
        info.CopyFiles(directory);
        Save("index.html", Resource("app.html").Replace("__LANGUAGE__", info.Language, StringComparison.Ordinal)
            .Replace("__COLOR__", info.Color, StringComparison.Ordinal)
            .Replace("__TITLE__", WebUtility.HtmlEncode(info.Title), StringComparison.Ordinal));
        Save("vela-app.css", Resource("app.css").Replace("__COLOR__", info.Color, StringComparison.Ordinal)
            .Replace("__ON_COLOR__", VelaAppIcon.TextColor(info.Color), StringComparison.Ordinal)
            .Replace("__LIGHT_ACCENT__", VelaAppIcon.Readable(info.Color, VelaAppIcon.LightPage), StringComparison.Ordinal)
            .Replace("__DARK_ACCENT__", VelaAppIcon.Readable(info.Color, VelaAppIcon.DarkSurface), StringComparison.Ordinal));
        var script = Resource("app.js").Replace("__STORAGE__", $"vela:{info.Id}:", StringComparison.Ordinal)
            .Replace("__BACK__", info.BackLabel, StringComparison.Ordinal)
            .Replace("__FAILED__", info.IsSpanish ? "No se pudo abrir la aplicación." : "The application did not start.", StringComparison.Ordinal);
        const string Anchor = "/** Stores the application";
        Save("vela-main.js", script.Insert(script.IndexOf(Anchor, StringComparison.Ordinal), loader + "\n\n"));
        File.WriteAllBytes(Path.Combine(directory, "icon-512.png"), info.Icon ?? VelaAppIcon.Draw(info.Color, 512));
        File.WriteAllBytes(Path.Combine(directory, "icon-192.png"), info.Icon ?? VelaAppIcon.Draw(info.Color, 192));
        Save("manifest.webmanifest", Manifest(info));

        using var files = new MemoryStream();
        using (var json = new Utf8JsonWriter(files, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var name = Path.GetRelativePath(directory, path).Replace('\\', '/');
                json.WriteString(name == "index.html" ? "./" : name, "sha256-" + Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(path))));
            }

            json.WriteEndObject();
        }

        Save("vela-worker.js", Resource("app-worker.js").Replace("__CACHE__", $"vela:{info.Id}", StringComparison.Ordinal)
            .Replace("__FILES__", Encoding.UTF8.GetString(files.ToArray()), StringComparison.Ordinal));

        void Save(string name, string text) => File.WriteAllText(Path.Combine(directory, name), text.ReplaceLineEndings("\n"));
    }

    private static string Manifest(VelaAppInfo info)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("id", "./");
            json.WriteString("name", info.Title);
            json.WriteString("short_name", info.Title);
            json.WriteString("lang", info.Language);
            json.WriteString("start_url", "./");
            json.WriteString("scope", "./");
            json.WriteString("display", "standalone");
            json.WriteString("theme_color", info.Color);
            json.WriteString("background_color", info.Color);
            json.WriteStartArray("icons");
            // A given icon can reach the border, so only the one that is drawn here may be cut by the system.
            foreach (var side in info.Icon is null ? [192, 512] : (int[])[512])
            {
                json.WriteStartObject();
                json.WriteString("src", $"icon-{side}.png");
                json.WriteString("sizes", info.Icon is null ? $"{side}x{side}" : "any");
                json.WriteString("type", "image/png");
                json.WriteString("purpose", info.Icon is null ? "any maskable" : "any");
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string Resource(string name)
    {
        using var stream = typeof(VelaAppSite).Assembly.GetManifestResourceStream("Vela.Web." + name)
            ?? throw new InvalidOperationException($"Missing web resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
