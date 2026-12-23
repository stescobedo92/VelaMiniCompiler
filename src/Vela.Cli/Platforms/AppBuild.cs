using Vela.Backend;

internal static partial class VelaCommandLine
{
    /// <summary>Reads the description of an application of <c>vela.core.app</c>, or returns null for any other program.</summary>
    /// <exception cref="VelaPackageException">The description is not valid.</exception>
    private static VelaAppInfo? ReadApp(VelaCompilation compilation, string input, VelaPackageGraph? package)
    {
        try
        {
            return compilation.RequiresApp ? VelaAppInfo.Read(Path.ChangeExtension(input, ".app.json"), package?.Root.Name ?? Path.GetFileNameWithoutExtension(input)) : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new VelaPackageException(exception.Message);
        }
    }

    /// <summary>Builds an application of <c>vela.core.app</c> for one platform.</summary>
    private static async Task<int> BuildAppAsync(VelaCompilation compilation, string input, string target, VelaPackageGraph? package,
        CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        if (package?.Packages.Any(static candidate => candidate.Kind == VelaPackageKind.Library) == true)
        {
            return Fail(renderer, $"An application for '{target}' cannot link native Vela libraries. Use source libraries.");
        }

        var name = package?.Root.Name.Replace('.', '_') ?? Path.GetFileNameWithoutExtension(input);
        if (string.IsNullOrWhiteSpace(name) || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Fail(renderer, "Use an application file name with ASCII letters, numbers, underscores or hyphens.");
        }

        var app = ReadApp(compilation, input, package)!;
        var output = Path.GetFullPath(options.OutputDirectory ?? GetDefaultOutputDirectory(input, package, target, false));
        renderer.Status("Building", $"{app.Title} {app.Version} for {target}");
        if (target == "android")
        {
            return await BuildAndroidAppAsync(compilation, app, name, output, options, renderer, cancellation);
        }

        var isWeb = target == "web";
        var build = await CreateBuildService().BuildAsync(compilation,
            new BuildOptions(name, output, isWeb ? "browser-wasm" : BuildTargetResolver.Auto,
                isWeb ? options.Mode ?? ExecutableMode.FrameworkDependent : compilation.ResolvePublishMode(options.Mode))
            {
                App = app, Windowed = true, Optimization = options.Optimization, Processor = options.Processor
            }, cancellation);
        renderer.PrintProcessOutput(new ProcessResult(build.Succeeded ? 0 : 1, build.StandardOutput, build.StandardError), raw: options.Verbosity >= 2);
        if (!build.Succeeded)
        {
            return ReportBuildFailure(build, options, renderer);
        }

        renderer.Success(build.UpToDate ? "Up to date" : target, build.ExecutablePath!);
        if (isWeb)
        {
            renderer.Detail("Bundle", DescribeBundleSize(Path.GetDirectoryName(build.ExecutablePath!)!, true));
        }

        return 0;
    }

    /// <summary>Compiles the application to a native library for each processor, and puts them in one package.</summary>
    private static async Task<int> BuildAndroidAppAsync(VelaCompilation compilation, VelaAppInfo app, string name, string output,
        CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        if (options.Mode is not null and not ExecutableMode.NativeAot)
        {
            return Fail(renderer, "Android applications are always native. Omit --mode.");
        }

        try
        {
            var tools = AndroidTools.Find();
            using var stage = new PlatformBuild(cancellation);
            (string Abi, string Identifier)[] processors = [("arm64-v8a", "linux-bionic-arm64"), ("x86_64", "linux-bionic-x64")];
            renderer.Status("Compiling", string.Join(" and ", processors.Select(processor => processor.Abi)));
            var service = CreateBuildService();
            // The libraries are stable intermediates, so an unchanged application only needs a new package.
            var builds = await Task.WhenAll(processors.Select(processor => service.BuildAsync(compilation,
                new BuildOptions(name, Path.Combine(VelaBuildService.CacheDirectory, "android", app.Id, name, processor.Abi), processor.Identifier,
                    ExecutableMode.NativeAot, VelaArtifactKind.SharedLibrary) { App = app, AndroidTools = tools.Compilers, Optimization = options.Optimization, Processor = options.Processor }, cancellation)));
            foreach (var build in builds)
            {
                renderer.PrintProcessOutput(new ProcessResult(build.Succeeded ? 0 : 1, build.StandardOutput, build.StandardError), raw: options.Verbosity >= 2);
            }

            if (Array.Find(builds, build => !build.Succeeded) is { } failed)
            {
                return ReportBuildFailure(failed, options, renderer);
            }

            var libraries = processors.Zip(builds, (processor, build) => (processor.Abi, build.LibraryPath!)).ToList();
            renderer.Status("Packaging", $"{app.Id} {app.Version} ({app.VersionCode})");
            var package = await stage.AndroidAppAsync(tools, app, libraries, compilation.AppUsesNetwork, compilation.AppReadsConnection, output, name);
            renderer.Success("android", package);
            renderer.Detail("Size", DescribeArtifactSize(package));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            return Fail(renderer, exception.Message);
        }
    }
}
