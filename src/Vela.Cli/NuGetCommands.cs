using Vela.Backend;

internal static partial class VelaCommandLine
{
    private static string ManagedLockPath(VelaPackageGraph package, string? target, bool native)
    {
        if (target is not null && !BuildTargetResolver.KnownRuntimeIdentifiers.Contains(target, StringComparer.Ordinal))
        {
            throw new VelaPackageException("Use a documented runtime identifier for the NuGet lock.");
        }

        var suffix = native ? ".aot" : "";
        return Path.Combine(package.Root.RootDirectory, target is null ? "vela.nuget.lock.json" : $"vela.nuget.{target}{suffix}.lock.json");
    }

    private const string StaleNuGetLockMessage =
        "The NuGet lock of this target does not match the program or the .NET SDK. If you expect that change, run 'vela nuget-lock' with the same --target and --mode, and review the new file.";

    /// <summary>Tells whether the SDK refused the lock file.</summary>
    private static bool IsStaleNuGetLock(string output) => output.Contains("NU1004", StringComparison.Ordinal);

    /// <summary>Adds the NuGet lock of a target to a program, and creates the file the first time unless <c>--locked</c> forbids it.</summary>
    private static async Task<VelaCompilation> LockNuGetAsync(VelaCompilation compilation, VelaPackageGraph? package, string? target, bool native,
        CommandOptions options, VelaConsoleRenderer renderer, CancellationToken token)
    {
        if (package is null || compilation.NuGet.Count == 0)
        {
            return compilation;
        }

        var path = ManagedLockPath(package, target, native);
        if (!File.Exists(path))
        {
            if (options.Locked)
            {
                throw new VelaPackageException($"Missing '{path}', and --locked does not create it. Run the command without --locked and commit the file.");
            }

            renderer.Status("Locking", "NuGet packages" + (target is null ? "" : $" for {target}"));
            ProcessResult result;
            try
            {
                result = await CreateBuildService().LockNuGetAsync(compilation, path, target, native, token);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new VelaPackageException($"Could not write '{path}': {exception.Message}");
            }

            if (result.ExitCode != 0)
            {
                renderer.PrintProcessOutput(result, raw: true);
                throw new VelaPackageException($"The .NET SDK could not resolve the NuGet packages, so '{Path.GetFileName(path)}' was not created.");
            }

            renderer.Success("Created", $"{path}. Commit it: the next builds use the same packages.");
        }

        return compilation with { NuGetLock = await File.ReadAllTextAsync(path, token) };
    }

    private static async Task<int> LockNuGetAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken token)
    {
        var graph = VelaPackageResolver.Resolve(options.InputPath ?? Directory.GetCurrentDirectory(), writeLockFile: false);
        if (graph.Root.NuGet.Count == 0)
        {
            return Fail(renderer, "The application must declare at least one [nuget] dependency.");
        }

        var native = options.Mode == ExecutableMode.NativeAot;
        var target = options.Target is null && !native ? null : BuildTargetResolver.Resolve(options.Target).RuntimeIdentifier;
        var settings = new VelaCompileOptions { NuGet = graph.Root.NuGet };
        var compilation = VelaCompiler.Compile(VelaProjectSources.Read(graph), options: settings);
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        var path = ManagedLockPath(graph, target, native);
        var result = await CreateBuildService().LockNuGetAsync(compilation, path, target, native, token);
        renderer.PrintProcessOutput(result, raw: true);
        if (result.ExitCode != 0)
        {
            return Fail(renderer, "The SDK could not lock the NuGet graph. The previous lock is unchanged.");
        }

        renderer.Success("Locked", path);
        return 0;
    }
}
