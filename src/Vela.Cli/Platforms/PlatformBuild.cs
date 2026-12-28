using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Vela.Backend;
using Vela.Backend.Portable;
using Vela.Core.Source;

internal static partial class VelaCommandLine
{
    private static async Task<int> BuildPlatformAsync(string input, string target, VelaPackageGraph? package, CommandOptions options,
        VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        var name = package?.Root.Name.Replace('.', '_') ?? Path.GetFileNameWithoutExtension(input);
        if (string.IsNullOrWhiteSpace(name) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Fail(renderer, "Use an application file name with ASCII letters, numbers, underscores or hyphens.");
        }

        var profile = target switch
        {
            "kernel-x86" => PortableProfile.KernelX86,
            "realtime-x86" => PortableProfile.RealtimeX86,
            _ => PortableProfile.Application
        };

        try
        {
            VelaSourceDocument[] documents = package is null
                ? [new VelaSourceDocument(new SourceText(await File.ReadAllTextAsync(input, cancellation), input))]
                : VelaProjectSources.ReadPackage(package.Root).ToArray();
            var compilation = VelaCompiler.Compile(documents, options: new VelaCompileOptions(CollectSemanticModel: true));
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                return 1;
            }

            var output = Path.GetFullPath(options.OutputDirectory ?? GetDefaultOutputDirectory(input, package, target, false));
            if (target == "realtime-avr")
            {
                var firmware = VelaPortable.EmitAvr(compilation, cancellation);
                using var image = new PlatformBuild(cancellation);
                renderer.Success(target, await image.AvrAsync(firmware, output, name));
                return 0;
            }

            var nativeForm = target == "desktop" && compilation.RequiresGui;
            var module = nativeForm ? null : VelaPortable.EmitPlatform(compilation, profile);
            var manifest = !nativeForm && profile == PortableProfile.Application
                ? AppManifest.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(input, ".app.json"), cancellation))
                : null;
            if (target == "desktop")
            {
                var app = compilation;
                if (manifest is not null)
                {
                    documents[^1] = new VelaSourceDocument(new SourceText(manifest.DesktopSource(documents[^1].Source.Text), input));
                    app = VelaCompiler.Compile(documents);
                    renderer.PrintDiagnostics(app);
                }

                if (app.HasErrors)
                {
                    return 1;
                }

                var build = await CreateBuildService().BuildAsync(app, new BuildOptions(name, output,
                    BuildTargetResolver.Auto, options.Mode ?? ExecutableMode.FrameworkDependent)
                    { Windowed = true, Optimization = options.Optimization, Processor = options.Processor }, cancellation);
                renderer.PrintProcessOutput(new ProcessResult(build.Succeeded ? 0 : 1, build.StandardOutput, build.StandardError),
                    raw: options.Verbosity >= 2);
                if (!build.Succeeded)
                {
                    return ReportBuildFailure(build, options, renderer);
                }

                renderer.Success(target, build.ExecutablePath!);
                return 0;
            }

            using var stage = new PlatformBuild(cancellation);
            await File.WriteAllTextAsync(stage.PathTo("module.ll"), module!.Ir, cancellation);
            renderer.Status("Building", target);
            var result = target switch
            {
                "web" => await stage.WebAsync(manifest!, output, name),
                "android" => await stage.AndroidAsync(manifest!, output, name),
                _ => await stage.GuestAsync(module.Realtime, output, name)
            };
            renderer.Success(target, result);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or Win32Exception or JsonException or InvalidDataException)
        {
            return Fail(renderer, ex.Message);
        }
    }
}

