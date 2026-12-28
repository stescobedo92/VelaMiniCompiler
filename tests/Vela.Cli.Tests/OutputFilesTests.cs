using System.Diagnostics;
using System.Globalization;
using Xunit;

namespace Vela.Cli.Tests;

/// <summary>A command that only reads a project writes its results inside the working folder, whatever links the project has.</summary>
public sealed class OutputFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vela-output-").FullName;

    private string Project => Path.Combine(_root, "project");

    private string Other => Path.Combine(_root, "other");

    public OutputFilesTests()
    {
        Directory.CreateDirectory(Project);
        Directory.CreateDirectory(Other);
        File.WriteAllText(Path.Combine(Project, "shapes.vela"), "/// Returns one.\npublic fn one() -> Int { return 1; }\n");
        File.WriteAllText(Path.Combine(Other, "notes.txt"), "keep");
    }

    [Theory]
    [InlineData("docs/api/shapes.md", "notes.txt")]
    [InlineData("docs/api/index.md", "notes.txt")]
    [InlineData("docs/api/shapes.md", "missing.txt")]
    [InlineData("docs/api", "")]
    [InlineData("docs", "")]
    [InlineData("site", "", "--output", "site")]
    [InlineData("site/all.md", "notes.txt", "--output", "site/all.md")]
    public Task DocumentationStaysInTheProject(string link, string target, params string[] options) =>
        RefusesAsync(link, target, ["doc", "shapes.vela", .. options]);

    [Theory]
    [InlineData("target/portable/llvm/shapes.ll", "notes.txt")]
    [InlineData("target/portable/llvm/shapes.h", "notes.txt")]
    [InlineData("target", "")]
    public Task PortableModulesStayInTheProject(string link, string target) =>
        RefusesAsync(link, target, ["portable", "shapes.vela", "--target", "llvm"]);

    [Theory]
    [InlineData("out", "out")]
    [InlineData("out", "out/release")]
    public async Task PackagesStayInTheProject(string link, string output)
    {
        await File.WriteAllTextAsync(Path.Combine(Project, "vela.toml"), "[package]\nname = \"acme.shapes\"\nversion = \"1.0.0\"\nkind = \"source-library\"\n");
        Directory.CreateDirectory(Path.Combine(Project, "src"));
        File.Move(Path.Combine(Project, "shapes.vela"), Path.Combine(Project, "src", "lib.vela"));

        await RefusesAsync(link, "", ["package", "pack", ".", "--output", output]);
        var (code, message) = await RunAsync("package", "pack", ".", "--output", Path.Combine(_root, "packages"));
        Assert.True(code == 0 && Directory.EnumerateFiles(Path.Combine(_root, "packages")).Count() == 1, message);
    }

    [Fact]
    public async Task AnotherPathToTheWorkingFolderDoesNotChangeTheRule()
    {
        if (!TryCreateLink(Path.Combine(_root, "same"), Project))
        {
            return;
        }

        await RefusesAsync("docs", "", ["doc", "shapes.vela", "--output", Path.Combine(_root, "same", "docs", "api")]);
    }

    [Fact]
    public async Task TheLinksOfOtherFoldersBelongToTheUser()
    {
        var place = Path.Combine(_root, "place");
        var loop = Path.Combine(_root, "loop");
        if (!TryCreateLink(place, Other) || !TryCreateLink(loop, "loop"))
        {
            return;
        }

        foreach (var output in new[] { place, place + Path.DirectorySeparatorChar, Path.Combine(place, "api") })
        {
            var (code, message) = await RunAsync("doc", "shapes.vela", "--output", output);
            Assert.True(code == 0, message);
        }

        Assert.True(File.Exists(Path.Combine(Other, "shapes.md")) && File.Exists(Path.Combine(Other, "api", "shapes.md")));
        var (failed, reason) = await RunAsync("doc", "shapes.vela", "--output", Path.Combine(loop, "api"));
        Assert.True(failed == 2, reason);
        Assert.Contains("too many links", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrdinaryFilesAreReplaced()
    {
        var page = Path.Combine(Project, "docs", "api", "shapes.md");
        for (var i = 0; i < 2; i++)
        {
            var (code, output) = await RunAsync("doc", "shapes.vela");
            Assert.True(code == 0, output);
            Assert.Contains("Returns one.", await File.ReadAllTextAsync(page), StringComparison.Ordinal);
            await File.WriteAllTextAsync(page, "old");
        }

        // The user chose this place, which is not in the working folder.
        var (outside, message) = await RunAsync("doc", "shapes.vela", "--output", Path.Combine(Other, "api"));
        Assert.True(outside == 0 && File.Exists(Path.Combine(Other, "api", "shapes.md")), message);
    }

    [Fact]
    public async Task ACommandThatTheUserStopsDoesNotFinishItsFiles()
    {
        if (OperatingSystem.IsWindows())
        {
            // It has no pipes in folders and no signals.
            return;
        }

        // The module does not fit in a pipe, so the command waits in the middle of the first file until the test reads it.
        // This test needs the default action of SIGINT. A shell without job control ignores it in "dotnet test &".
        var folder = Directory.CreateDirectory(Path.Combine(Project, "target", "portable", "llvm")).FullName;
        var pipe = Path.Combine(folder, "large.ll");
        await File.WriteAllLinesAsync(Path.Combine(Project, "large.vela"),
            Enumerable.Range(0, 2000).Select(static i => $"public fn number{i}(value: Int) -> Int {{ return value + {i}; }}"));
        await RunToolAsync("mkfifo", pipe);

        using var process = Start("portable", "large.vela", "--target", "llvm");
        using (var reader = await Task.Run(() => File.OpenRead(pipe)).WaitAsync(TimeSpan.FromMinutes(1)))
        {
            Assert.NotEqual(-1, reader.ReadByte());
            await RunToolAsync("kill", "-INT", process.Id.ToString(CultureInfo.InvariantCulture));
            await Task.Delay(TimeSpan.FromSeconds(1));
            await reader.CopyToAsync(Stream.Null);
        }

        await process.WaitForExitAsync();
        Assert.Equal(130, process.ExitCode);
        Assert.False(File.Exists(Path.Combine(folder, "large.h")));
    }

    private static async Task RunToolAsync(string name, params string[] arguments)
    {
        using var tool = Process.Start(name, arguments);
        await tool.WaitForExitAsync();
        Assert.Equal(0, tool.ExitCode);
    }

    private async Task RefusesAsync(string link, string target, string[] arguments)
    {
        var path = Path.Combine(Project, link);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!TryCreateLink(path, Path.Combine(Other, target), folder: target.Length == 0))
        {
            return;
        }

        var (code, output) = await RunAsync(arguments);

        Assert.True(code == 2, output);
        Assert.Contains("is a link", output, StringComparison.Ordinal);
        Assert.Equal([Path.Combine(Other, "notes.txt")], Directory.EnumerateFileSystemEntries(Other));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(Other, "notes.txt")));
    }

    /// <summary>Creates a link, or returns false on a computer with Windows that does not let this account create it.</summary>
    private static bool TryCreateLink(string path, string target, bool folder = true)
    {
        try
        {
            _ = folder ? Directory.CreateSymbolicLink(path, target) : File.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("CI") is null
            && exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<(int Code, string Output)> RunAsync(params string[] arguments)
    {
        using var process = Start(arguments);
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), arguments)
        {
            WorkingDirectory = Project,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["VELA_HOME"] = Path.Combine(_root, "home");
        start.Environment["VELA_CACHE_DIR"] = Path.Combine(_root, "cache");
        return Process.Start(start)!;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
