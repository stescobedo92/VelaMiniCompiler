using System.Diagnostics;
using Xunit;

namespace Vela.Cli.Tests;

/// <summary>The runtime projects belong to the compiler, so only the place of the compiler decides which ones it uses.</summary>
public sealed class RuntimeLookupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vela-runtime-").FullName;

    /// <summary>The compiler is alone in its folder, like the standalone executable of a release.</summary>
    [Theory]
    [InlineData("compiler")]
    [InlineData("work/tools")]
    public async Task ACompilerWithoutItsRuntimeSaysSo(string place)
    {
        var compiler = Directory.CreateDirectory(Path.Combine(_root, place)).FullName;
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            File.Copy(file, Path.Combine(compiler, Path.GetFileName(file)));
        }

        // The user works in a folder with projects of the same names.
        var working = Path.Combine(_root, "work");
        foreach (var name in new[] { "Vela.Runtime", "Vela.Http.Runtime" })
        {
            var project = Directory.CreateDirectory(Path.Combine(working, "src", name)).FullName;
            await File.WriteAllTextAsync(Path.Combine(project, name + ".csproj"), "<Project />");
        }

        var start = new ProcessStartInfo(Path.Combine(compiler, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), ["doctor"])
        {
            WorkingDirectory = working,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["VELA_HOME"] = Path.Combine(_root, "home");
        start.Environment["VELA_CACHE_DIR"] = Path.Combine(_root, "cache");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == 2, output);
        Assert.Contains("Reinstall Vela", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Vela.Runtime.csproj", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Vela.Cli/bin/Release/net10.0", true)]
    [InlineData("src/Vela.Cli/bin/Release/net10.0/linux-x64/publish", true)]
    [InlineData("tests/Vela.Cli.Tests/bin/Debug/net10.0", true)]
    [InlineData("artifacts/bin/Vela.Cli/release", true)]
    [InlineData("artifacts/bin/Vela.Cli.Tests/debug", true)]
    [InlineData("bin", false)]
    [InlineData("tools/vela/bin", false)]
    [InlineData("src/tool/bin", false)]
    [InlineData("artifacts/bin/tool/release", false)]
    [InlineData("src/Vela.Cli/publish", false)]
    [InlineData("downloads", false)]
    public void OnlyADevelopmentBuildUsesTheRepository(string place, bool expected)
    {
        var repository = Path.Combine(_root, "bin", "repository");
        Assert.Equal(expected ? Path.Combine(repository, "src") : null, VelaCommandLine.FindRepositorySources(Path.Combine(repository, place) + Path.DirectorySeparatorChar));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows can still be reading the program that just ran.
        }
    }
}
