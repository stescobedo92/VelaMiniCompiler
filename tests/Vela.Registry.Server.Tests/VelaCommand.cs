using System.Diagnostics;
using Xunit;

namespace Vela.Registry.Server.Tests;

/// <summary>A user's computer: its own <c>~/.vela</c>, projects and environment, where the real <c>vela</c> command runs.</summary>
internal sealed class VelaCommand(string root) : IDisposable
{
    private static readonly string Repository = FindRepository();
    private static readonly string Executable = FindExecutable();

    public string Root { get; } = root;

    public string Home => Path.Combine(Root, "home");

    public string CachePath => Path.Combine(Home, "cache");

    public Dictionary<string, string> Environment { get; } = [];

    /// <summary>Gets or sets what commands read from standard input.</summary>
    public string Input { get; set; } = string.Empty;

    public static string RepositoryPath(params ReadOnlySpan<string> path) =>
        Path.GetFullPath(Path.Combine([Repository, .. path]));

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Vela.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Unable to locate the Vela repository root.");
    }

    private static string FindExecutable()
    {
        // With --artifacts-path, the two projects are siblings under bin and share the same configuration.
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        return output.Parent!.Name == "Vela.Registry.Server.Tests"
            ? Path.Combine(output.Parent.Parent!.FullName, "Vela.Cli", output.Name, "vela.dll")
            : RepositoryPath("src", "Vela.Cli", "bin", output.Parent.Name, "net10.0", "vela.dll");
    }

    public static VelaCommand Create() => new(Directory.CreateTempSubdirectory("vela-user-").FullName);

    /// <summary>Creates a package and returns its directory.</summary>
    public string CreateProject(string name, string kind, string source, string dependencies = "", string manifest = "", string version = "1.0.0")
    {
        var directory = Path.Combine(Root, "projects", name + "-" + version);
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(
            Path.Combine(directory, "vela.toml"),
            $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"{kind}\"\n{manifest}\n[dependencies]\n{dependencies}\n");
        File.WriteAllText(Path.Combine(directory, "src", kind == "application" ? "main.vela" : "lib.vela"), source);
        return directory;
    }

    public async Task<string> SucceedAsync(params string[] arguments)
    {
        var (exitCode, output) = await RunAsync(arguments);
        Assert.True(exitCode == 0, $"vela {string.Join(' ', arguments)}: exit code {exitCode}\n{output}");
        return output;
    }

    /// <summary>Runs a command that must report an error, for which the command line uses exit code 2.</summary>
    public async Task<string> FailAsync(params string[] arguments)
    {
        var (exitCode, output) = await RunAsync(arguments);
        Assert.True(exitCode == 2, $"vela {string.Join(' ', arguments)}: exit code {exitCode}\n{output}");
        return output;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private async Task<(int ExitCode, string Output)> RunAsync(string[] arguments)
    {
        var start = new ProcessStartInfo(System.Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet")
        {
            WorkingDirectory = Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Executable);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Settings of the developer's own shell must not decide what these tests do.
        foreach (var name in start.Environment.Keys.Where(static name => name.StartsWith("VELA_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        start.Environment["VELA_HOME"] = Home;
        start.Environment["NO_COLOR"] = "1";
        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(Input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        // The console wraps long lines; the tests look for sentences.
        return (process.ExitCode, string.Join(' ', (await output + await error).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }
}
