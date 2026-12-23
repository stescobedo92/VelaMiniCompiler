using System.Text;
using Spectre.Console;
using Vela.Backend;
using Vela.Core.Analysis;
using Vela.Core.Diagnostics;
using Vela.Core.Formatting;
using Vela.Core.Source;

return await VelaCommandLine.RunAsync(args);

internal static partial class VelaCommandLine
{
    public static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments is ["--version"] or ["version"])
        {
            Console.WriteLine($"vela {typeof(VelaCommandLine).Assembly.GetName().Version?.ToString(3)}");
            return 0;
        }

        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(arguments);
        }
        catch (ArgumentException exception)
        {
            // Invalid command lines are user errors: report VEL9000 instead of an unhandled stack trace.
            return Fail(new VelaConsoleRenderer(CommandOptions.Parse([])), exception.Message);
        }

        var renderer = new VelaConsoleRenderer(options);

        // Ctrl+C cancels cooperatively: SDK and program process trees are killed and finally blocks
        // still remove temporary directories, instead of the runtime terminating the process mid-build.
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (options.Command is null or "help")
            {
                PrintUsage(renderer);
                return 0;
            }

            return options.Command switch
            {
                "ir" when options.Target is "llvm" or "bitcode" => await BuildAsync(options with
                {
                    Mode = ExecutableMode.NativeAot, Target = "browser-wasm",
                    OutputDirectory = options.OutputDirectory ?? Path.Combine("target", "ir")
                }, renderer, cancellation.Token, options.Target),
                "check" or "ir" => Check(options, renderer),
                "run" or "profile" => await RunProgramAsync(options, renderer, cancellation.Token),
                "nuget-lock" => await LockNuGetAsync(options, renderer, cancellation.Token),
                "bench" => Benchmark(options, renderer, cancellation.Token),
                "test" => await RunTestsAsync(options, renderer, cancellation.Token),
                "build" or "publish" => await BuildAsync(options, renderer, cancellation.Token),
                "abi-check" => CheckAbi(options, renderer),
                "portable" => await PortableAsync(options, renderer, cancellation.Token),
                "doctor" => await DoctorAsync(renderer, cancellation.Token),
                "workspace" => await WorkspaceAsync(options, renderer, cancellation.Token),
                "targets" => ShowTargets(options, renderer),
                "new" => NewProject(options, renderer),
                "watch" => await WatchAsync(options, renderer, cancellation.Token),
                "package" => await PackageAsync(options, renderer, cancellation.Token),
                "clean" => Clean(renderer),
                "fmt" => FormatSources(options, renderer),
                "vet" => Vet(options, renderer),
                "repl" => await ReplAsync(renderer, cancellation.Token),
                "doc" => GenerateDocs(options, renderer),
                _ => Fail(renderer, $"Unknown command '{options.Command}'. Run 'vela --help' for usage.")
            };
        }
        catch (VelaPackageException exception)
        {
            return Fail(renderer, exception.Message);
        }
        catch (VelaRegistryException exception)
        {
            return Fail(renderer, exception.Message);
        }
        catch (Vela.Packages.VelaRegistryRestoreException exception)
        {
            return Fail(renderer, exception.Message);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            renderer.Error("VEL9001", "The operation was cancelled.");
            return CancelledExitCode;
        }
        catch (OperationCanceledException)
        {
            return Fail(renderer, "The operation was cancelled.");
        }
        catch (Exception exception)
        {
            return Fail(renderer, $"Internal compiler failure: {exception.Message}");
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    // Conventional exit status of a process interrupted by SIGINT (128 + 2).
    private const int CancelledExitCode = 130;

    /// <summary>
    /// Formats one file or every .vela file under a directory. Files are formatted in parallel (they are
    /// independent) and reported in path order; --check reports unformatted files without writing them.
    /// </summary>
    private static int FormatSources(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.FormatWrite && (options.Check || options.FormatCheck))
        {
            return Fail(renderer, "Options --check and --write are mutually exclusive.");
        }

        var target = Path.GetFullPath(options.InputPath ?? Directory.GetCurrentDirectory());
        string[] files;
        if (File.Exists(target))
        {
            files = [target];
        }
        else if (Directory.Exists(target))
        {
            files = EnumerateVelaFiles(target);
        }
        else
        {
            return Fail(renderer, $"'{target}' is not a file or directory.");
        }

        var outcomes = new FormatOutcome[files.Length];
        Parallel.For(0, files.Length, index => outcomes[index] = FormatFile(files[index], options.Check));

        var changed = 0;
        var failed = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.Error is not null)
            {
                failed++;
                renderer.Error("VEL9002", $"{outcome.Path}: {outcome.Error}");
            }
            else if (outcome.Changed)
            {
                changed++;
                renderer.Detail(options.Check ? "Unformatted" : "Formatted", outcome.Path);
            }
        }

        var unchanged = files.Length - changed - failed;
        if (options.Check && changed > 0)
        {
            renderer.Error("VEL9003", $"{changed} of {files.Length} file(s) are not formatted; run 'vela fmt' to fix them.");
            return 1;
        }

        renderer.Success("Finished", options.Check
            ? $"{files.Length - failed} file(s) already formatted"
            : $"{changed} formatted, {unchanged} unchanged");
        return failed > 0 ? 1 : 0;
    }

    /// <summary>
    /// Generates one Markdown API page per source file (plus an index) from the documentation comments the
    /// parser already validates. With an <c>--output</c> path ending in <c>.md</c> every page is combined
    /// into that single file instead.
    /// </summary>
    private static int GenerateDocs(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var target = Path.GetFullPath(options.InputPath ?? Directory.GetCurrentDirectory());
        string[] files;
        if (File.Exists(target))
        {
            files = [target];
        }
        else if (Directory.Exists(target))
        {
            files = EnumerateVelaFiles(target);
        }
        else
        {
            return Fail(renderer, $"'{target}' is not a file or directory.");
        }

        if (files.Length == 0)
        {
            return Fail(renderer, $"No .vela files found under '{target}'.");
        }

        var pages = new List<(string Name, string Markdown)>();
        var failed = 0;
        foreach (var file in files)
        {
            var result = VelaDocumentationGenerator.Generate(new SourceText(File.ReadAllText(file), file));
            if (result.HasErrors)
            {
                failed++;
                var first = result.Diagnostics.First(static diagnostic => diagnostic.Severity == Vela.Core.Diagnostics.DiagnosticSeverity.Error);
                renderer.Error(first.Code, $"{file}: {first.Message}");
                continue;
            }

            pages.Add((Path.GetFileNameWithoutExtension(file), result.Markdown));
        }

        if (failed > 0)
        {
            return 1;
        }

        var output = options.OutputDirectory ?? Path.Combine(Directory.GetCurrentDirectory(), "docs", "api");
        if (output.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, string.Join(Environment.NewLine, pages.Select(static page => page.Markdown)), new System.Text.UTF8Encoding(false));
            renderer.Success("Finished", $"documentation for {pages.Count} file(s) in {output}");
            return 0;
        }

        Directory.CreateDirectory(output);
        var index = new System.Text.StringBuilder();
        index.AppendLine("# API index");
        index.AppendLine();
        foreach (var (name, markdown) in pages)
        {
            File.WriteAllText(Path.Combine(output, name + ".md"), markdown, new System.Text.UTF8Encoding(false));
            index.Append("- [").Append(name).Append("](").Append(name).AppendLine(".md)");
            renderer.Detail("Documented", name + ".md");
        }

        File.WriteAllText(Path.Combine(output, "index.md"), index.ToString(), new System.Text.UTF8Encoding(false));
        renderer.Success("Finished", $"documentation for {pages.Count} file(s) in {output}");
        return 0;
    }

    private static FormatOutcome FormatFile(string path, bool check)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        var text = System.Text.Encoding.UTF8.GetString(bytes.AsSpan(hasBom ? 3 : 0));
        var result = Vela.Core.Formatting.VelaFormatter.FormatWithDiagnostics(new SourceText(text, path));
        if (result.HasErrors)
        {
            var first = result.Errors[0];
            return new FormatOutcome(path, false, $"cannot format a file with syntax errors ({first.Code}: {first.Message}).");
        }

        if (result.IsChanged && !check)
        {
            File.WriteAllText(path, result.Text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
        }

        return new FormatOutcome(path, result.IsChanged, null);
    }

    private static string[] EnumerateVelaFiles(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden };
        var files = new System.IO.Enumeration.FileSystemEnumerable<string>(
            root,
            static (ref System.IO.Enumeration.FileSystemEntry entry) => entry.ToFullPath(),
            options)
        {
            ShouldIncludePredicate = static (ref System.IO.Enumeration.FileSystemEntry entry) =>
                !entry.IsDirectory && entry.FileName.EndsWith(".vela", StringComparison.OrdinalIgnoreCase),
            ShouldRecursePredicate = static (ref System.IO.Enumeration.FileSystemEntry entry) =>
                !(entry.FileName.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || entry.FileName.Equals("obj", StringComparison.OrdinalIgnoreCase)
                    || entry.FileName.Equals("artifacts", StringComparison.OrdinalIgnoreCase)
                    || entry.FileName.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
        }.ToArray();
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    private sealed record FormatOutcome(string Path, bool Changed, string? Error);

    private static int Clean(VelaConsoleRenderer renderer)
    {
        var cache = VelaBuildService.CacheDirectory;
        if (!Directory.Exists(cache))
        {
            renderer.Success("Finished", "the build cache is already empty");
            return 0;
        }

        long bytes = 0;
        foreach (var file in new DirectoryInfo(cache).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            bytes += file.Length;
        }

        TryDeleteDirectory(cache);
        renderer.Success("Finished", $"removed build cache {cache} ({FormatBytes(bytes)})");
        return 0;
    }

    private static int Check(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        renderer.Status("Checking", input);
        if (package is not null)
        {
            renderer.Detail("Resolving", $"{package.Packages.Count} package(s) from {package.Root.ManifestPath}");
        }

        var imports = package is null ? [] : CreateCheckImports(package, BuildTargetResolver.Resolve(BuildTargetResolver.Auto).RuntimeIdentifier);
        var compilation = Compile(input, imports, package, new VelaCompileOptions { SyntaxCache = options.SyntaxCache, CollectSemanticModel = options.Command == "ir" });
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        if (options.Command == "ir")
        {
            if (options.Target is not (null or "hir" or "mir"))
            {
                return Fail(renderer, "Usage: vela ir <file-or-package> --target hir|mir|llvm|bitcode");
            }

            Console.Write(compilation.Intermediate!.Describe(options.Target == "mir"));
            return 0;
        }

        renderer.Success("Finished", $"check in {input}");
        return 0;
    }

    private static int Vet(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        renderer.Status("Checking", input);
        var imports = package is null ? [] : CreateCheckImports(package, BuildTargetResolver.Resolve(BuildTargetResolver.Auto).RuntimeIdentifier);
        var compilation = Compile(input, imports, package);
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        var findings = VelaLinter.Analyze(compilation.ParseResult.Root);
        if (findings.Length == 0)
        {
            renderer.Success("Finished", "no issues found");
            return 0;
        }

        renderer.PrintDiagnostics(compilation with { Diagnostics = [.. compilation.Diagnostics, .. findings] });
        if (options.DenyWarnings)
        {
            renderer.Error("VET000", $"{findings.Length} warning(s) denied by --deny-warnings.");
            return 1;
        }

        renderer.Detail("Warnings", $"{findings.Length} warning(s)");
        return 0;
    }

    private static async Task<int> RunProgramAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        if (package?.Root.Kind is VelaPackageKind.Library or VelaPackageKind.SourceLibrary || options.BuildLibrary)
        {
            return Fail(renderer, "The run command requires an application package, not a library or source-library package.");
        }

        renderer.Status("Checking", input);
        if (package is not null && package.Packages.Any(candidate => !ReferenceEquals(candidate, package.Root) && candidate.Kind == VelaPackageKind.Library))
        {
            return Fail(renderer, "Run package dependencies with 'vela build' first when the package uses native libraries.");
        }

        // vela-dap launches `vela run` with VELA_DEBUG_PORT set: the program is then compiled with
        // statement hooks in its own cached workspace, and the variable flows to the child process.
        var debugHooks = Environment.GetEnvironmentVariable("VELA_DEBUG_PORT") is not null;
        var timer = options.Command == "profile" ? System.Diagnostics.Stopwatch.StartNew() : null;
        var compilation = Compile(input, [], package, new VelaCompileOptions(DebugHooks: debugHooks) { Profile = timer is not null });
        var checkTime = timer?.Elapsed;
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        renderer.Status("Building", Path.GetFileName(input));
        using var prepared = await CreateBuildService().PrepareRunAsync(
            compilation,
            Path.GetFileNameWithoutExtension(input),
            Path.GetFullPath(input) + (debugHooks ? "#debug" : timer is not null ? "#profile" : string.Empty),
            cancellationToken);
        if (!prepared.Succeeded)
        {
            // Generated C# that fails to build is a compiler defect, so always show the SDK diagnostics.
            renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
            return Fail(renderer, "The generated program failed to build.");
        }

        renderer.PrintProcessOutput(prepared.BuildOutput, raw: options.Verbosity >= 2);
        renderer.Detail("Build", prepared.UpToDate ? "up to date (cached)" : "compiled");
        renderer.Status("Running", Path.GetFileName(input));
        if (timer is null)
        {
            return await VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, options.ProgramArguments, cancellationToken);
        }

        var buildTime = timer.Elapsed - checkTime!.Value;
        timer.Restart();
        return await VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, options.ProgramArguments, (cpu, peak) =>
        {
            timer.Stop();
            renderer.Detail("Compile", $"{checkTime.Value.TotalMilliseconds:F2} ms");
            renderer.Detail("Build", $"{buildTime.TotalMilliseconds:F2} ms");
            renderer.Detail("Run", $"{timer.Elapsed.TotalMilliseconds:F2} ms wall");
            if (cpu.HasValue)
            {
                renderer.Detail("CPU", $"{cpu.Value.TotalMilliseconds:F2} ms");
            }

            if (peak is > 0)
            {
                renderer.Detail("Peak RSS", $"{peak.Value:N0} bytes");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Compiles the program in test mode, whose entry point runs the '@test' functions, and runs it. The test build
    /// uses its own cached workspace, so alternating 'vela run' and 'vela test' does not rebuild either one.
    /// </summary>
    private static async Task<int> RunTestsAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        // A directory without a package manifest is searched for standalone '*_test.vela' programs instead.
        if (options.InputPath is { } candidate)
        {
            var fullPath = Path.GetFullPath(candidate);
            if (Directory.Exists(fullPath) && !File.Exists(Path.Combine(fullPath, "vela.toml")))
            {
                return await RunDiscoveredTestsAsync(fullPath, renderer, cancellationToken);
            }
        }

        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        if (package is not null && package.Packages.Any(candidate => !ReferenceEquals(candidate, package.Root) && candidate.Kind == VelaPackageKind.Library))
        {
            return Fail(renderer, "Test package dependencies with 'vela build' first when the package uses native libraries.");
        }

        renderer.Status("Checking", input);
        var compilation = Compile(input, [], package, new VelaCompileOptions(TestMode: true, Coverage: options.Coverage) { SyntaxCache = options.SyntaxCache });
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        var name = Path.GetFileNameWithoutExtension(input) + ".Tests";
        renderer.Status("Building", name);
        using var prepared = await CreateBuildService().PrepareRunAsync(
            compilation,
            name,
            Path.GetFullPath(input) + (options.Coverage ? "#test-coverage" : "#test"),
            cancellationToken);
        if (!prepared.Succeeded)
        {
            renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
            return Fail(renderer, "The generated test program failed to build.");
        }

        renderer.PrintProcessOutput(prepared.BuildOutput, raw: options.Verbosity >= 2);
        renderer.Detail("Build", prepared.UpToDate ? "up to date (cached)" : "compiled");
        renderer.Status("Testing", Path.GetFileName(input));
        var arguments = new List<string>();
        if (options.Filter is not null)
        {
            arguments.Add("--filter");
            arguments.Add(options.Filter);
        }

        string? coverageHitsPath = null;
        if (options.Coverage)
        {
            coverageHitsPath = Path.Combine(Path.GetTempPath(), $"vela-coverage-{Guid.NewGuid():N}.txt");
            arguments.Add("--coverage-output");
            arguments.Add(coverageHitsPath);
        }

        arguments.AddRange(options.ProgramArguments);
        var exitCode = await VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, arguments, cancellationToken);
        if (coverageHitsPath is not null)
        {
            WriteCoverageReport(options, renderer, compilation, coverageHitsPath);
        }

        return exitCode;
    }

    /// <summary>Writes the JSON coverage report and prints one summary line per file.</summary>
    private static void WriteCoverageReport(CommandOptions options, VelaConsoleRenderer renderer, VelaCompilation compilation, string coverageHitsPath)
    {
        try
        {
            var hits = File.Exists(coverageHitsPath)
                ? new HashSet<string>(File.ReadAllLines(coverageHitsPath), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            var report = VelaCoverageAnalyzer.Analyze(compilation.GeneratedSource ?? string.Empty, hits);
            var directory = options.OutputDirectory ?? Path.Combine(Directory.GetCurrentDirectory(), "coverage");
            Directory.CreateDirectory(directory);
            var reportPath = Path.Combine(directory, "coverage.json");
            File.WriteAllText(reportPath, report.ToJson(), new System.Text.UTF8Encoding(false));
            foreach (var file in report.Files)
            {
                var percent = file.Percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                var uncovered = file.UncoveredLines.Count == 0
                    ? string.Empty
                    : $" (uncovered lines: {string.Join(", ", file.UncoveredLines)})";
                renderer.Detail("Coverage", $"{Path.GetFileName(file.FilePath)}: {file.CoveredStatements}/{file.TotalStatements} statements, {percent}%{uncovered}");
            }

            renderer.Success("Coverage", $"{report.CoveredStatements}/{report.TotalStatements} statements, {report.Percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}% -> {reportPath}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            renderer.Error("VEL9004", $"Could not write the coverage report: {exception.Message}");
        }
        finally
        {
            try
            {
                File.Delete(coverageHitsPath);
            }
            catch (IOException)
            {
                // The hits file is a temporary hand-off; leaving it behind is harmless.
            }
        }
    }

    /// <summary>
    /// Runs every '*_test.vela' program under a directory: each file compiles as an ordinary program and
    /// passes by exiting with code 0, so plain assertions are enough for checks outside a package.
    /// </summary>
    private static async Task<int> RunDiscoveredTestsAsync(string directory, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var testFiles = VelaTestDiscovery.FindTestFiles(directory);
        if (testFiles.Length == 0)
        {
            renderer.Error("VEL9000", $"No test files (*_test.vela) found in {directory}.");
            return 1;
        }

        var passed = 0;
        var failed = 0;
        var errored = 0;
        foreach (var testFile in testFiles)
        {
            renderer.Status("Testing", testFile);

            VelaCompilation compilation;
            try
            {
                compilation = Compile(testFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                renderer.Error("VEL9000", $"Unable to read '{testFile}': {exception.Message}");
                errored++;
                continue;
            }

            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                renderer.Error("TEST001", $"'{testFile}' did not compile.");
                errored++;
                continue;
            }

            using var prepared = await CreateBuildService().PrepareRunAsync(
                compilation,
                Path.GetFileNameWithoutExtension(testFile),
                testFile + "#discovered-test",
                cancellationToken);
            if (!prepared.Succeeded)
            {
                renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
                renderer.Error("TEST001", $"'{testFile}' failed to build.");
                errored++;
                continue;
            }

            var exitCode = await VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, [], cancellationToken);
            if (exitCode == 0)
            {
                renderer.Detail("PASS", testFile);
                passed++;
            }
            else
            {
                renderer.Error("TEST001", $"'{testFile}' failed with exit code {exitCode}.");
                failed++;
            }
        }

        if (failed == 0 && errored == 0)
        {
            renderer.Success("Finished", $"{passed} passed");
            return 0;
        }

        renderer.Error("TEST001", $"{passed} passed, {failed} failed, {errored} error(s).");
        return 1;
    }

    /// <summary>
    /// Interactive session: each submission recompiles the whole accepted session source and runs it, so
    /// declarations from earlier chunks stay in scope; a chunk that stops compiling is rolled back.
    /// </summary>
    private static async Task<int> ReplAsync(VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var session = new VelaReplSession();
        Console.WriteLine("Vela interactive. Type :help for commands, :quit to exit.");
        Console.WriteLine("Each submission recompiles the whole session; use print() to see values.");

        string? pending = null;
        while (true)
        {
            Console.Write(pending is null ? "vela> " : ".... ");
            var line = Console.ReadLine();
            if (line is null)
            {
                return 0;
            }

            if (line.StartsWith(':'))
            {
                if (!ReplCommand(line, session, renderer, ref pending))
                {
                    return 0;
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(line) && pending is null)
            {
                continue;
            }

            pending = pending is null ? line : pending + "\n" + line;
            if (VelaReplSession.ExpectsMore(pending))
            {
                continue;
            }

            var chunk = pending;
            pending = null;
            session.Push(chunk);

            var compilation = VelaCompiler.Compile(new SourceText(session.Source, "repl"));
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                session.Pop();
                continue;
            }

            using var prepared = await CreateBuildService().PrepareRunAsync(compilation, "repl", "repl#session", cancellationToken);
            if (!prepared.Succeeded)
            {
                renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
                renderer.Error("VEL9000", "The generated program failed to build.");
                continue;
            }

            var exitCode = await VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, [], cancellationToken);
            if (exitCode != 0)
            {
                renderer.Error("VEL9000", $"The snippet exited with code {exitCode}.");
            }
        }
    }

    private static bool ReplCommand(string line, VelaReplSession session, VelaConsoleRenderer renderer, ref string? pending)
    {
        switch (line.Trim())
        {
            case ":quit":
            case ":exit":
                return false;
            case ":reset":
                session.Clear();
                pending = null;
                Console.WriteLine("Session cleared.");
                return true;
            case ":show":
                Console.WriteLine(session.Count == 0 ? "(empty)" : session.Source);
                return true;
            case ":help":
                Console.WriteLine(":help          Show this help.");
                Console.WriteLine(":show          Show the accepted session source.");
                Console.WriteLine(":reset         Discard the session and start over.");
                Console.WriteLine(":quit, :exit   Leave the REPL.");
                Console.WriteLine("Any other input is compiled and run; open braces continue on the next line.");
                return true;
            default:
                renderer.Error("VEL9000", $"Unknown REPL command '{Markup.Escape(line)}'. Type :help.");
                return true;
        }
    }

    private static async Task<int> BuildAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken, string? llvmFormat = null)
    {
        var input = ResolveInput(options, renderer, out var package);
        if (input is null)
        {
            return 2;
        }

        var target = options.Target ?? BuildTargetResolver.Auto;
        if (target is "desktop" or "web" or "android" or "kernel-x86" or "realtime-x86" or "realtime-avr")
        {
            if (options.BuildLibrary || (options.Mode is not null && target != "desktop") ||
                package is { Root: not { Kind: VelaPackageKind.Application, Dependencies.Count: 0, NuGet.Count: 0 } })
            {
                return Fail(renderer, "Use a .vela file or a dependency-free application package. Only desktop accepts --mode.");
            }

            return await BuildPlatformAsync(input, target, package, options, renderer, cancellationToken);
        }

        if (package is null && target is "wasm" or "wasm32" or "wasi" && !options.BuildLibrary &&
            options.Mode is null && Environment.GetEnvironmentVariable("VELA_WASM_EXPERIMENTAL") != "1")
        {
            return await PortableAsync(options with { Target = target == "wasi" ? "wasi" : "wasm32" }, renderer, cancellationToken);
        }

        var mode = options.Mode ?? ExecutableMode.NativeAot;
        if (package?.Root.Kind == VelaPackageKind.SourceLibrary)
        {
            return Fail(renderer, "A source-library package is linked by an application and does not produce a standalone artifact.");
        }

        int ReportPublishFailure(BuildResult result)
        {
            if (options.Verbosity < 2)
            {
                var message = result.StandardError.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                renderer.Error("VEL9000", message ?? "Publishing failed. Run with -vv to see the SDK diagnostics.");
            }

            return 1;
        }

        var isLibrary = options.BuildLibrary || package?.Root.Kind == VelaPackageKind.Library;
        if (isLibrary && mode != ExecutableMode.NativeAot)
        {
            return Fail(renderer, "Vela shared libraries require '--mode native-aot'.");
        }

        var resolvedTarget = BuildTargetResolver.Resolve(target);
        var browser = resolvedTarget.RuntimeIdentifier == "browser-wasm";
        if (browser && options.Mode is null)
        {
            mode = ExecutableMode.FrameworkDependent;
        }

        if (browser && (isLibrary || package?.Packages.Any(p => p.Kind == VelaPackageKind.Library) == true))
        {
            return Fail(renderer, "browser-wasm cannot link native shared libraries.");
        }

        var outputDirectory = options.OutputDirectory ?? GetDefaultOutputDirectory(input, package, resolvedTarget.RuntimeIdentifier, isLibrary);
        renderer.Status("Resolving", package is null ? input : $"{package.Root.Name} v{package.Root.Version} ({package.Root.RootDirectory})");
        if (package is not null)
        {
            foreach (var dependency in package.Packages.Where(candidate => !ReferenceEquals(candidate, package.Root)))
            {
                renderer.Detail("Including", $"{dependency.Name} v{dependency.Version}");
            }
        }

        renderer.Status("Checking", input);
        var buildService = CreateBuildService();

        // Native dependencies build into a stable per-package directory: their publish workspaces are cached,
        // so an unchanged dependency is not re-published with Native AOT on every application build.
        var dependencyStagingDirectory = package is null
            ? null
            : Path.Combine(VelaBuildService.CacheDirectory, "dependencies", StableDirectoryName(package.Root.RootDirectory, resolvedTarget.RuntimeIdentifier));
        {
            if (isLibrary)
            {
                var packageName = package?.Root.Name ?? Path.GetFileNameWithoutExtension(input);
                var libraryCompilation = package is null
                    ? VelaCompiler.CompileLibrary(new SourceText(File.ReadAllText(input), input), packageName)
                    : VelaCompiler.CompileLibrary(VelaProjectSources.ReadPackage(package.Root), packageName);
                renderer.PrintDiagnostics(libraryCompilation.Compilation);
                if (libraryCompilation.Compilation.HasErrors)
                {
                    return 1;
                }

                renderer.Status("Generating", $"native ABI exports for {packageName}");
                renderer.Status("Publishing", $"{resolvedTarget.RuntimeIdentifier} shared library");
                var result = await buildService.BuildLibraryAsync(
                    libraryCompilation,
                    new BuildOptions(packageName, outputDirectory, target, mode, VelaArtifactKind.SharedLibrary),
                    package?.Root.Version ?? "0.1.0",
                    cancellationToken);
                renderer.PrintProcessOutput(new ProcessResult(result.Build.Succeeded ? 0 : 1, result.Build.StandardOutput, result.Build.StandardError), raw: options.Verbosity >= 2);
                if (!result.Build.Succeeded)
                {
                    return ReportPublishFailure(result.Build);
                }

                renderer.Success(result.Build.UpToDate ? "Up to date" : "Finished", $"native library {result.Build.LibraryPath}");
                if (result.Manifest is not null)
                {
                    var manifestName = Path.GetFileNameWithoutExtension(result.Build.LibraryPath!) + ".velaabi.json";
                    renderer.Detail("Manifest", Path.Combine(Path.GetDirectoryName(result.Build.LibraryPath!)!, manifestName));
                }

                return 0;
            }

            var imports = package is null
                ? []
                : await BuildDependenciesAsync(package, buildService, dependencyStagingDirectory!, target, renderer, cancellationToken);
            var compilation = Compile(input, imports, package, lockTarget: resolvedTarget.RuntimeIdentifier,
                nativeLock: options.Mode == ExecutableMode.NativeAot);
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                return 1;
            }

            if (!browser)
            {
                mode = compilation.ResolvePublishMode(options.Mode);
            }

            var emitBitcode = llvmFormat is not null;
            var artifact = emitBitcode ? "LLVM application bitcode" : browser ? (mode == ExecutableMode.NativeAot ? "WebAssembly AOT site" : "WebAssembly site")
                : compilation.ResolvePublishMode(mode) switch
            {
                ExecutableMode.NativeAot => "native executable",
                ExecutableMode.SingleFile => "single-file executable",
                _ => "framework-dependent executable"
            };
            renderer.Status("Lowering", "Vela semantic model to C#");
            renderer.Status("Publishing", $"{resolvedTarget.RuntimeIdentifier} {artifact}");
            var build = await buildService.BuildAsync(
                compilation,
                new BuildOptions(Path.GetFileNameWithoutExtension(input), outputDirectory, target, mode)
                {
                    EmitApplicationBitcode = emitBitcode
                },
                cancellationToken);
            renderer.PrintProcessOutput(new ProcessResult(build.Succeeded ? 0 : 1, build.StandardOutput, build.StandardError), raw: options.Verbosity >= 2);
            if (!build.Succeeded)
            {
                return ReportPublishFailure(build);
            }

            if (emitBitcode)
            {
                renderer.Success("Bitcode", build.ExecutablePath!);
                return llvmFormat == "llvm"
                    ? await DisassembleAsync(build.ExecutablePath!, renderer, cancellationToken)
                    : 0;
            }

            CopyDependencyArtifacts(imports, build.ExecutablePath!);

            renderer.Success(build.UpToDate ? "Up to date" : "Finished", $"{artifact} {build.ExecutablePath}");
            renderer.Detail("Target", build.RuntimeIdentifier);
            renderer.Detail("Size", DescribeArtifactSize(build.ExecutablePath!));
            renderer.Detail("Bundle", DescribeBundleSize(Path.GetDirectoryName(build.ExecutablePath!)!, browser));
            return 0;
        }
    }

    private static string StableDirectoryName(string packageRoot, string runtimeIdentifier)
    {
        Span<byte> digest = stackalloc byte[32];
        _ = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(packageRoot) + "\0" + runtimeIdentifier),
            digest);
        return Convert.ToHexStringLower(digest[..16]);
    }

    private static async Task<int> PackageAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        return options.SubCommand switch
        {
            "pack" => PackagePack(options, renderer),
            "login" => PackageLogin(options, renderer),
            "logout" => PackageLogout(options, renderer),
            "push" => await PackagePushAsync(options, renderer, cancellationToken),
            "restore" => await PackageRestoreAsync(options, renderer, cancellationToken),
            "search" => await PackageSearchAsync(options, renderer, cancellationToken),
            "add" => await PackageAddAsync(options, renderer, cancellationToken),
            "remove" => PackageRemove(options, renderer),
            "update" => await PackageUpdateAsync(options, renderer, cancellationToken),
            "outdated" => await PackageOutdatedAsync(options, renderer, cancellationToken),
            null => Fail(renderer, "The package command requires a subcommand: pack, login, logout, push, restore, search, add, remove, update, or outdated."),
            _ => Fail(renderer, $"Unknown package subcommand '{options.SubCommand}'. Use pack, login, logout, push, restore, search, add, remove, update, or outdated.")
        };
    }

    private static int CheckAbi(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is null || options.SecondaryInputPath is null)
        {
            return Fail(renderer, "Usage: vela abi-check baseline.velaabi.json candidate.velaabi.json");
        }

        try
        {
            var baseline = Vela.Backend.Abi.VelaAbiCompatibility.Read(options.InputPath);
            var candidate = Vela.Backend.Abi.VelaAbiCompatibility.Read(options.SecondaryInputPath);
            var changes = Vela.Backend.Abi.VelaAbiCompatibility.BreakingChanges(baseline, candidate);
            if (changes.Count != 0)
            {
                return Fail(renderer, string.Join(Environment.NewLine, changes));
            }

            renderer.Success("Compatible", $"{candidate.Package} {baseline.Version} -> {candidate.Version}");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Fail(renderer, error.Message);
        }
    }

    private static int PackagePack(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var packagePath = options.InputPath ?? Directory.GetCurrentDirectory();
        renderer.Status("Packing", Path.GetFullPath(packagePath));
        var archivePath = VelaPackageArchive.Pack(packagePath, options.VersionOverride, options.OutputDirectory);
        var manifest = VelaPackageArchive.ReadManifest(archivePath);
        renderer.Success("Finished", $"{manifest.Name} v{manifest.Version} ({manifest.Kind})");
        renderer.Detail("Archive", archivePath);
        renderer.Detail("Files", $"{manifest.Files.Count} file(s), {DescribeArtifactSize(archivePath)}");
        return 0;
    }

    private static int PackageLogin(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var source = options.Source ?? VelaRegistryClient.DefaultSource;
        var apiKey = options.ApiKey ?? Environment.GetEnvironmentVariable("VELA_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            if (Console.IsInputRedirected)
            {
                apiKey = Console.In.ReadLine();
            }
            else
            {
                apiKey = AnsiConsole.Prompt(new TextPrompt<string>("API key from your publisher profile:").Secret());
            }
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Fail(renderer, "An API key is required. Pass --api-key, set VELA_API_KEY, or enter it when prompted.");
        }

        var store = new VelaRegistryCredentialStore();
        store.Save(source, apiKey.Trim());
        renderer.Success("Finished", $"credential stored for {VelaRegistryCredentialStore.NormalizeSource(source)}");
        renderer.Detail("Location", store.Location);
        return 0;
    }

    private static int PackageLogout(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var source = options.Source ?? VelaRegistryClient.DefaultSource;
        var store = new VelaRegistryCredentialStore();
        if (!store.Remove(source))
        {
            return Fail(renderer, $"No stored credential for {VelaRegistryCredentialStore.NormalizeSource(source)}.");
        }

        renderer.Success("Finished", $"credential removed for {VelaRegistryCredentialStore.NormalizeSource(source)}");
        return 0;
    }

    private static async Task<int> PackageRestoreAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "Usage: vela package restore <name> [--version range] [--source url] [--trusted-root root.json | --allow-unsigned]");
        }

        var version = options.VersionOverride ?? "*";
        var source = ResolveRegistrySource(options.Source);
        renderer.Status("Restoring", $"{options.InputPath}@{version} from {source}");
        using var client = new Vela.Packages.VelaRestoreClient(
            new Vela.Packages.VelaPackageCache(),
            options: new Vela.Packages.VelaRestoreOptions
            {
                TrustedRootPath = options.TrustedRootPath,
                AllowUnsigned = options.AllowUnsigned
            });
        try
        {
            var restored = await client.RestoreAsync(options.InputPath, version, source, cancellationToken);
            renderer.Success("Finished", $"{restored.Name} v{restored.Version}");
            renderer.Detail("Path", restored.Path);
            return 0;
        }
        catch (Vela.Packages.VelaRegistryRestoreException exception)
        {
            return Fail(renderer, exception.Message);
        }
    }

    private static string ResolveRegistrySource(string? source) =>
        // Uri escapes characters such as '#' that would otherwise truncate a hand-built file:// URL.
        source ?? new Uri(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "registry"))).AbsoluteUri;

    private static async Task<int> PackageSearchAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var query = options.InputPath ?? string.Empty;
        var source = ResolveRegistrySource(options.Source);
        renderer.Status("Searching", $"{(query.Length == 0 ? "all packages" : $"'{query}'")} in {source}");
        using var client = new Vela.Packages.VelaRegistrySearchClient();
        var page = await client.SearchAsync(source, query, cancellationToken: cancellationToken);
        foreach (var result in page.Results)
        {
            renderer.Detail(result.Name, $"v{result.Version} ({result.Kind}) — versions: {string.Join(", ", result.Versions)}");
        }

        renderer.Success("Finished", $"{page.Total} package(s) matched");
        return 0;
    }

    private static async Task<int> PackageAddAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "Usage: vela package add <name>[@<range>] [package-directory] [--source url]");
        }

        var name = options.InputPath;
        string? range = options.VersionOverride;
        var at = name.LastIndexOf('@');
        if (at > 0)
        {
            range ??= name[(at + 1)..];
            name = name[..at];
        }

        range ??= "*";
        if (range.Length == 0 || name.Length == 0)
        {
            return Fail(renderer, "Usage: vela package add <name>[@<range>] [package-directory] [--source url]");
        }

        var project = options.SecondaryInputPath ?? Directory.GetCurrentDirectory();
        _ = VelaPackageResolver.LoadManifest(project);
        var source = ResolveRegistrySource(options.Source);
        renderer.Status("Restoring", $"{name}@{range} from {source}");
        using var client = new Vela.Packages.VelaRestoreClient();
        var restored = await client.RestoreAsync(name, range, source, cancellationToken);
        var changed = VelaPackageManifestEditor.AddOrUpdateRegistryDependency(project, name, range, source);
        _ = VelaPackageResolver.Resolve(project);
        renderer.Success("Finished", changed
            ? $"added {restored.Name} v{restored.Version} ({range})"
            : $"{restored.Name} v{restored.Version} already declared ({range})");
        renderer.Detail("Path", restored.Path);
        return 0;
    }

    private static int PackageRemove(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "Usage: vela package remove <name> [package-directory]");
        }

        var project = options.SecondaryInputPath ?? Directory.GetCurrentDirectory();
        if (!VelaPackageManifestEditor.RemoveDependency(project, options.InputPath))
        {
            return Fail(renderer, $"Dependency '{options.InputPath}' is not declared in '{Path.GetFullPath(project)}'.");
        }

        _ = VelaPackageResolver.Resolve(project);
        renderer.Success("Finished", $"removed {options.InputPath}");
        return 0;
    }

    private static async Task<int> PackagePushAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "The push subcommand requires a .vpkg archive: vela package push ./artifacts/MyLib.1.0.0.vpkg");
        }

        var archivePath = Path.GetFullPath(options.InputPath);
        if (!string.Equals(Path.GetExtension(archivePath), VelaPackageArchive.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(renderer, $"The push subcommand accepts a {VelaPackageArchive.Extension} archive created by 'vela package pack'.");
        }

        var manifest = VelaPackageArchive.ReadManifest(archivePath);
        var source = options.Source ?? VelaRegistryClient.DefaultSource;
        var apiKey = options.ApiKey
            ?? Environment.GetEnvironmentVariable("VELA_API_KEY")
            ?? new VelaRegistryCredentialStore().Find(source);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Fail(renderer, $"No API key for {VelaRegistryCredentialStore.NormalizeSource(source)}. Run 'vela package login' first or pass --api-key.");
        }

        renderer.Status("Resolving", $"publish endpoint from {VelaRegistryCredentialStore.NormalizeSource(source)}");
        using var client = new VelaRegistryClient();
        var endpoint = await client.ResolvePublishEndpointAsync(source, cancellationToken);
        renderer.Status("Publishing", $"{manifest.Name} v{manifest.Version} to {endpoint}");
        var result = await client.PushAsync(archivePath, endpoint, apiKey.Trim(), cancellationToken);
        renderer.Success("Finished", result.Message);
        renderer.Detail("Archive", $"{Path.GetFileName(archivePath)} ({DescribeArtifactSize(archivePath)})");
        return 0;
    }

    private static async Task<int> PackageUpdateAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        string? specificName = null;
        var project = Directory.GetCurrentDirectory();
        if (options.SecondaryInputPath is not null)
        {
            specificName = options.InputPath;
            project = options.SecondaryInputPath;
        }
        else if (options.InputPath is not null && options.VersionOverride is not null)
        {
            specificName = options.InputPath;
        }
        else if (options.InputPath is not null)
        {
            project = options.InputPath;
        }

        var manifest = VelaPackageResolver.LoadManifest(project);
        var dependencies = manifest.Dependencies
            .Where(dependency => dependency.VersionRange is not null
                && (specificName is null || string.Equals(dependency.Name, specificName, StringComparison.Ordinal)))
            .ToArray();
        if (dependencies.Length == 0)
        {
            return Fail(renderer, specificName is null
                ? $"No registry dependencies are declared in '{manifest.ManifestPath}'."
                : $"Registry dependency '{specificName}' is not declared in '{manifest.ManifestPath}'.");
        }

        var cache = new Vela.Packages.VelaPackageCache();
        using var client = new Vela.Packages.VelaRestoreClient();
        foreach (var dependency in dependencies)
        {
            var range = specificName is not null && options.VersionOverride is not null ? options.VersionOverride : dependency.VersionRange!;
            var source = options.Source ?? dependency.Source ?? ResolveRegistrySource(null);
            var sourceUri = Uri.TryCreate(dependency.Source, UriKind.Absolute, out var dependencySource) ? dependencySource : null;
            var beforePath = cache.FindExtracted(dependency.Name, dependency.VersionRange!, sourceUri);
            var beforeVersion = beforePath is null ? null : Path.GetFileName(beforePath);
            renderer.Status("Updating", $"{dependency.Name}@{range} from {source}");
            var restored = await client.RestoreAsync(dependency.Name, range, source, cancellationToken);
            if (!string.Equals(range, dependency.VersionRange, StringComparison.Ordinal)
                || !string.Equals(source, dependency.Source, StringComparison.Ordinal))
            {
                VelaPackageManifestEditor.AddOrUpdateRegistryDependency(project, dependency.Name, range, source);
            }

            renderer.Detail(dependency.Name, beforeVersion is null || string.Equals(beforeVersion, restored.Version, StringComparison.Ordinal)
                ? $"v{restored.Version} (latest allowed)"
                : $"v{beforeVersion} -> v{restored.Version}");
        }

        _ = VelaPackageResolver.Resolve(project);
        renderer.Success("Finished", $"updated {dependencies.Length} registry dependenc{(dependencies.Length == 1 ? "y" : "ies")}");
        return 0;
    }

    private static async Task<int> PackageOutdatedAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var project = options.InputPath ?? Directory.GetCurrentDirectory();
        var manifest = VelaPackageResolver.LoadManifest(project);
        var dependencies = manifest.Dependencies.Where(static dependency => dependency.VersionRange is not null).ToArray();
        if (dependencies.Length == 0)
        {
            renderer.Success("Finished", "no registry dependencies declared");
            return 0;
        }

        var cache = new Vela.Packages.VelaPackageCache();
        using var search = new Vela.Packages.VelaRegistrySearchClient();
        var outdated = 0;
        foreach (var dependency in dependencies)
        {
            var source = options.Source ?? dependency.Source ?? ResolveRegistrySource(null);
            var page = await search.SearchAsync(source, dependency.Name, take: 1, cancellationToken: cancellationToken);
            var result = page.Results.FirstOrDefault(candidate => string.Equals(candidate.Name, dependency.Name, StringComparison.OrdinalIgnoreCase));
            var versions = result?.Versions
                .Select(static text => Vela.Packages.SemVer.TryParse(text, out var parsed) ? parsed : null)
                .Where(static version => version is not null)
                .Cast<Vela.Packages.SemVer>()
                .OrderDescending()
                .ToArray() ?? [];
            var latestAllowed = versions.FirstOrDefault(version => Vela.Packages.SemVer.Satisfies(version, dependency.VersionRange!));
            var latest = versions.FirstOrDefault();
            var sourceUri = Uri.TryCreate(dependency.Source, UriKind.Absolute, out var dependencySource) ? dependencySource : null;
            var installedPath = cache.FindExtracted(dependency.Name, dependency.VersionRange!, sourceUri);
            var installed = installedPath is null ? "not restored" : $"v{Path.GetFileName(installedPath)}";
            var status = latestAllowed is not null && !string.Equals(installed, $"v{latestAllowed}", StringComparison.Ordinal)
                ? "update available"
                : latest is not null && latestAllowed is not null && latest > latestAllowed
                    ? "newer outside range"
                    : "up to date";
            if (status != "up to date")
            {
                outdated++;
            }

            renderer.Detail(
                dependency.Name,
                $"{dependency.VersionRange}: installed {installed}, latest allowed {(latestAllowed is null ? "none" : $"v{latestAllowed}")}, latest {(latest is null ? "none" : $"v{latest}")} — {status}");
        }

        renderer.Success("Finished", outdated == 0 ? "all registry dependencies are up to date" : $"{outdated} registry dependenc{(outdated == 1 ? "y has" : "ies have")} updates available");
        return 0;
    }

    private static int NewProject(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is null || options.SecondaryInputPath is null)
        {
            return Fail(renderer, $"Usage: vela new <{string.Join("|", VelaProjectTemplate.Names)}> <name> [--output directory]");
        }

        var root = VelaProjectTemplate.Create(
            options.InputPath,
            options.SecondaryInputPath,
            options.OutputDirectory ?? Directory.GetCurrentDirectory());
        renderer.Success("Created", root);
        var targets = VelaProjectTemplate.PlatformTargets(options.InputPath);
        renderer.Detail("Next", targets.Count == 0
            ? $"cd {options.SecondaryInputPath} && vela check . && vela test ."
            : $"cd {options.SecondaryInputPath} && vela build . --target {targets[0]}");
        return 0;
    }

    private static async Task<int> WatchAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var target = Path.GetFullPath(options.InputPath ?? Directory.GetCurrentDirectory());
        var isFile = File.Exists(target);
        if (!isFile && !Directory.Exists(target))
        {
            return Fail(renderer, $"Input path '{target}' does not exist.");
        }

        using var signal = new SemaphoreSlim(0, 1);
        using var watchers = new ProjectWatchers(target, isFile, signal);
        options = options with { SyntaxCache = new VelaSyntaxCache() };
        renderer.Status("Watching", $"{target} ({(options.WatchTest ? "test" : "check")} on change; Ctrl+C to stop)");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                watchers.Refresh();
                _ = options.WatchTest
                    ? await RunTestsAsync(options, renderer, cancellationToken)
                    : Check(options, renderer);
            }
            catch (Exception ex) when (ex is VelaPackageException or IOException)
            {
                renderer.Error("VEL9000", ex.Message);
            }
            renderer.Detail("Watch", $"{options.SyntaxCache.ReusedFunctions} bodies reused across {watchers.Count} watch root(s), waiting for changes...");
            await signal.WaitAsync(cancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
            while (await signal.WaitAsync(0, cancellationToken))
            {
                // Drain duplicate notifications from one save burst before rerunning.
            }
        }
    }

    private static int ShowTargets(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is not null)
        {
            return Fail(renderer, "The targets command does not accept an input path.");
        }

        var target = BuildTargetResolver.Resolve(BuildTargetResolver.Auto);
        renderer.Status("Target", $"auto = {target.RuntimeIdentifier}");
        renderer.Detail("Usage", "vela build [path] --target <rid | wasm32 | wasi | app or firmware target>");
        renderer.Detail("Apps", "desktop | web | android use a .vela file and .app.json. Desktop also accepts vela.core.gui.");
        renderer.Detail("Guest", "kernel-x86 | realtime-x86 build freestanding Multiboot ELF images.");
        renderer.Detail("Firmware", "realtime-avr builds a constant-cycle Intel HEX image for ATmega2560.");
        renderer.Detail("Portable", "Single files can use Clang for wasm32 and wasi. Use browser-wasm or wasi-wasm for the .NET workload.");
        foreach (var rid in BuildTargetResolver.KnownRuntimeIdentifiers)
        {
            if (rid == "browser-wasm")
            {
                renderer.Detail(rid, "Managed web application. Add --mode native-aot with the matching wasm-tools workload.");
                continue;
            }

            var candidate = BuildTargetResolver.Resolve(rid);
            var (supported, reason) = BuildTargetResolver.NativeAotSupport(candidate);
            var marker = string.Equals(rid, target.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase) ? " (host)" : string.Empty;
            renderer.Detail(rid, supported ? $"Native AOT from this host: yes{marker}" : $"Native AOT from this host: no — {reason}");
        }

        return 0;
    }

    private static string? ResolveInput(CommandOptions options, VelaConsoleRenderer renderer, out VelaPackageGraph? package)
    {
        package = null;
        var candidate = options.InputPath ?? Directory.GetCurrentDirectory();
        var fullPath = Path.GetFullPath(candidate);
        if (File.Exists(fullPath))
        {
            if (!string.Equals(Path.GetExtension(fullPath), ".vela", StringComparison.OrdinalIgnoreCase))
            {
                _ = Fail(renderer, "A source input must use the .vela extension.");
                return null;
            }

            return fullPath;
        }

        if (Directory.Exists(fullPath) || string.Equals(Path.GetFileName(fullPath), "vela.toml", StringComparison.OrdinalIgnoreCase))
        {
            package = VelaPackageResolver.Resolve(fullPath);
            return package.Root.EntryPointPath;
        }

        _ = Fail(renderer, $"Source file or Vela package not found: {fullPath}");
        return null;
    }

    private static string GetDefaultOutputDirectory(string input, VelaPackageGraph? package, string runtimeIdentifier, bool isLibrary)
    {
        var root = package?.Root.RootDirectory ?? Path.GetDirectoryName(input)!;
        var profile = "release";
        var name = isLibrary ? "lib" : "bin";
        return Path.Combine(root, "target", runtimeIdentifier, profile, name);
    }

    private static VelaCompilation Compile(string inputPath, IReadOnlyList<VelaLibraryImport>? imports = null, VelaPackageGraph? package = null, VelaCompileOptions? options = null, string? lockTarget = null, bool nativeLock = false)
    {
        if (package is null)
        {
            return VelaCompiler.Compile(new SourceText(File.ReadAllText(inputPath), inputPath), imports ?? [], options);
        }

        var documents = VelaProjectSources.Read(package, options?.TestMode == true);
        var settings = (options ?? VelaCompileOptions.Default) with { NuGet = package.Root.NuGet };
        var bodies = settings.SyntaxCache is null && !settings.CollectSemanticModel
            && documents.Sum(static document => document.Source.Length) >= VelaSyntaxCache.MinimumStoredSourceLength
            && VelaBuildService.GetDeclarationCachePath(package.Root.ManifestPath, settings.TestMode) is { } stored
            ? VelaSyntaxCache.Open(stored)
            : null;
        var compilation = VelaCompiler.Compile(documents, imports ?? [], bodies is null ? settings : settings with { SyntaxCache = bodies });
        bodies?.Persist();
        if (compilation.NuGet.Count == 0)
        {
            return compilation;
        }

        var path = ManagedLockPath(package, lockTarget, nativeLock);
        if (File.Exists(path))
        {
            return compilation with { NuGetLock = File.ReadAllText(path) };
        }

        if (Directory.EnumerateFiles(package.Root.RootDirectory, "vela.nuget*.lock.json").Any())
        {
            var target = (lockTarget is null ? "" : $" --target {lockTarget}") + (nativeLock ? " --mode native-aot" : "");
            throw new VelaPackageException($"Missing {Path.GetFileName(path)}. Run 'vela nuget-lock{target}' in the application directory.");
        }

        return compilation;
    }

    private static List<VelaLibraryImport> CreateCheckImports(VelaPackageGraph package, string runtimeIdentifier)
    {
        var imports = new List<VelaLibraryImport>();
        foreach (var dependency in package.Packages.Where(candidate => !ReferenceEquals(candidate, package.Root)))
        {
            if (dependency.Kind != VelaPackageKind.Library)
            {
                continue;
            }

            var compilation = VelaCompiler.CompileLibrary(VelaProjectSources.ReadPackage(dependency), dependency.Name);
            if (compilation.Compilation.HasErrors)
            {
                continue;
            }

            // The file name follows the target RID, not the checking host (osx libraries are .dylib).
            var libraryFileName = BuildTargetResolver.Resolve(runtimeIdentifier)
                .SharedLibraryFileName(dependency.Name.Replace(".", "_", StringComparison.Ordinal));
            var manifest = VelaAbiManifest.Create(dependency.Name, dependency.Version, runtimeIdentifier, libraryFileName, compilation.Exports, VelaAbiManifest.RequiredVersion(compilation.Exports));
            imports.Add(new VelaLibraryImport(dependency.Name, libraryFileName, manifest));
        }

        return imports;
    }

    private static async Task<IReadOnlyList<VelaLibraryImport>> BuildDependenciesAsync(
        VelaPackageGraph package,
        VelaBuildService buildService,
        string dependencyOutput,
        string target,
        VelaConsoleRenderer renderer,
        CancellationToken cancellationToken)
    {
        var imports = new List<VelaLibraryImport>();
        foreach (var dependency in package.Packages.Where(candidate => !ReferenceEquals(candidate, package.Root)))
        {
            if (dependency.Kind == VelaPackageKind.SourceLibrary)
            {
                continue;
            }

            if (dependency.Kind != VelaPackageKind.Library)
            {
                throw new VelaPackageException($"Dependency '{dependency.Name}' is not a Vela library package.");
            }

            renderer.Status("Compiling", $"dependency {dependency.Name} v{dependency.Version}");
            var compilation = VelaCompiler.CompileLibrary(VelaProjectSources.ReadPackage(dependency), dependency.Name);
            renderer.PrintDiagnostics(compilation.Compilation);
            if (compilation.Compilation.HasErrors)
            {
                throw new VelaPackageException($"Dependency '{dependency.Name}' contains Vela compiler errors.");
            }

            var output = Path.Combine(dependencyOutput, dependency.Name.Replace(".", "_", StringComparison.Ordinal));
            var result = await buildService.BuildLibraryAsync(
                compilation,
                new BuildOptions(dependency.Name, output, target, ExecutableMode.NativeAot, VelaArtifactKind.SharedLibrary),
                dependency.Version,
                cancellationToken);
            if (!result.Build.Succeeded || result.Build.LibraryPath is null || result.Manifest is null)
            {
                throw new VelaPackageException($"Failed to build native dependency '{dependency.Name}': {result.Build.StandardError}");
            }

            imports.Add(new VelaLibraryImport(dependency.Name, result.Build.LibraryPath, result.Manifest));
        }

        return imports;
    }

    private static void CopyDependencyArtifacts(IReadOnlyList<VelaLibraryImport> imports, string executablePath)
    {
        var outputDirectory = Path.GetDirectoryName(executablePath) ?? throw new InvalidOperationException("The native executable has no parent directory.");
        foreach (var importItem in imports)
        {
            var sourceDirectory = Path.GetDirectoryName(importItem.LibraryPath) ?? throw new InvalidOperationException("A library dependency has no parent directory.");
            var libraryDestination = Path.Combine(outputDirectory, Path.GetFileName(importItem.LibraryPath));
            File.Copy(importItem.LibraryPath, libraryDestination, overwrite: true);
            foreach (var manifest in Directory.EnumerateFiles(sourceDirectory, "*.velaabi.json", SearchOption.TopDirectoryOnly))
            {
                File.Copy(manifest, Path.Combine(outputDirectory, Path.GetFileName(manifest)), overwrite: true);
            }
        }
    }

    private static void TryDeleteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // A temporary dependency cleanup failure must not hide a successful build.
        }
        catch (UnauthorizedAccessException)
        {
            // A temporary dependency cleanup failure must not hide a successful build.
        }
    }

    private static string DescribeArtifactSize(string path) => FormatBytes(new FileInfo(path).Length);

    private static string FormatBytes(long length) => $"{length:N0} bytes ({length / 1024d / 1024d:F2} MiB)";

    private static string DescribeBundleSize(string directory, bool recursive)
    {
        const long threeMiB = 3 * 1024 * 1024;
        var length = Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(static path => !path.EndsWith(".velaabi.json", StringComparison.OrdinalIgnoreCase))
            .Sum(static path => new FileInfo(path).Length);
        var status = length <= threeMiB ? "within 3 MiB budget" : "over 3 MiB budget";
        return $"{length:N0} bytes ({length / 1024d / 1024d:F2} MiB; {status})";
    }

    private static string FindRuntimeProject()
    {
        var installedRuntime = Path.Combine(AppContext.BaseDirectory, "runtime", "Vela.Runtime.csproj");
        if (File.Exists(installedRuntime))
        {
            return installedRuntime;
        }

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "src", "Vela.Runtime", "Vela.Runtime.csproj");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException("Unable to locate the Vela runtime support project. Reinstall Vela or run the development CLI from the repository.");
    }

    private static VelaBuildService CreateBuildService() =>
        new(
            FindRuntimeProject(),
            FindUiRuntimeProject(),
            FindHttpRuntimeProject(),
            FindGrpcRuntimeProject(),
            FindSqliteRuntimeProject(),
            FindPostgresRuntimeProject(),
            FindAdapterRuntimeProject("duckdb-runtime", "Vela.DuckDb.Runtime"),
            FindAdapterRuntimeProject("yaml-runtime", "Vela.Yaml.Runtime"));

    private static string? FindUiRuntimeProject() =>
        FindAdapterRuntimeProject("ui-runtime", "Vela.Ui.Runtime");

    private static string? FindHttpRuntimeProject() =>
        FindAdapterRuntimeProject("http-runtime", "Vela.Http.Runtime");

    private static string? FindGrpcRuntimeProject() =>
        FindAdapterRuntimeProject("grpc-runtime", "Vela.Grpc.Runtime");

    private static string? FindSqliteRuntimeProject() =>
        FindAdapterRuntimeProject("sqlite-runtime", "Vela.Sqlite.Runtime");

    private static string? FindPostgresRuntimeProject() =>
        FindAdapterRuntimeProject("postgres-runtime", "Vela.Postgres.Runtime");

    private static string? FindAdapterRuntimeProject(string installedFolder, string projectFolderName)
    {
        var installed = Path.Combine(AppContext.BaseDirectory, installedFolder, $"{projectFolderName}.csproj");
        if (File.Exists(installed))
        {
            return installed;
        }

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "src", projectFolderName, $"{projectFolderName}.csproj");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static int Fail(VelaConsoleRenderer renderer, string message)
    {
        renderer.Error("VEL9000", message);
        return 2;
    }

    private static void PrintUsage(VelaConsoleRenderer renderer)
    {
        renderer.Title("Vela compiler");
        renderer.Detail("check", "vela check [file.vela | package-directory]");
        renderer.Detail("fmt", "vela fmt [file.vela | directory] [--check] [--write]");
        renderer.Detail("vet", "vela vet [file.vela | package-directory] [--deny-warnings]");
        renderer.Detail("test", "vela test [file.vela | package-directory | directory] [--filter text] [--coverage]");
        renderer.Detail("repl", "vela repl");
        renderer.Detail("run", "vela run [file.vela | package-directory] [-- program arguments]");
        renderer.Detail("bench", "vela bench [file.vela | package] [--check]");
        renderer.Detail("nuget-lock", "vela nuget-lock [package] [--target rid] [--mode native-aot]");
        renderer.Detail("profile", "vela profile [file.vela | package] [-- arguments...]");
        renderer.Detail("ir", "vela ir file.vela --target hir|mir|llvm|bitcode");
        renderer.Detail("abi-check", "vela abi-check baseline.velaabi.json candidate.velaabi.json");
        renderer.Detail("portable", "vela portable file.vela --target llvm|native|object|shared|wasm32|wasi [--output directory]");
        renderer.Detail("build", "vela build [file.vela | package-directory] [--lib] [--output directory] [--target rid]");
        renderer.Detail("apps", "vela build file.vela --target desktop|web|android|kernel-x86|realtime-x86|realtime-avr");
        renderer.Detail("targets", "vela targets");
        renderer.Detail("clean", "vela clean  (removes the incremental build cache)");
        renderer.Detail("doc", "vela doc [file.vela | directory] [--output directory | file.md]");
        renderer.Detail("new", $"vela new <{string.Join("|", VelaProjectTemplate.Names)}> <name> [--output directory]");
        renderer.Detail("doctor", "vela doctor");
        renderer.Detail("workspace", "vela workspace <check|test|build> [directory]");
        renderer.Detail("publish", "Alias for vela build");
        renderer.Detail("watch", "vela watch [file.vela | package-directory] [--test]");
        renderer.Detail("package", "vela package pack [package-directory] [--version semver] [--output directory]");
        renderer.Detail(string.Empty, "vela package login [--source url] [--api-key key]");
        renderer.Detail(string.Empty, "vela package push <archive.vpkg> [--source url] [--api-key key]");
        renderer.Detail(string.Empty, "vela package logout [--source url]");
        renderer.Detail(string.Empty, "vela package restore <name> [--version range] [--source url] [--trusted-root root.json | --allow-unsigned]  (default range '*')");
        renderer.Detail(string.Empty, "vela package search [query] [--source url]");
        renderer.Detail(string.Empty, "vela package add <name>[@range] [package-directory] [--source url]");
        renderer.Detail(string.Empty, "vela package remove <name> [package-directory]");
        renderer.Detail(string.Empty, "vela package update [package-directory] | <name> --version range [--source url]");
        renderer.Detail(string.Empty, "vela package outdated [package-directory] [--source url]");
        renderer.Detail("output", "Detailed and colored by default; use -q or --quiet to reduce output.");
        renderer.Detail("color", "--color auto|always|never; use -vv to include raw .NET publishing output.");
    }
}