// Keep intermediate objects, unsigned packages and temporary signing keys out of the published artifacts.
internal sealed partial class PlatformBuild(CancellationToken cancellation) : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("vela-platform-");

    /// <summary>Returns the absolute path of Clang.</summary>
    /// <exception cref="VelaPackageException">This computer has no Clang, or <c>VELA_CLANG</c> names a file that does not exist.</exception>
    internal static string ResolveClang()
    {
        if (ChosenTool("VELA_CLANG") is { } compiler)
        {
            return compiler;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(directory.Trim('"'), "clang.exe");
                if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate)) return candidate;
            }

            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var standalone = Path.Combine(programs, "LLVM", "bin", "clang.exe");
            if (File.Exists(standalone)) return standalone;

            // The optional Visual Studio LLVM workload need not be on the user's PATH.
            foreach (var version in new[] { "18", "2022" })
            {
                foreach (var edition in new[] { "Community", "Professional", "Enterprise", "BuildTools" })
                {
                    var bundled = Path.Combine(programs, "Microsoft Visual Studio", version, edition, "VC", "Tools", "Llvm", "x64", "bin", "clang.exe");
                    if (File.Exists(bundled)) return bundled;
                }
            }
        }

        return VelaTools.Find("clang") ?? throw new VelaPackageException("Install Clang and the target linker, or set VELA_CLANG to the compiler executable.");
    }

    /// <summary>Returns the absolute path of the program that an environment variable names, or null when it is not set.</summary>
    private static string? ChosenTool(string variable) => Environment.GetEnvironmentVariable(variable)?.Trim('"') is { Length: > 0 } program
        ? VelaTools.Find(program) ?? throw new VelaPackageException($"{variable} names '{program}', which is not a file or a program in PATH.")
        : null;

    private const int PeriodCounts = 11932;
    internal string PathTo(string name) => Path.Combine(_work.FullName, name);
    public void Dispose() => _work.Delete(recursive: true);

    private static string Template(string name)
    {
        using var resource = typeof(PlatformBuild).Assembly.GetManifestResourceStream("Vela.Platforms." + name)
            ?? throw new InvalidDataException($"Missing platform resource {name}.");
        using var text = new StreamReader(resource);
        return text.ReadToEnd();
    }

    private async Task RunAsync(string executable, string[] args, string? signingPassword = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _work.FullName,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        if (signingPassword is not null)
        {
            info.Environment["VELA_APK_PASSWORD"] = signingPassword;
        }

        cancellation.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException($"Cannot start {executable}.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            throw;
        }

        var message = (await stderr + Environment.NewLine + await stdout).Trim();
        if (process.ExitCode != 0)
        {
            throw new IOException($"{Path.GetFileName(executable)} failed ({process.ExitCode}). {message}");
        }
    }

    private string Publish(string file, string output, string name)
    {
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        var destination = Path.Combine(output, name);
        var pending = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(PathTo(file), pending);
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }

        return destination;
    }

    internal async Task<string> AvrAsync(AvrFirmware firmware, string output, string name)
    {
        var report = JsonSerializer.Serialize(new AvrTimingReport(firmware.Analysis), PlatformJsonContext.Default.AvrTimingReport);
        await File.WriteAllTextAsync(PathTo("firmware.hex"), firmware.IntelHex, cancellation);
        await File.WriteAllTextAsync(PathTo("timing.json"), report, cancellation);
        Publish("timing.json", output, name + ".timing.json");
        return Publish("firmware.hex", output, name + ".hex");
    }

    internal async Task<string> GuestAsync(RealtimeAnalysis? analysis, string output, string name)
    {
        foreach (var file in new[] { "boot.S", "boot.ld", "drivers.c" })
        {
            await File.WriteAllTextAsync(PathTo(file), Template(file), cancellation);
        }

        var clang = ResolveClang();
        string[] flags = ["--target=i386-unknown-none-elf", "-O2", "-ffreestanding", "-fno-stack-protector",
            "-fno-pic", "-mno-sse", "-mno-mmx", "-msoft-float", "-Wno-override-module", "-c"];
        var period = "-DVELA_PERIOD_COUNTS=" + PeriodCounts.ToString(CultureInfo.InvariantCulture);
        string[] defines = analysis is null ? [period] : [period, "-DVELA_REALTIME"];
        await RunAsync(clang, [.. flags, "module.ll", "-o", "module.o"]);
        await RunAsync(clang, [.. flags, .. defines, "drivers.c", "-o", "drivers.o"]);
        await RunAsync(clang, ["--target=i386-unknown-none-elf", "-c", "boot.S", "-o", "boot.o"]);
        var lld = OperatingSystem.IsWindows() ? "ld.lld.exe" : "ld.lld";
        var linker = ChosenTool("VELA_LLD") ?? VelaTools.Find(Path.Combine(Path.GetDirectoryName(clang)!, lld)) ?? VelaTools.Find(lld)
            ?? throw new VelaPackageException("Install ld.lld, or set VELA_LLD to its executable.");
        await RunAsync(linker, ["-m", "elf_i386", "-T", "boot.ld", "--no-undefined", "boot.o", "drivers.o", "module.o", "-o", "boot.elf"]);
        if (analysis is not null)
        {
            var report = JsonSerializer.Serialize(new GuestTimingReport(PeriodCounts, analysis.ExpandedNodes,
                analysis.MaxCallDepth, analysis.NodeLimit, analysis.DepthLimit), PlatformJsonContext.Default.GuestTimingReport);
            await File.WriteAllTextAsync(PathTo("timing.json"), report, cancellation);
            Publish("timing.json", output, name + ".timing.json");
        }

        return Publish("boot.elf", output, name + ".elf");
    }
}
