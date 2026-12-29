using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Backend;

/// <summary>Where an application of <c>vela.core.app</c> runs.</summary>
internal enum VelaAppPlatform
{
    /// <summary>In memory, for its tests.</summary>
    None,
    Web,
    Desktop,
    Android
}

/// <summary>Adds to the generated project the files that connect an application to its platform.</summary>
internal static class VelaAppProject
{
    private const string Icon = "vela-icon.png";
    private const string WindowsIcon = "vela-icon.ico";

    /// <summary>Writes the files next to the project, and returns a hash of them.</summary>
    /// <param name="directory">The folder of the generated project.</param>
    /// <param name="info">The description of the application.</param>
    /// <param name="platform">The platform.</param>
    /// <param name="files">The folder from which images are read, or <see langword="null"/> when they are next to the program.</param>
    internal static string Write(string directory, VelaAppInfo info, VelaAppPlatform platform, string? files)
    {
        if (platform is not (VelaAppPlatform.Desktop or VelaAppPlatform.Android))
        {
            return "";
        }

        var source = platform == VelaAppPlatform.Desktop ? DesktopSource(info, files) : AndroidSource;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Save("App.g.cs", Encoding.UTF8.GetBytes(source));
        if (platform == VelaAppPlatform.Desktop)
        {
            var icon = info.Icon ?? VelaAppIcon.Draw(info.Color, 256);
            Save(Icon, icon);
            Save(WindowsIcon, VelaAppIcon.ToIco(icon));
        }

        return Convert.ToHexString(hash.GetHashAndReset());

        void Save(string name, byte[] content)
        {
            hash.AppendData(content);
            var path = Path.Combine(directory, name);
            // MSBuild compiles again when the date of a file changes.
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
            {
                File.WriteAllBytes(path, content);
            }
        }
    }

    /// <summary>The settings of the project that belong to <paramref name="info"/>.</summary>
    internal static string Properties(VelaAppInfo info, VelaAppPlatform platform) => platform == VelaAppPlatform.Desktop
        ? $"<Version>{info.Version}</Version><AssemblyTitle>{Escape(info.Title)}</AssemblyTitle><Product>{Escape(info.Title)}</Product><ApplicationIcon>{WindowsIcon}</ApplicationIcon><IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>"
        : "";

    /// <summary>The items of the project that belong to an application.</summary>
    internal static string Items(VelaAppPlatform platform) => platform switch
    {
        VelaAppPlatform.Desktop => $"<ItemGroup><EmbeddedResource Include=\"{Icon}\" LogicalName=\"{Icon}\" /></ItemGroup>",
        VelaAppPlatform.Web => WebGlobalization,
        _ => ""
    };

    // The site has no language data. The runtime must know it, because it ends the process when it looks for the data and
    // finds none, for example to read the message of a failed request. The property InvariantGlobalization would do the
    // same, but the SDK then links the runtime again, and that needs the wasm-tools workload.
    private const string WebGlobalization = """
        <Target Name="VelaWithoutLanguageData" BeforeTargets="_GenerateRuntimeConfigurationFilesInputCache;PrepareForILLink">
          <ItemGroup>
            <RuntimeHostConfigurationOption Condition="'%(Identity)' == 'System.Globalization.Invariant'">
              <Value>true</Value>
            </RuntimeHostConfigurationOption>
          </ItemGroup>
        </Target>
        """;

    /// <summary>Writes a text that MSBuild reads as it is. MSBuild uses these characters for its own expressions and lists.</summary>
    private static string Escape(string text)
    {
        var literal = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            _ = character is '%' or '$' or '@' or '\'' or '(' or ')' or ';' or '?' or '*'
                ? literal.Append('%').Append(((int)character).ToString("X2", CultureInfo.InvariantCulture))
                : literal.Append(character);
        }

        return SecurityElement.Escape(literal.ToString())!;
    }

    private static string DesktopSource(VelaAppInfo info, string? files) => $$"""
        internal static class VelaAppStart
        {
            [System.Runtime.CompilerServices.ModuleInitializer]
            internal static void Start() => global::Vela.Ui.DesktopHost.Use(new global::Vela.Ui.DesktopAppInfo(
                "{{info.Id}}", "{{CSharpEmitter.EscapeText(info.Title)}}", "{{info.Color}}", "{{VelaAppIcon.TextColor(info.Color)}}",
                "{{VelaAppIcon.Readable(info.Color, VelaAppIcon.LightPage)}}", "{{VelaAppIcon.Readable(info.Color, VelaAppIcon.DarkSurface)}}",
                "{{info.BackLabel}}", {{(files is null ? "null" : $"\"{CSharpEmitter.EscapeText(files)}\"")}}));
        }
        """;

    // Java calls these functions by name. The names contain the package and the class of VelaActivity.java.
    private const string AndroidSource = """
        using System.Runtime.InteropServices;
        using Vela.App;

        internal static unsafe class VelaAppStart
        {
            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_start")]
            internal static nint Start(nint env, nint type, nint directory) => AndroidHost.Start(env, directory, static () => global::Vela.Generated.Program.Main([]));

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_handle")]
            internal static nint Handle(nint env, nint type, int id, int kind, nint text, int number) => AndroidHost.Handle(env, id, kind, text, number);

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_back")]
            internal static nint Back(nint env, nint type) => AndroidHost.Back(env);

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_runWork")]
            internal static nint RunWork(nint env, nint type) => AndroidHost.RunWork(env);

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_next")]
            internal static nint Next(nint env, nint type) => AndroidHost.Next(env);

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_respond")]
            internal static void Respond(nint env, nint type, int id, int status, nint body) => AndroidHost.Respond(env, id, status, body);

            [UnmanagedCallersOnly(EntryPoint = "Java_org_vela_app_VelaActivity_setOnline")]
            internal static void SetOnline(nint env, nint type, int isOnline) => AndroidHost.SetOnline(isOnline);
        }
        """;
}