internal sealed record CommandOptions(
    string? Command,
    string? SubCommand,
    string? InputPath,
    string? OutputDirectory,
    string? Target,
    ExecutableMode? Mode,
    string? Source,
    string? ApiKey,
    string? VersionOverride,
    string? TrustedRootPath,
    bool AllowUnsigned,
    bool BuildLibrary,
    bool FormatCheck,
    bool FormatWrite,
    bool DenyWarnings,
    bool Quiet,
    int Verbosity,
    ColorMode ColorMode,
    IReadOnlyList<string> ProgramArguments,
    bool Check = false,
    string? Filter = null,
    bool Coverage = false,
    string? SecondaryInputPath = null,
    bool WatchTest = false)
{
    public VelaSyntaxCache? SyntaxCache { get; init; }

    public static CommandOptions Parse(string[] arguments)
    {
        string? command = null;
        string? subCommand = null;
        string? input = null;
        string? secondaryInput = null;
        string? output = null;
        string? target = null;
        ExecutableMode? mode = null;
        string? source = null;
        string? apiKey = null;
        string? versionOverride = null;
        string? trustedRootPath = null;
        var allowUnsigned = false;
        var buildLibrary = false;
        var formatCheck = false;
        var formatWrite = false;
        var denyWarnings = false;
        var quiet = false;
        var verbosity = 0;
        var color = ColorMode.Auto;
        var programArguments = Array.Empty<string>();
        var hasProgramArgumentSeparator = false;
        var check = false;
        string? filter = null;
        var coverage = false;
        var watchTest = false;
        var testWatch = false;

        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (argument is "--help" or "-h")
            {
                return new CommandOptions("help", null, null, null, null, null, null, null, null, null, false, false, false, false, false, false, 0, color, []);
            }

            if (argument == "--")
            {
                hasProgramArgumentSeparator = true;
                programArguments = arguments[(index + 1)..];
                break;
            }

            if (argument is "--quiet" or "-q")
            {
                quiet = true;
                continue;
            }

            if (argument is "-v" or "--verbose")
            {
                verbosity++;
                continue;
            }

            if (argument == "-vv")
            {
                verbosity += 2;
                continue;
            }

            if (argument == "--lib")
            {
                buildLibrary = true;
                continue;
            }

            if (argument == "--check")
            {
                check = true;
                formatCheck = true;
                continue;
            }

            if (argument == "--coverage")
            {
                coverage = true;
                continue;
            }

            if (argument == "--watch")
            {
                testWatch = true;
                continue;
            }

            if (argument == "--test")
            {
                watchTest = true;
                continue;
            }

            if (argument == "--filter")
            {
                if (index + 1 >= arguments.Length)
                {
                    throw new ArgumentException("Option '--filter' requires a value.");
                }

                filter = arguments[++index];
                continue;
            }

            if (argument == "--write")
            {
                formatWrite = true;
                continue;
            }

            if (argument == "--deny-warnings")
            {
                denyWarnings = true;
                continue;
            }

            if (argument == "--allow-unsigned")
            {
                allowUnsigned = true;
                continue;
            }

            if (argument is "--output" or "--target" or "--mode" or "--color" or "--source" or "--api-key" or "--version" or "--trusted-root")
            {
                if (index + 1 >= arguments.Length
                    || (argument == "--trusted-root" && arguments[index + 1].StartsWith("--", StringComparison.Ordinal)))
                {
                    throw new ArgumentException($"Option '{argument}' requires a value.");
                }

                var value = arguments[++index];
                switch (argument)
                {
                    case "--output": output = Path.GetFullPath(value); break;
                    case "--target": target = value; break;
                    case "--mode": mode = ParseMode(value); break;
                    case "--color": color = ParseColorMode(value); break;
                    case "--source": source = value; break;
                    case "--api-key": apiKey = value; break;
                    case "--version": versionOverride = value; break;
                    case "--trusted-root": trustedRootPath = Path.GetFullPath(value); break;
                }

                continue;
            }

            if (argument.StartsWith('-'))
            {
                throw new ArgumentException($"Unknown option '{argument}'.");
            }

            if (command is null)
            {
                command = argument;
            }
            else if (command is "package" or "workspace" && subCommand is null)
            {
                subCommand = argument;
            }
            else if (input is null)
            {
                input = argument;
            }
            else if (secondaryInput is null)
            {
                secondaryInput = argument;
            }
            else
            {
                throw new ArgumentException($"Unexpected argument '{argument}'.");
            }
        }

        if (hasProgramArgumentSeparator && command is not ("run" or "profile"))
        {
            throw new ArgumentException("Program arguments after '--' are supported only by 'vela run' or 'vela profile'.");
        }

        if ((source ?? apiKey ?? versionOverride) is not null && command != "package")
        {
            throw new ArgumentException("Options --source, --api-key, and --version are supported only by 'vela package'.");
        }

        if ((check && command is not ("fmt" or "bench")) || (formatWrite && command != "fmt"))
        {
            throw new ArgumentException("Option --check requires 'vela fmt' or 'vela bench'. Option --write requires 'vela fmt'.");
        }

        if (testWatch && command != "test")
        {
            throw new ArgumentException("Option --watch is supported only by 'vela test'.");
        }

        if (filter is not null && command != "test")
        {
            throw new ArgumentException("Option --filter is supported only by 'vela test'.");
        }

        if (coverage && command != "test")
        {
            throw new ArgumentException("Option --coverage is supported only by 'vela test'.");
        }

        if (watchTest && command != "watch")
        {
            throw new ArgumentException("Option --test is supported only by 'vela watch'.");
        }

        if ((trustedRootPath is not null || allowUnsigned) && (command != "package" || subCommand != "restore"))
        {
            throw new ArgumentException("Options --trusted-root and --allow-unsigned are supported only by 'vela package restore'.");
        }

        if (trustedRootPath is not null && allowUnsigned)
        {
            throw new ArgumentException("Options --trusted-root and --allow-unsigned are mutually exclusive.");
        }

        if (denyWarnings && command != "vet")
        {
            throw new ArgumentException("Option --deny-warnings is supported only by 'vela vet'.");
        }

        if (secondaryInput is not null && command is not ("new" or "abi-check") && !(command == "package" && subCommand is "add" or "remove" or "update"))
        {
            throw new ArgumentException($"Unexpected argument '{secondaryInput}'.");
        }

        if (testWatch)
        {
            command = "watch";
            watchTest = true;
        }

        return new CommandOptions(command, subCommand, input, output, target, mode, source, apiKey, versionOverride, trustedRootPath, allowUnsigned, buildLibrary, formatCheck, formatWrite, denyWarnings, quiet, verbosity, color, programArguments, check, filter, coverage, secondaryInput, watchTest);
    }

    private static ExecutableMode ParseMode(string value) => value switch
    {
        "native-aot" => ExecutableMode.NativeAot,
        "single-file" => ExecutableMode.SingleFile,
        "framework-dependent" => ExecutableMode.FrameworkDependent,
        _ => throw new ArgumentException("The build mode must be 'native-aot', 'single-file', or 'framework-dependent'.")
    };

    private static ColorMode ParseColorMode(string value) => value switch
    {
        "auto" => ColorMode.Auto,
        "always" => ColorMode.Always,
        "never" => ColorMode.Never,
        _ => throw new ArgumentException("The color mode must be 'auto', 'always', or 'never'.")
    };
}

