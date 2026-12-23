using System.IO.Compression;
using System.Xml.Linq;
using Vela.Backend;

internal sealed partial class PlatformBuild
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    /// <summary>Packages an application of <c>vela.core.app</c>.</summary>
    /// <param name="tools">The programs of Android.</param>
    /// <param name="app">The description of the application.</param>
    /// <param name="libraries">The compiled program for each processor.</param>
    /// <param name="usesNetwork">Whether the program sends requests or shows images of the network.</param>
    /// <param name="readsConnection">Whether the program asks if there is a connection.</param>
    /// <param name="output">The folder of the packages.</param>
    /// <param name="name">The start of their names.</param>
    internal async Task<string> AndroidAppAsync(AndroidTools tools, VelaAppInfo app, IReadOnlyList<(string Abi, string Path)> libraries,
        bool usesNetwork, bool readsConnection, string output, string name)
    {
        foreach (var directory in new[] { "assets", "res/values", "res/values-night", "res/mipmap-xxxhdpi", "res/mipmap-anydpi-v26", "res/xml" })
        {
            Directory.CreateDirectory(PathTo(directory));
        }

        app.CopyFiles(PathTo("assets"));
        await File.WriteAllBytesAsync(PathTo("res/mipmap-xxxhdpi/icon_image.png"), app.Icon ?? VelaAppIcon.Draw(app.Color, 432), cancellation);
        await SaveAsync("AndroidManifest.xml", Manifest(app, usesNetwork, readsConnection));
        await SaveAsync("res/values/values.xml", Theme(app, isDark: false));
        await SaveAsync("res/values-night/values.xml", Theme(app, isDark: true));
        // The system shows 72 of the 108 parts of the icon, so the whole image takes that space.
        await SaveAsync("res/mipmap-anydpi-v26/icon.xml", new XElement("adaptive-icon", new XAttribute(XNamespace.Xmlns + "android", Android),
            new XElement("background", new XAttribute(Android + "drawable", "@color/icon")),
            new XElement("foreground", new XElement("inset", new XAttribute(Android + "drawable", "@mipmap/icon_image"), new XAttribute(Android + "inset", "16.67%")))));
        await SaveAsync("res/xml/network.xml", NetworkRules());
        File.Copy(PathTo("res/mipmap-xxxhdpi/icon_image.png"), PathTo("res/mipmap-xxxhdpi/icon.png"));

        await RunAsync(tools.Aapt, ["compile", "--dir", "res", "-o", "resources.zip"]);
        await RunAsync(tools.Aapt, ["link", "-I", tools.AndroidJar, "--manifest", "AndroidManifest.xml", "-A", "assets", "--auto-add-overlay", "resources.zip", "-o", "base.apk"]);

        await File.WriteAllTextAsync(PathTo("VelaActivity.java"), Template("AppActivity.java")
            .Replace("__COLOR__", app.Color, StringComparison.Ordinal)
            .Replace("__ON_COLOR__", VelaAppIcon.TextColor(app.Color), StringComparison.Ordinal)
            .Replace("__LIGHT_ACCENT__", VelaAppIcon.Readable(app.Color, VelaAppIcon.LightPage), StringComparison.Ordinal)
            .Replace("__DARK_ACCENT__", VelaAppIcon.Readable(app.Color, VelaAppIcon.DarkSurface), StringComparison.Ordinal)
            .Replace("__BACK__", app.BackLabel, StringComparison.Ordinal), cancellation);
        await CompileJavaAsync(tools, "VelaActivity.java");

        await using (var zip = await ZipFile.OpenAsync(PathTo("base.apk"), ZipArchiveMode.Update, cancellation))
        {
            zip.CreateEntryFromFile(PathTo("dex/classes.dex"), "classes.dex");
            foreach (var (abi, path) in libraries)
            {
                zip.CreateEntryFromFile(path, $"lib/{abi}/libapp.so", CompressionLevel.SmallestSize);
            }
        }

        return await SignAsync(tools, app.Id, output, name);

        Task SaveAsync(string file, XElement content) => File.WriteAllTextAsync(PathTo(file), content.ToString(), cancellation);
    }

    /// <summary>
    /// Refuses connections without encryption. Android 9 and later do it by default, and Android 7 and 8 need the rule. A server
    /// on the computer of the developer is the exception.
    /// </summary>
    internal static XElement NetworkRules() => new("network-security-config",
        new XElement("base-config", new XAttribute("cleartextTrafficPermitted", "false")),
        new XElement("domain-config", new XAttribute("cleartextTrafficPermitted", "true"),
            new XElement("domain", "localhost"), new XElement("domain", "127.0.0.1"), new XElement("domain", "10.0.2.2")));

    internal static XElement Manifest(VelaAppInfo app, bool usesNetwork, bool readsConnection)
    {
        return new XElement("manifest", new XAttribute(XNamespace.Xmlns + "android", Android), new XAttribute("package", app.Id),
            Of("versionCode", Math.Max(1, app.VersionCode)), Of("versionName", app.Version),
            new XElement("uses-sdk", Of("minSdkVersion", 24), Of("targetSdkVersion", 35)),
            usesNetwork ? Permission("INTERNET") : null,
            readsConnection ? Permission("ACCESS_NETWORK_STATE") : null,
            new XElement("application", Of("label", "@string/app_name"), Of("icon", "@mipmap/icon"), Of("theme", "@style/App"), Of("allowBackup", "false"),
                Of("extractNativeLibs", "true"), Of("supportsRtl", "true"), Of("enableOnBackInvokedCallback", "true"),
                usesNetwork ? Of("networkSecurityConfig", "@xml/network") : null,
                new XElement("activity", Of("name", "org.vela.app.VelaActivity"), Of("exported", "true"), Of("windowSoftInputMode", "adjustResize|stateHidden"),
                    // The state lives in the program, and the widgets measure themselves again.
                    Of("configChanges", "orientation|screenSize|smallestScreenSize|screenLayout|keyboard|keyboardHidden|navigation|locale|layoutDirection"),
                    new XElement("intent-filter",
                        new XElement("action", Of("name", "android.intent.action.MAIN")),
                        new XElement("category", Of("name", "android.intent.category.LAUNCHER"))))));

        static XAttribute Of(string name, object value) => new(Android + name, value);

        static XElement Permission(string name) => new("uses-permission", Of("name", "android.permission." + name));
    }

    internal static XElement Theme(VelaAppInfo app, bool isDark)
    {
        var page = isDark ? VelaAppIcon.DarkPage : VelaAppIcon.LightPage;
        var bars = isDark ? "false" : "true";
        return new XElement("resources",
            isDark ? null : AndroidText("app_name", app.Title),
            isDark ? null : new XElement("color", new XAttribute("name", "icon"), app.Color),
            new XElement("color", new XAttribute("name", "page"), page),
            new XElement("style", new XAttribute("name", "App"),
                new XAttribute("parent", "@android:style/Theme.Material." + (isDark ? "NoActionBar" : "Light.NoActionBar")),
                Item("colorPrimary", app.Color), Item("colorAccent", VelaAppIcon.Readable(app.Color, isDark ? VelaAppIcon.DarkSurface : VelaAppIcon.LightPage)),
                Item("windowBackground", "@color/page"), Item("statusBarColor", "@android:color/transparent"),
                Item("navigationBarColor", isDark ? page : "#ff000000"), Item("windowLightStatusBar", bars)));

        static XElement Item(string name, string value) => new("item", new XAttribute("name", "android:" + name), value);
    }
}
