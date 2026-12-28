using System.Diagnostics;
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

        var (_, words) = await StartAsync(Path.Combine(target, OperatingSystem.IsWindows() ? "main.exe" : "main"));
        Assert.Equal("tasks", words.Trim());
    }

    private static Task<(int Code, string Output)> RunAsync(params string[] arguments) =>
        StartAsync(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), arguments);

    private static async Task<(int Code, string Output)> StartAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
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
