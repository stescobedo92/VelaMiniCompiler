using System.Diagnostics;
using System.IO.Compression;
using Vela.Backend;
using Xunit;

namespace Vela.Cli.Tests;

/// <summary>Runs the compiler on a program with a NuGet package, which writes and reads the lock files of the project.</summary>
public sealed class NuGetLockTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vela-nuget-lock-").FullName;

    public NuGetLockTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "src"));
        File.WriteAllText(Path.Combine(_folder, "vela.toml"),
            "[package]\nname = \"words\"\nversion = \"0.1.0\"\nkind = \"application\"\n\n[nuget]\nHumanizer.Core = { version = \"2.14.1\" }\n");
        File.WriteAllText(Path.Combine(_folder, "src", "main.vela"),
            "include vela.core.nuget as nuget;\nprint(nuget.call<Text>(\"Humanizer.Core\", \"Humanizer.InflectorExtensions.Pluralize\", \"task\", true));\n");
    }

    private string General => Path.Combine(_folder, "vela.nuget.lock.json");

    private string ForThisComputer => Path.Combine(_folder, $"vela.nuget.{BuildTargetResolver.Resolve(BuildTargetResolver.Auto).RuntimeIdentifier}.lock.json");

    [Fact]
    public async Task TheFirstRunCreatesTheLockAndTheNextOnesEnforceIt()
    {
        var (code, output) = await RunAsync("run", _folder, "--locked");
        Assert.True(code != 0 && !File.Exists(General), output);

        (code, output) = await RunAsync("check", _folder);
        Assert.True(code == 0 && !File.Exists(General), output);

        // A command that only looks at a project leaves its files alone.
        var packages = Path.Combine(_folder, "vela.lock");
        Assert.False(File.Exists(packages));

        // CI starts from the files of the repository.
        (code, output) = await RunAsync("package", "restore", _folder);
        Assert.True(code == 0 && File.Exists(packages), output);
        (code, output) = await RunAsync("run", _folder, "--locked");
        Assert.True(code != 0 && !File.Exists(General), output);
        Assert.Contains("vela.nuget.lock.json", output, StringComparison.Ordinal);
        Assert.Contains("--locked", output, StringComparison.Ordinal);

        (code, output) = await RunAsync("run", _folder);
        Assert.True(code == 0, output);
        Assert.Contains("tasks", output, StringComparison.Ordinal);
        Assert.Contains("Created", output, StringComparison.Ordinal);
        var written = await File.ReadAllTextAsync(General);
        Assert.Contains("2.14.1", written, StringComparison.Ordinal);

        (code, output) = await RunAsync("run", _folder, "--locked");
        Assert.True(code == 0, output);
        Assert.DoesNotContain("Created", output, StringComparison.Ordinal);

        var changed = written.Replace("2.14.1", "2.14.0", StringComparison.Ordinal);
        await File.WriteAllTextAsync(General, changed);
        (code, output) = await RunAsync("run", _folder);
        Assert.True(code != 0, output);
        Assert.Contains("NU1004", output, StringComparison.Ordinal);
        Assert.Contains("vela nuget-lock", output, StringComparison.Ordinal);
        Assert.Equal(changed, await File.ReadAllTextAsync(General));
    }

    [Fact]
    public async Task ASingleFileUsesTheLockOfItsTarget()
    {
        // Another lock used to turn the missing one into an error.
        await File.WriteAllTextAsync(General, "{}");
        var target = Path.Combine(_folder, "target");
        var (code, output) = await RunAsync("build", _folder, "--mode", "single-file", "--output", target);
        Assert.True(code == 0 && File.Exists(ForThisComputer), output);

        var (_, words) = await StartAsync(Path.Combine(target, OperatingSystem.IsWindows() ? "main.exe" : "main"), []);
        Assert.Equal("tasks", words.Trim());
    }

    [Fact]
    public async Task AnAnalyzerOfAPackageDoesNotRun()
    {
        // The compiler of C# fails if it receives one of these analyzers, because they are not assemblies.
        var feed = Directory.CreateDirectory(Path.Combine(_folder, "feed")).FullName;
        CreatePackage(feed, "Vela.Test.Inner", string.Empty);
        CreatePackage(feed, "Vela.Test.Outer", "<dependency id=\"Vela.Test.Inner\" version=\"1.0.0\" />");

        await File.WriteAllTextAsync(Path.Combine(_folder, "vela.toml"),
            "[package]\nname = \"words\"\nversion = \"0.1.0\"\nkind = \"application\"\n\n[nuget]\nVela.Test.Outer = { version = \"1.0.0\" }\n");
        await File.WriteAllTextAsync(Path.Combine(_folder, "src", "main.vela"), "print(\"tasks\");\n");

        var (code, output) = await StartAsync(Vela, ["run", _folder], new Dictionary<string, string?>
        {
            ["RestoreAdditionalProjectSources"] = feed,
            ["VELA_BUILD_DIR"] = Path.Combine(_folder, "work"),
            ["NUGET_PACKAGES"] = Path.Combine(_folder, "packages"),
            ["NUGET_FALLBACK_PACKAGES"] = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages")
        });

        Assert.True(code == 0, output);
        Assert.True(File.Exists(Path.Combine(_folder, "packages", "vela.test.inner", "1.0.0", "analyzers", "dotnet", "cs", "Vela.Test.Inner.dll")), output);
    }

    [Fact]
    public async Task TheSettingsAboveTheBuildFolderDoNotCount()
    {
        // NuGet stops at these settings if it reads them.
        await File.WriteAllTextAsync(Path.Combine(_folder, "NuGet.Config"), "injected");
        var program = Path.Combine(_folder, "alone.vela");
        await File.WriteAllTextAsync(program, "print(\"alone\");\n");

        var (code, output) = await StartAsync(Vela, ["run", program], new Dictionary<string, string?>
        {
            ["VELA_BUILD_DIR"] = Path.Combine(_folder, "work")
        });

        Assert.True(code == 0, output);
        Assert.Contains("alone", output, StringComparison.Ordinal);
    }

    private static void CreatePackage(string feed, string id, string dependency)
    {
        using var archive = ZipFile.Open(Path.Combine(feed, $"{id}.1.0.0.nupkg"), ZipArchiveMode.Create);
        Write($"{id}.nuspec", $"<package><metadata><id>{id}</id><version>1.0.0</version><authors>Vela</authors><description>Test</description><dependencies><group targetFramework=\"net10.0\">{dependency}</group></dependencies></metadata></package>");
        Write($"analyzers/dotnet/cs/{id}.dll", "This is not an assembly.");
        archive.CreateEntryFromFile(typeof(VelaPackageException).Assembly.Location, $"lib/net10.0/{id}.dll");

        void Write(string name, string text)
        {
            using var entry = new StreamWriter(archive.CreateEntry(name).Open());
            entry.Write(text);
        }
    }

    private static string Vela => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela");

    private static Task<(int Code, string Output)> RunAsync(params string[] arguments) =>
        StartAsync(Vela, arguments);

    private static async Task<(int Code, string Output)> StartAsync(string program, string[] arguments, Dictionary<string, string?>? environment = null)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (name, value) in environment ?? [])
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows can still be reading the program that just ran.
        }
    }
}
