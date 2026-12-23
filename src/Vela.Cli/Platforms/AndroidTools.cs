using System.Security.Cryptography;
using Vela.Backend;

/// <summary>The programs of the Android SDK, the NDK and the JDK that build a package.</summary>
internal sealed record AndroidTools(string BuildTools, string AndroidJar, string Compilers, string Jdk)
{
    internal string Aapt => Path.Combine(BuildTools, Tool("aapt2"));

    internal string Zipalign => Path.Combine(BuildTools, Tool("zipalign"));

    internal string D8 => Path.Combine(BuildTools, "lib", "d8.jar");

    internal string Signer => Path.Combine(BuildTools, "lib", "apksigner.jar");

    internal string Clang => Path.Combine(Compilers, Tool("clang"));

    internal string Java(string name) => Path.Combine(Jdk, "bin", Tool(name));

    internal static AndroidTools Find()
    {
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
            ?? throw new InvalidDataException("Set ANDROID_HOME to an Android SDK with platform 35+, Build Tools and NDK.");
        var jdk = Environment.GetEnvironmentVariable("JAVA_HOME")
            ?? throw new InvalidDataException("Set JAVA_HOME to a JDK (tested with JDK 21).");
        var ndk = Environment.GetEnvironmentVariable("ANDROID_NDK_HOME") ?? LatestSdkDirectory(sdk, "ndk");
        var host = OperatingSystem.IsWindows() ? "windows-x86_64" : OperatingSystem.IsMacOS() ? "darwin-x86_64" : "linux-x86_64";
        return new AndroidTools(LatestSdkDirectory(sdk, "build-tools"), Path.Combine(LatestSdkDirectory(sdk, "platforms", "android-"), "android.jar"),
            Path.Combine(ndk, "toolchains", "llvm", "prebuilt", host, "bin"), jdk);
    }

    private static string Tool(string file) => OperatingSystem.IsWindows() ? file + ".exe" : file;

    private static string LatestSdkDirectory(string sdk, string component, string prefix = "")
    {
        var root = Path.Combine(sdk, component);
        return (Directory.Exists(root) ? Directory.EnumerateDirectories(root) : [])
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

internal sealed partial class PlatformBuild
{
    /// <summary>Compiles one Java file to <c>dex/classes.dex</c>.</summary>
    private async Task CompileJavaAsync(AndroidTools tools, string file)
    {
        Directory.CreateDirectory(PathTo("classes"));
        Directory.CreateDirectory(PathTo("dex"));
        await RunAsync(tools.Java("javac"), ["--release", "8", "-Xlint:-options", "-encoding", "UTF-8", "-classpath", tools.AndroidJar, "-d", "classes", file]);
        var classes = Directory.EnumerateFiles(PathTo("classes"), "*.class", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        await RunAsync(tools.Java("java"), ["-cp", tools.D8, "com.android.tools.r8.D8", "--release", "--min-api", "24", "--lib", tools.AndroidJar, "--output", "dex", .. classes]);
    }

    /// <summary>
    /// Publishes <c>base.apk</c> twice: without a signature, for the key of its author, and with a test key. The test key is
    /// created on this computer and kept with the build cache, because Android updates only a package with the same key.
    /// </summary>
    private async Task<string> SignAsync(AndroidTools tools, string id, string output, string name)
    {
        await RunAsync(tools.Zipalign, ["-f", "4", "base.apk", "unsigned.apk"]);
        var directory = Directory.CreateDirectory(Path.Combine(VelaBuildService.CacheDirectory, "android", id)).FullName;
        var (store, secret) = (Path.Combine(directory, "test.p12"), Path.Combine(directory, "test.key"));
        if (!File.Exists(store) || !File.Exists(secret))
        {
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.Delete(store);
            await RunAsync(tools.Java("keytool"), ["-genkeypair", "-alias", "vela-test", "-keyalg", "RSA", "-keysize", "2048", "-validity", "3650",
                "-dname", "CN=Vela Local Test", "-keystore", store, "-storetype", "PKCS12", "-storepass:env", "VELA_APK_PASSWORD"], password);
            await File.WriteAllTextAsync(secret, password, cancellation);
        }

        await RunAsync(tools.Java("java"), ["-jar", tools.Signer, "sign", "--ks", store, "--ks-pass", "env:VELA_APK_PASSWORD", "--out", "test.apk", "unsigned.apk"],
            await File.ReadAllTextAsync(secret, cancellation));
        await RunAsync(tools.Java("java"), ["-jar", tools.Signer, "verify", "test.apk"]);
        Publish("unsigned.apk", output, name + "-unsigned.apk");
        return Publish("test.apk", output, name + "-test.apk");
    }
}
