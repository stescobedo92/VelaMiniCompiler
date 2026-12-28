using System.Diagnostics;
using System.Runtime.Versioning;
using Xunit;

namespace Vela.Cli.Tests;

/// <summary>The compiler starts its tools from the folders of <c>PATH</c>, whatever folder the user works in.</summary>
public sealed class ToolLookupTests : IDisposable
{
    private const string Marker = "tool of the working folder";
    private readonly string _root = Directory.CreateTempSubdirectory("vela-tools-").FullName;

    [Fact]
    public async Task DoctorReportsTheSdkOfThePath()
    {
        var expected = await RunAsync(Folder("empty"), [], "doctor");
        Assert.Matches(@"SDK\s+10\.", expected.Output);

        var working = Folder("work");
        AddTool(working, "dotnet");
        Assert.Equal(expected, await RunAsync(working, [], "doctor"));
    }

    [Fact]
    public async Task ARunUsesTheSdkOfThePath()
    {
        var program = Path.Combine(Folder("program"), "main.vela");
        await File.WriteAllTextAsync(program, "print(\"from the program\");\n");
        var working = Folder("work");
        AddTool(working, "dotnet");

        var (code, output) = await RunAsync(working, [], "run", program);

        Assert.True(code == 0, output);
        Assert.Contains("from the program", output, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildDoesNotChangeTheWorkloadsOfTheSdk()
    {
        if (OperatingSystem.IsWindows())
        {
            // The test needs an SDK that writes its environment, and a script cannot be one there.
            return;
        }

        var program = Path.Combine(Folder("program"), "main.vela");
        await File.WriteAllTextAsync(program, "print(\"from the program\");\n");
        var environment = Path.Combine(Folder("tools"), "environment");
        AddScript(Path.Combine(Folder("tools"), "dotnet"), $"env > '{environment}'; exit 1");

        var (code, output) = await RunAsync(Folder("work"),
            [("PATH", Folder("tools") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")), ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "false"), ("DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK", "false")],
            "run", program);

        Assert.True(code != 0 && File.Exists(environment), output);
        var lines = await File.ReadAllLinesAsync(environment);
        Assert.Contains("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true", lines);
        Assert.Contains("DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK=true", lines);
    }

    [Fact]
    public async Task WithoutTheSdkTheCommandSaysWhatIsMissing()
    {
        var working = Folder("work");
        AddTool(working, "dotnet");

        // An empty entry and a relative one mean the working folder in some shells.
        var path = string.Join(Path.PathSeparator, "", ".", Folder("empty"));
        var (code, output) = await RunAsync(working, [("PATH", path)], "doctor");

        Assert.True(code == 2, output);
        Assert.Contains("dotnet is unavailable", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChosenCompilerWithoutAFolderComesFromThePath()
    {
        var working = Folder("work");
        AddTool(working, "vela-test-clang");
        await File.WriteAllTextAsync(Path.Combine(working, "add.vela"), "public fn add(a: Int, b: Int) -> Int { return a + b; }\n");

        var (code, output) = await RunAsync(working, [("VELA_CLANG", "vela-test-clang")], "portable", "add.vela", "--target", "object");

        Assert.True(code == 2, output);
        Assert.Contains("VELA_CLANG names 'vela-test-clang'", output, StringComparison.Ordinal);

        AddTool(Folder("tools"), "vela-test-clang");
        (_, output) = await RunAsync(working, [("VELA_CLANG", "vela-test-clang"), ("PATH", Folder("tools"))], "portable", "add.vela", "--target", "object");
        Assert.DoesNotContain("VELA_CLANG names", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheUsualCompilerComesFromThePath()
    {
        if (OperatingSystem.IsWindows())
        {
            // There the compiler also looks where LLVM and Visual Studio install Clang.
            return;
        }

        var working = Folder("work");
        AddTool(working, "clang");
        await File.WriteAllTextAsync(Path.Combine(working, "add.vela"), "public fn add(a: Int, b: Int) -> Int { return a + b; }\n");

        var (code, output) = await RunAsync(working, [("PATH", Folder("empty")), ("VELA_CLANG", "")], "portable", "add.vela", "--target", "object");

        Assert.True(code == 2, output);
        Assert.Contains("Install Clang", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vela-test-lld", "VELA_LLD names 'vela-test-lld'")]
    [InlineData("", "Install ld.lld")]
    public async Task TheLinkerOfAKernelComesFromThePath(string chosen, string message)
    {
        if (OperatingSystem.IsWindows())
        {
            // The test needs a compiler that succeeds without work, and a script cannot be one there.
            return;
        }

        var working = Folder("work");
        AddTool(working, "ld.lld");
        AddTool(working, "vela-test-lld");
        AddTool(Folder("tools"), "clang");
        await File.WriteAllTextAsync(Path.Combine(working, "kernel.vela"), await File.ReadAllTextAsync(Path.Combine(Repository(), "examples", "platforms", "serial.vela")));

        var (code, output) = await RunAsync(working, [("PATH", Folder("tools")), ("VELA_LLD", chosen)], "build", "kernel.vela", "--target", "kernel-x86");

        Assert.True(code == 2, output);
        Assert.Contains(message, output, StringComparison.Ordinal);
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Vela.slnx")))
        {
            directory = directory.Parent!;
        }

        return directory.FullName;
    }

    /// <summary>Creates a program that does nothing useful, and that Windows can also start.</summary>
    private static void AddTool(string folder, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(folder, name + ".exe"));
            return;
        }

        AddScript(Path.Combine(folder, name), $"echo '{Marker}'");
    }

    [UnsupportedOSPlatform("windows")]
    private static void AddScript(string path, string command)
    {
        File.WriteAllText(path, $"#!/bin/sh\n{command}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int Code, string Output)> RunAsync(string working, (string Name, string Value)[] environment, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), arguments)
        {
            WorkingDirectory = working,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["VELA_HOME"] = Path.Combine(_root, "home");
        start.Environment["VELA_CACHE_DIR"] = Path.Combine(_root, "cache");
        start.Environment["VELA_BUILD_DIR"] = Path.Combine(_root, "build");
        if (Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            // The compiler itself needs the runtime that this test uses, also when PATH does not have it.
            start.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(File.ResolveLinkTarget(host, returnFinalTarget: true)?.FullName ?? host);
        }

        foreach (var (name, value) in environment)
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
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows can still be reading the program that just ran.
        }
    }
}