internal enum ColorMode
{
    Auto,
    Always,
    Never
}

internal sealed class VelaConsoleRenderer
{
    private readonly IAnsiConsole _console;
    private readonly CommandOptions _options;

    public VelaConsoleRenderer(CommandOptions options)
    {
        _options = options;
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            // Spectre otherwise performs a second capability probe and can suppress
            // ANSI even when the user explicitly chose --color always.
            Ansi = options.ColorMode switch
            {
                ColorMode.Always => AnsiSupport.Yes,
                ColorMode.Never => AnsiSupport.No,
                _ => ShouldUseColor() ? AnsiSupport.Yes : AnsiSupport.No
            },
            ColorSystem = options.ColorMode switch
            {
                ColorMode.Always => ColorSystemSupport.TrueColor,
                ColorMode.Never => ColorSystemSupport.NoColors,
                _ => ShouldUseColor() ? ColorSystemSupport.TrueColor : ColorSystemSupport.NoColors
            }
        });
    }

    public void Title(string title) => _console.MarkupLine($"[bold deepskyblue1]{Markup.Escape(title)}[/]");

    public void Status(string verb, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[bold {StatusColor(verb)}]{Markup.Escape(verb),12}[/] {Markup.Escape(message)}");
        }
    }

    public void Success(string verb, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[bold green]{Markup.Escape(verb),12}[/] [green]{Markup.Escape(message)}[/]");
        }
    }

    public void Detail(string label, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[dim {DetailColor(label)}]{Markup.Escape(label),12}[/] {Markup.Escape(message)}");
        }
    }

    public void Error(string code, string message) => _console.MarkupLine($"[bold red]error {Markup.Escape(code)}:[/] {Markup.Escape(message)}");

    public void PrintDiagnostics(VelaCompilation compilation)
    {
        foreach (var diagnostic in compilation.Diagnostics.OrderBy(static diagnostic => diagnostic.Span.Start))
        {
            var mapped = compilation.MapDiagnostic(diagnostic);
            var location = mapped.Source.GetLocation(mapped.Diagnostic.Span);
            var severity = mapped.Diagnostic.Severity == DiagnosticSeverity.Error ? "red" : "yellow";
            _console.MarkupLine($"[bold {severity}]{mapped.Diagnostic.Severity.ToString().ToLowerInvariant()} {Markup.Escape(mapped.Diagnostic.Code)}:[/] {Markup.Escape(mapped.Diagnostic.Message)} [dim]at {Markup.Escape(location.FilePath)}:{location.Line}:{location.Column}[/]");
            // SourceText keeps a line index: O(1) per diagnostic, and consistent with how locations are computed.
            var sourceLine = mapped.Source.GetLineText(location.Line - 1);
            _console.MarkupLine($"[dim]  |[/]");
            _console.MarkupLine($"[dim]{location.Line,2} |[/] {Highlight(sourceLine)}");
            _console.MarkupLine($"[dim]  |[/] [bold {severity}]{new string(' ', Math.Max(0, location.Column - 1))}^{new string('~', Math.Max(0, mapped.Diagnostic.Span.Length - 1))}[/]");

            if (!string.IsNullOrWhiteSpace(mapped.Diagnostic.Help))
            {
                _console.MarkupLine($"[dim]  = help:[/] {Markup.Escape(mapped.Diagnostic.Help)}");
            }
        }
    }

    public static void PrintProgramOutput(ProcessResult result)
    {
        if (!string.IsNullOrEmpty(result.StandardOutput))
        {
            Console.Out.Write(result.StandardOutput);
        }

        if (!string.IsNullOrEmpty(result.StandardError))
        {
            Console.Error.Write(result.StandardError);
        }
    }

    public void PrintProcessOutput(
        ProcessResult result,
        bool raw,
        bool includeStandardOutput = true,
        bool includeStandardError = true)
    {
        if (!raw)
        {
            return;
        }

        if (includeStandardOutput)
        {
            foreach (var line in SplitLines(result.StandardOutput))
            {
                _console.MarkupLine($"[dim]dotnet:[/] {Markup.Escape(line)}");
            }
        }

        if (!includeStandardError)
        {
            return;
        }

        foreach (var line in SplitLines(result.StandardError))
        {
            _console.MarkupLine($"[yellow]dotnet:[/] {Markup.Escape(line)}");
        }
    }

    private static string[] SplitLines(string value) => value.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool ShouldUseColor()
    {
        var noColor = Environment.GetEnvironmentVariable("NO_COLOR");
        var terminal = Environment.GetEnvironmentVariable("TERM");
        return !Console.IsOutputRedirected
            && string.IsNullOrEmpty(noColor)
            && !string.Equals(terminal, "dumb", StringComparison.OrdinalIgnoreCase);
    }

    private static string StatusColor(string verb) => verb switch
    {
        "Resolving" or "Checking" => "deepskyblue1",
        "Compiling" or "Lowering" => "cornflowerblue",
        "Publishing" => "gold1",
        "Running" => "orchid",
        _ => "green"
    };

    private static string DetailColor(string label) => label switch
    {
        "Target" or "Size" or "Bundle" => "mediumorchid1",
        "Manifest" => "turquoise2",
        "Including" or "Resolving" => "deepskyblue1",
        _ => "grey70"
    };

    private static string Highlight(string source)
    {
        var builder = new System.Text.StringBuilder();
        for (var index = 0; index < source.Length;)
        {
            if (source[index] == '#')
            {
                builder.Append("[green]").Append(Markup.Escape(source[index..])).Append("[/]");
                break;
            }

            if (source[index] == '"')
            {
                var end = index + 1;
                while (end < source.Length && source[end] != '"')
                {
                    end++;
                }

                end = Math.Min(source.Length, end + 1);
                builder.Append("[yellow]").Append(Markup.Escape(source[index..end])).Append("[/]");
                index = end;
                continue;
            }

            if (char.IsLetter(source[index]) || source[index] == '_')
            {
                var end = index + 1;
                while (end < source.Length && (char.IsLetterOrDigit(source[end]) || source[end] == '_'))
                {
                    end++;
                }

                var token = source[index..end];
                var style = token is "fn" or "let" or "var" or "return" or "if" or "else" or "for" or "in" or "while" or "break" or "continue" or "switch" or "case" or "default" or "record" or "class" or "struct" or "interface" or "public" or "ffi" or "include" or "implements"
                    ? "blue"
                    : "white";
                builder.Append('[').Append(style).Append(']').Append(Markup.Escape(token)).Append("[/]");
                index = end;
                continue;
            }

            if (char.IsDigit(source[index]))
            {
                var end = index + 1;
                while (end < source.Length && (char.IsDigit(source[end]) || source[end] == '.'))
                {
                    end++;
                }

                builder.Append("[aqua]").Append(Markup.Escape(source[index..end])).Append("[/]");
                index = end;
                continue;
            }

            builder.Append(Markup.Escape(source[index].ToString()));
            index++;
        }

        return builder.ToString();
    }
}
