using System.Diagnostics;
using System.Text.Json;
using Vela.Backend;
using Vela.Backend.Capabilities;

internal static partial class VelaCommandLine
{
    private static async Task<int> DoctorAsync(VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var runtime = FindRuntimeProject();
        renderer.Detail("Runtime", runtime);
        try
        {
            _ = VelaCapabilityCatalog.LoadDefault(runtime);
        }
        catch (VelaCapabilityException error)
        {
            return Fail(renderer, error.Message);
        }

        renderer.Detail("Catalog", "signature verified");
        var adapters = new (string Name, string? Project)[]
        {
            ("HTTP", FindHttpRuntimeProject()), ("UI", FindUiRuntimeProject()),
            ("gRPC", FindGrpcRuntimeProject()), ("SQLite", FindSqliteRuntimeProject()),
            ("PostgreSQL", FindPostgresRuntimeProject()),
            ("DuckDB", FindAdapterRuntimeProject("duckdb-runtime", "Vela.DuckDb.Runtime")),
            ("YAML", FindAdapterRuntimeProject("yaml-runtime", "Vela.Yaml.Runtime")),
            ("App", FindAdapterRuntimeProject("app-runtime", "Vela.App.Runtime"))
        };
        foreach (var (name, project) in adapters)
        {
            renderer.Detail(name, project ?? "missing");
        }

        var start = new ProcessStartInfo(VelaTools.Dotnet(), "--version")
        {
            WorkingDirectory = Path.GetDirectoryName(runtime)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return Fail(renderer, "Could not start dotnet.");
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            renderer.Detail("SDK", output.Trim());
            if (process.ExitCode != 0 || !output.Trim().StartsWith("10.", StringComparison.Ordinal))
            {
                return Fail(renderer, "Install the .NET 10 SDK selected by Vela's global.json.");
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Fail(renderer, "dotnet is unavailable. Check your PATH and .NET SDK installation.");
        }

        if (adapters.Any(static a => a.Project is null))
        {
            return Fail(renderer, "Missing adapter projects. Reinstall Vela.");
        }

        var host = BuildTargetResolver.Resolve(BuildTargetResolver.Auto);
        var linker = await VelaNativeLinker.FindAsync(host.Architecture, cancellationToken);
        renderer.Detail("Linker", linker ?? "missing");
        return linker is null ? Fail(renderer, VelaNativeLinker.MissingMessage(host.OperatingSystem, host.Architecture)) : 0;
    }

    private static async Task<int> WorkspaceAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        if (options.SubCommand is not ("check" or "test" or "build") || options.OutputDirectory is not null)
        {
            return Fail(renderer, "Use vela workspace <check|test|build> [directory]. Members use separate output directories.");
        }

        var original = Directory.GetCurrentDirectory();
        var root = Path.GetFullPath(options.InputPath ?? original);
        var path = Path.Combine(root, "vela.workspace.json");
        if (!File.Exists(path))
        {
            return Fail(renderer, $"Workspace manifest '{path}' was not found.");
        }

        try
        {
            var members = ReadMembers(root, path);
            var failures = 0;
            foreach (var member in members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.SetCurrentDirectory(member.RootDirectory);
                renderer.Status("Workspace", member.Name);
                var command = options with { InputPath = member.RootDirectory, Command = options.SubCommand, SubCommand = null };
                var code = command.Command switch
                {
                    "test" => await RunTestsAsync(command, renderer, cancellationToken),
                    "build" => await BuildAsync(command, renderer, cancellationToken),
                    _ => Check(command, renderer)
                };
                if (code != 0)
                {
                    failures++;
                }
            }

            renderer.Detail("Workspace", $"{members.Count} member(s), {failures} failed");
            return failures == 0 ? 0 : 1;
        }
        catch (JsonException error)
        {
            return Fail(renderer, $"Invalid workspace manifest: {error.Message}");
        }
        finally
        {
            Directory.SetCurrentDirectory(original);
        }
    }

    private static List<VelaPackageManifest> ReadMembers(string root, string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath), new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("members", out var members) || members.ValueKind != JsonValueKind.Array ||
            members.GetArrayLength() == 0 || document.RootElement.EnumerateObject().Any(static p => p.Name != "members"))
        {
            throw new VelaPackageException("Expected a nonempty 'members' array of relative package directories.");
        }

        var result = new List<VelaPackageManifest>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in members.EnumerateArray())
        {
            var member = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
            if (string.IsNullOrWhiteSpace(member) || Path.IsPathRooted(member) || member.Contains('\\') || member.Contains(':'))
            {
                throw new VelaPackageException("Workspace members must be relative paths using '/'.");
            }

            var directory = root;
            foreach (var part in member.Split('/'))
            {
                directory = Path.Combine(directory, part);
                if (part is "" or "." or ".." || !Directory.Exists(directory) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new VelaPackageException($"Invalid workspace member '{member}'.");
                }
            }

            var path = Path.Combine(directory, "vela.toml");
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new VelaPackageException($"Missing or linked manifest in '{member}'.");
            }

            var package = VelaPackageResolver.LoadManifest(path);
            if (!names.Add(package.Name))
            {
                throw new VelaPackageException($"Duplicate workspace package '{package.Name}'.");
            }

            result.Add(package);
        }

        return result;
    }
}
