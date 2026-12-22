using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal sealed partial class PlatformBuild
{
    internal async Task<string> AndroidAsync(AppManifest app, string output, string name)
    {
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
            ?? throw new InvalidDataException("Set ANDROID_HOME to an Android SDK with platform 35+, Build Tools and NDK.");
        var jdk = Environment.GetEnvironmentVariable("JAVA_HOME")
            ?? throw new InvalidDataException("Set JAVA_HOME to a JDK (tested with JDK 21).");
        var tools = LatestSdkDirectory(sdk, "build-tools");
        var platform = LatestSdkDirectory(sdk, "platforms", "android-");
        var androidJar = Path.Combine(platform, "android.jar");
        var ndk = Environment.GetEnvironmentVariable("ANDROID_NDK_HOME") ?? LatestSdkDirectory(sdk, "ndk");
        var host = OperatingSystem.IsWindows() ? "windows-x86_64" : OperatingSystem.IsMacOS() ? "darwin-x86_64" : "linux-x86_64";
        var compiler = Path.Combine(ndk, "toolchains", "llvm", "prebuilt", host, "bin", Tool("clang"));
        var java = Path.Combine(jdk, "bin", Tool("java"));
        var signer = Path.Combine(tools, "lib", "apksigner.jar");
        var aapt = Path.Combine(tools, Tool("aapt2"));

        Directory.CreateDirectory(PathTo("assets"));
        Directory.CreateDirectory(PathTo("res/values"));
        Directory.CreateDirectory(PathTo("classes"));
        Directory.CreateDirectory(PathTo("dex"));
        await File.WriteAllTextAsync(PathTo("assets/app.json"), JsonSerializer.Serialize(app), cancellation);
        var manifest = Template("AndroidManifest.xml").Replace("__PACKAGE__", app.Id, StringComparison.Ordinal);
        await File.WriteAllTextAsync(PathTo("AndroidManifest.xml"), manifest, cancellation);
        var label = app.Title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        var resources = new XElement("resources", new XElement("string", new XAttribute("name", "app_name"),
            new XAttribute("formatted", "false"), "\"" + label + "\""));
        await File.WriteAllTextAsync(PathTo("res/values/strings.xml"), resources.ToString(), cancellation);
        await RunAsync(aapt, ["compile", "--dir", "res", "-o", "resources.zip"]);
        await RunAsync(aapt, ["link", "-I", androidJar, "--manifest", "AndroidManifest.xml", "-A", "assets", "resources.zip", "-o", "base.apk"]);

        await File.WriteAllTextAsync(PathTo("VelaActivity.java"), Template("VelaActivity.java"), cancellation);
        await RunAsync(Path.Combine(jdk, "bin", Tool("javac")), ["--release", "8", "-encoding", "UTF-8", "-classpath", androidJar,
            "-d", "classes", "VelaActivity.java"]);
        await RunAsync(java, ["-cp", Path.Combine(tools, "lib", "d8.jar"), "com.android.tools.r8.D8",
            "--min-api", "24", "--lib", androidJar, "--output", "dex", "classes/org/vela/runtime/VelaActivity.class"]);

        await File.WriteAllTextAsync(PathTo("bridge.c"), Template("bridge.c"), cancellation);
        var architectures = new[] { (Abi: "arm64-v8a", Triple: "aarch64"), (Abi: "x86_64", Triple: "x86_64") };
        foreach (var (abi, triple) in architectures)
        {
            await RunAsync(compiler, ["--target=" + triple + "-linux-android24", "-O2", "-Wno-override-module", "-fPIC", "-shared",
                "-Wl,--no-undefined", "-Wl,-z,max-page-size=16384", "-Wl,-soname,libvela.so", "-Wl,-z,relro,-z,now", "-Wl,-s",
                "bridge.c", "module.ll", "-o", abi + ".so"]);
        }

        using (var zip = ZipFile.Open(PathTo("base.apk"), ZipArchiveMode.Update))
        {
            zip.CreateEntryFromFile(PathTo("dex/classes.dex"), "classes.dex");
            foreach (var (abi, _) in architectures)
            {
                zip.CreateEntryFromFile(PathTo(abi + ".so"), $"lib/{abi}/libvela.so");
            }
        }

        await RunAsync(Path.Combine(tools, Tool("zipalign")), ["-f", "4", "base.apk", "unsigned.apk"]);
        // Never reuse the developer's credentials. The aligned APK can be signed separately with a stable release key.
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await RunAsync(Path.Combine(jdk, "bin", Tool("keytool")), ["-genkeypair", "-alias", "vela-test", "-keyalg", "RSA",
            "-keysize", "2048", "-validity", "90", "-dname", "CN=Vela Local Test", "-keystore", "test.p12",
            "-storetype", "PKCS12", "-storepass:env", "VELA_APK_PASSWORD"], password);
        await RunAsync(java, ["-jar", signer, "sign", "--ks", "test.p12", "--ks-pass", "env:VELA_APK_PASSWORD",
            "--out", "test.apk", "unsigned.apk"], password);
        await RunAsync(java, ["-jar", signer, "verify", "test.apk"]);
        Publish("unsigned.apk", output, name + "-unsigned.apk");
        return Publish("test.apk", output, name + "-test.apk");

        static string Tool(string file) => OperatingSystem.IsWindows() ? file + ".exe" : file;
    }

    private static string LatestSdkDirectory(string sdk, string component, string prefix = "")
    {
        var root = Path.Combine(sdk, component);
        return Directory.EnumerateDirectories(root)
            .Select(path => (Path: path, Name: Path.GetFileName(path)))
            .Where(x => x.Name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(x => (x.Path, Number: x.Name[prefix.Length..]))
            .Select(x => (x.Path, Version: Version.TryParse(x.Number.Contains('.', StringComparison.Ordinal) ? x.Number : x.Number + ".0",
                out var version) ? version : null))
            .Where(x => x.Version is not null && (component != "platforms" || x.Version.Major >= 35))
            .OrderByDescending(x => x.Version)
            .FirstOrDefault().Path ?? throw new InvalidDataException($"Missing Android SDK component in {root}.");
    }
}
