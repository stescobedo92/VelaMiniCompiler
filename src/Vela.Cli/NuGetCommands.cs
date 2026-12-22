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
