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
                "check" or "ir" or "analyze" => Check(options, renderer),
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
        OutputFiles.RequireNoLinks(output);
        if (output.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            OutputFiles.WriteText(output, string.Join(Environment.NewLine, pages.Select(static page => page.Markdown)));
            renderer.Success("Finished", $"documentation for {pages.Count} file(s) in {output}");
            return 0;
        }

        Directory.CreateDirectory(output);
        var index = new System.Text.StringBuilder();
        index.AppendLine("# API index");
        index.AppendLine();
        foreach (var (name, markdown) in pages)
        {
            OutputFiles.WriteText(Path.Combine(output, name + ".md"), markdown);
            index.Append("- [").Append(name).Append("](").Append(name).AppendLine(".md)");
            renderer.Detail("Documented", name + ".md");
        }

        OutputFiles.WriteText(Path.Combine(output, "index.md"), index.ToString());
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
        var input = ResolveInput(options, renderer, out var package, writeLock: false);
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
        var compilation = Compile(input, imports, package, PerformanceOptions(options, renderer) with
        {
            SyntaxCache = options.SyntaxCache,
            CollectSemanticModel = options.Command == "ir"
        });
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
        var input = ResolveInput(options, renderer, out var package, writeLock: false);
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
        var compilation = Compile(input, [], package, new VelaCompileOptions(DebugHooks: debugHooks)
        {
            Profile = timer is not null,
            ProfileGc = options.ProfileGc,
            ProfileMemory = options.ProfileMemory,
            ProfileCpu = options.ProfileCpu,
            ProfileOutput = options.ProfileOutput,
            FoldedStacksPath = options.FoldedStacksPath
        });
        var checkTime = timer?.Elapsed;
        renderer.PrintDiagnostics(compilation);
        if (compilation.HasErrors)
        {
            return 1;
        }

        renderer.Status("Building", Path.GetFileName(input));
        compilation = await LockNuGetAsync(compilation, package, null, false, options, renderer, cancellationToken);
        using var prepared = await CreateBuildService().PrepareRunAsync(
            compilation,
            Path.GetFileNameWithoutExtension(input),
            Path.GetFullPath(input) + (debugHooks ? "#debug" : timer is not null ? "#profile" : string.Empty),
            ReadApp(compilation, input, package),
            cancellationToken);
        if (!prepared.Succeeded)
        {
            // Generated C# that fails to build is a compiler defect, so always show the SDK diagnostics.
            renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
            return Fail(renderer, IsStaleNuGetLock(prepared.BuildOutput.StandardOutput) ? StaleNuGetLockMessage : "The generated program failed to build.");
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
        compilation = await LockNuGetAsync(compilation, package, null, false, options, renderer, cancellationToken);
        using var prepared = await CreateBuildService().PrepareRunAsync(
            compilation,
            name,
            Path.GetFullPath(input) + (options.Coverage ? "#test-coverage" : "#test"),
            cancellationToken);
        if (!prepared.Succeeded)
        {
            renderer.PrintProcessOutput(prepared.BuildOutput, raw: true);
            return Fail(renderer, IsStaleNuGetLock(prepared.BuildOutput.StandardOutput) ? StaleNuGetLockMessage : "The generated test program failed to build.");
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
            WriteCoverageReport(options, renderer, compilation, package?.Root.RootDirectory ?? Path.GetDirectoryName(input)!, coverageHitsPath);
        }

        return exitCode;
    }

    /// <summary>Writes the JSON coverage report and prints one summary line per file.</summary>
    private static void WriteCoverageReport(CommandOptions options, VelaConsoleRenderer renderer, VelaCompilation compilation, string root, string coverageHitsPath)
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
                renderer.Detail("Coverage", $"{CoveragePath(root, file.FilePath)}: {file.CoveredStatements}/{file.TotalStatements} statements, {percent}%{uncovered}");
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

    /// <summary>Shortens the path of a file of the project, so files with the same name are told apart. Other files keep theirs.</summary>
    internal static string CoveragePath(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file);
        return Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ? file : relative.Replace('\\', '/');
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
        if (target is "desktop" or "web" or "android" && !options.BuildLibrary)
        {
            // Applications of vela.core.app are ordinary programs, so they accept packages and modes.
            var app = Compile(input, [], package, CompileOptions(options));
            if (app.RequiresApp)
            {
                renderer.PrintDiagnostics(app);
                if (app.HasErrors)
                {
                    return 1;
                }

                // An Android package has one library per processor, and there is no lock for these targets.
                if (target != "android")
                {
                    var lockTarget = target == "web" ? "browser-wasm" : BuildTargetResolver.Resolve(BuildTargetResolver.Auto).RuntimeIdentifier;
                    app = await LockNuGetAsync(app, package, lockTarget, options.Mode == ExecutableMode.NativeAot, options, renderer, cancellationToken);
                }

                return await BuildAppAsync(app, input, target, package, options, renderer, cancellationToken);
            }
        }

        if (target is "desktop" or "web" or "android" or "kernel-x86" or "realtime-x86" or "realtime-avr")
        {
            if (options.BuildLibrary || (options.Mode is not null && target != "desktop") ||
                package is { Root: not { Kind: VelaPackageKind.Application, Dependencies.Count: 0, NuGet.Count: 0 } })
            {
                return Fail(renderer, "Use a .vela file or a dependency-free application package. Only desktop accepts --mode.");
            }

            if (target != "desktop" && options.HasNativeOptions)
            {
                return Fail(renderer, VelaBuildService.NativeOptionsMessage);
            }

            return await BuildPlatformAsync(input, target, package, options, renderer, cancellationToken);
        }

        if (package is null && target is "wasm" or "wasm32" or "wasi" && !options.BuildLibrary &&
            options.Mode is null && Environment.GetEnvironmentVariable("VELA_WASM_EXPERIMENTAL") != "1")
        {
            return options.HasNativeOptions
                ? Fail(renderer, VelaBuildService.NativeOptionsMessage)
                : await PortableAsync(options with { Target = target == "wasi" ? "wasi" : "wasm32" }, renderer, cancellationToken);
        }

        var mode = options.Mode ?? ExecutableMode.NativeAot;
        if (package?.Root.Kind == VelaPackageKind.SourceLibrary)
        {
            return Fail(renderer, "A source-library package is linked by an application and does not produce a standalone artifact.");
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
                    ? VelaCompiler.CompileLibrary(new SourceText(File.ReadAllText(input), input), packageName, CompileOptions(options))
                    : VelaCompiler.CompileLibrary(VelaProjectSources.ReadPackage(package.Root), packageName, CompileOptions(options));
                renderer.PrintDiagnostics(libraryCompilation.Compilation);
                if (libraryCompilation.Compilation.HasErrors)
                {
                    return 1;
                }

                renderer.Status("Generating", $"native ABI exports for {packageName}");
                renderer.Status("Publishing", $"{resolvedTarget.RuntimeIdentifier} shared library");
                var result = await buildService.BuildLibraryAsync(
                    libraryCompilation,
                    new BuildOptions(packageName, outputDirectory, target, mode, VelaArtifactKind.SharedLibrary)
                    {
                        Optimization = options.Optimization,
                        Processor = options.Processor
                    },
                    package?.Root.Version ?? "0.1.0",
                    cancellationToken);
                renderer.PrintProcessOutput(new ProcessResult(result.Build.Succeeded ? 0 : 1, result.Build.StandardOutput, result.Build.StandardError), raw: options.Verbosity >= 2);
                if (!result.Build.Succeeded)
                {
                    return ReportBuildFailure(result.Build, options, renderer);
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
            var compilation = Compile(input, imports, package, PerformanceOptions(options, renderer));
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                return 1;
            }

            if (!browser)
            {
                mode = compilation.ResolvePublishMode(options.Mode);
            }

            compilation = await LockNuGetAsync(compilation, package, resolvedTarget.RuntimeIdentifier, mode == ExecutableMode.NativeAot,
                options, renderer, cancellationToken);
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
                    EmitApplicationBitcode = emitBitcode,
                    Optimization = options.Optimization,
                    Processor = options.Processor,
                    App = ReadApp(compilation, input, package)
                },
                cancellationToken);
            renderer.PrintProcessOutput(new ProcessResult(build.Succeeded ? 0 : 1, build.StandardOutput, build.StandardError), raw: options.Verbosity >= 2);
            if (!build.Succeeded)
            {
                return ReportBuildFailure(build, options, renderer);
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

    /// <summary>Finds the source file or the package of a command.</summary>
    /// <param name="options">The options of the command.</param>
    /// <param name="renderer">Receives the error when there is no input.</param>
    /// <param name="package">The package, or <see langword="null"/> for a single file.</param>
    /// <param name="writeLock">Whether <c>vela.lock</c> may be created or brought up to date. A command that only looks leaves it.</param>
    private static string? ResolveInput(CommandOptions options, VelaConsoleRenderer renderer, out VelaPackageGraph? package, bool writeLock = true)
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
            package = VelaPackageResolver.Resolve(fullPath, writeLockFile: writeLock && !options.Locked);
            if (options.Locked)
            {
                VelaPackageResolver.EnsureLockIsCurrent(package, VelaPackageResolver.ReadLock(package.Root.ManifestPath));
            }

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

    private static VelaCompilation Compile(string inputPath, IReadOnlyList<VelaLibraryImport>? imports = null, VelaPackageGraph? package = null, VelaCompileOptions? options = null)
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

    private static string FindRuntimeProject() => FindAdapterRuntimeProject("runtime", "Vela.Runtime")
        ?? throw new VelaPackageException($"The folder 'runtime' is not beside the compiler, in '{AppContext.BaseDirectory}'. Reinstall Vela with an installer or a portable archive.");

    private static VelaBuildService CreateBuildService() =>
        new(
            FindRuntimeProject(),
            FindUiRuntimeProject(),
            FindHttpRuntimeProject(),
            FindGrpcRuntimeProject(),
            FindSqliteRuntimeProject(),
            FindPostgresRuntimeProject(),
            FindAdapterRuntimeProject("duckdb-runtime", "Vela.DuckDb.Runtime"),
            FindAdapterRuntimeProject("yaml-runtime", "Vela.Yaml.Runtime"),
            FindAdapterRuntimeProject("app-runtime", "Vela.App.Runtime"));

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

    /// <summary>
    /// Returns a runtime project of this compiler, or null when it is missing. Its place depends only on where the compiler is.
    /// </summary>
    private static string? FindAdapterRuntimeProject(string installedFolder, string projectFolderName)
    {
        var file = $"{projectFolderName}.csproj";
        var installed = Path.Combine(AppContext.BaseDirectory, installedFolder, file);
        if (File.Exists(installed))
        {
            return installed;
        }

        return FindRepositorySources(AppContext.BaseDirectory) is { } sources && Path.Combine(sources, projectFolderName, file) is var project && File.Exists(project)
            ? project
            : null;
    }

    /// <summary>
    /// Returns the folder <c>src</c> of the repository when the compiler is a development build, or null for any other place. .NET
    /// writes it below <c>src/Vela.Cli/bin</c>, below <c>tests/Vela.Cli.Tests/bin</c> for its tests, or below
    /// <c>artifacts/bin/Vela.Cli</c> with <c>--artifacts-path</c>.
    /// </summary>
    internal static string? FindRepositorySources(string compilerDirectory)
    {
        for (var directory = new DirectoryInfo(compilerDirectory); directory is not null; directory = directory.Parent)
        {
            var repository = directory switch
            {
                { Name: "bin", Parent: { Name: "Vela.Cli" or "Vela.Cli.Tests", Parent: { Name: "src" or "tests", Parent: var root } } } => root,
                { Name: "Vela.Cli" or "Vela.Cli.Tests", Parent: { Name: "bin", Parent.Parent: var root } } => root,
                _ => null
            };
            if (repository is not null)
            {
                return Path.Combine(repository.FullName, "src");
            }
        }

        return null;
    }

    /// <summary>Reports a failed publish. The .NET SDK writes its errors to the standard output, so both are searched.</summary>
    private static int ReportBuildFailure(BuildResult build, CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.Verbosity < 2)
        {
            renderer.Error("VEL9000", BuildFailureMessage(build));
        }

        return 1;
    }

    internal static string BuildFailureMessage(BuildResult build)
    {
        const StringSplitOptions clean = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        if (build.StandardError.Split(['\r', '\n'], clean).FirstOrDefault() is { } message)
        {
            return message;
        }

        // An SDK error reads "file(line): error CODE: text [project]".
        var errors = build.StandardOutput.Split(['\r', '\n'], clean)
            .Select(static line => (Line: line, Start: line.IndexOf(" error ", StringComparison.Ordinal)))
            .Where(static item => item.Start >= 0)
            .Select(static item => item.Line[(item.Start + 7)..].Split(" [", 2)[0])
            .Distinct(StringComparer.Ordinal).Take(3).ToArray();
        return (IsStaleNuGetLock(build.StandardOutput) ? StaleNuGetLockMessage + " " : "")
            + (errors.Length == 0 ? "The .NET SDK could not publish the program." : string.Join(Environment.NewLine, errors))
            + " Run with -vv to see the SDK diagnostics.";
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
        renderer.Detail("bench", "vela bench [file.vela | package] [--check] [--output file] [--compare file [--regression percent]]");
        renderer.Detail("nuget-lock", "vela nuget-lock [package] [--target rid] [--mode native-aot]");
        renderer.Detail("profile", "vela profile [file.vela | package] [--memory] [--gc] [--cpu] [--flamegraph file] [--profile-generate file] [-- arguments...]");
        renderer.Detail("analyze", "vela analyze --performance [file.vela | package]");
        renderer.Detail("performance", "build/check: --optimization-report, --explain, --memory-budget bytes, --profile-use file");
        renderer.Detail("ir", "vela ir file.vela --target hir|mir|llvm|bitcode");
        renderer.Detail("abi-check", "vela abi-check baseline.velaabi.json candidate.velaabi.json");
        renderer.Detail("portable", "vela portable file.vela --target llvm|native|object|shared|wasm32|wasi [--output directory]");
        renderer.Detail("build", "vela build [file.vela | package-directory] [--lib] [--output directory] [--target rid] [--mode native-aot | single-file | framework-dependent]");
        renderer.Detail(string.Empty, "A native build also accepts [--optimize speed | size] [--cpu x86-64-v3 | native]");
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
        renderer.Detail(string.Empty, "vela package source [url | none]  (shows, sets or removes your default registry)");
        renderer.Detail(string.Empty, "vela package trust --source url --fingerprint sha256");
        renderer.Detail(string.Empty, "vela package login [--source url]  (asks for the API key, or reads it from standard input or VELA_API_KEY)");
        renderer.Detail(string.Empty, "vela package push <archive.vpkg> [--source url]");
        renderer.Detail(string.Empty, "vela package logout [--source url]");
        renderer.Detail(string.Empty, "vela package search [query] [--source url]");
        renderer.Detail(string.Empty, "vela package add <name>[@range] [package-directory] [--source url]");
        renderer.Detail(string.Empty, "vela package restore [package-directory] [--locked] [--offline]  (everything the project needs, as locked in vela.lock)");
        renderer.Detail(string.Empty, "vela package restore <name> [--version range] [--source url]");
        renderer.Detail(string.Empty, "vela package remove <name> [package-directory]");
        renderer.Detail(string.Empty, "vela package update [package-directory] | <name> --version range [--source url]");
        renderer.Detail(string.Empty, "vela package outdated [package-directory] [--source url]");
        renderer.Detail(string.Empty, "add, restore and update accept --trusted-root root.json or --allow-unsigned");
        renderer.Detail("--locked", "check, run, test, build and package restore fail instead of creating or changing a lock file. Use it in CI.");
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

    /// <summary>Gets the root fingerprint given to 'vela package trust'.</summary>
    public string? Fingerprint { get; init; }

    /// <summary>Gets whether a command fails instead of creating or changing a lock file.</summary>
    public bool Locked { get; init; }

    /// <summary>Gets whether a restore may use only the package cache.</summary>
    public bool Offline { get; init; }

    /// <summary>Gets what a native build prefers.</summary>
    public NativeOptimization? Optimization { get; init; }

    /// <summary>Gets the oldest processor that a native build has to run on.</summary>
    public string? Processor { get; init; }

    public bool HasNativeOptions => Optimization is not null || Processor is not null;
    public bool ProfileMemory { get; init; }
    public bool ProfileGc { get; init; }
    public bool ProfileCpu { get; init; }
    public string? ProfileOutput { get; init; }
    public string? FoldedStacksPath { get; init; }
    public string? ProfileInput { get; init; }
    public bool ReportOptimizations { get; init; }
    public bool Explain { get; init; }
    public long? MemoryBudget { get; init; }
    public string? Compare { get; init; }
    public double? Regression { get; init; }

    public static CommandOptions Parse(string[] arguments)
    {
        string? command = null;
        string? subCommand = null;
        string? input = null;
        string? secondaryInput = null;
        string? output = null;
        string? target = null;
        ExecutableMode? mode = null;
        NativeOptimization? optimization = null;
        string? processor = null;
        string? source = null;
        string? apiKey = null;
        string? versionOverride = null;
        string? trustedRootPath = null;
        string? fingerprint = null;
        var allowUnsigned = false;
        var locked = false;
        var offline = false;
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
        var profileMemory = false;
        var profileGc = false;
        var profileCpu = false;
        var report = false;
        var explain = false;
        var performance = false;
        long? budget = null;
        string? folded = null;
        string? generate = null;
        string? use = null;
        string? compare = null;
        double? regression = null;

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

            if (argument == "--locked")
            {
                locked = true;
                continue;
            }

            if (argument == "--offline")
            {
                offline = true;
                continue;
            }

            switch (argument)
            {
                case "--memory": profileMemory = true; continue;
                case "--gc": profileGc = true; continue;
                case "--cpu" when command == "profile": profileCpu = true; continue;
                case "--optimization-report": report = true; continue;
                case "--explain": explain = true; continue;
                case "--performance": performance = true; continue;
            }

            if (argument is "--flamegraph" or "--profile-generate" or "--profile-use" or "--memory-budget" or "--compare" or "--regression")
            {
                if (++index >= arguments.Length || arguments[index].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(arguments[index]))
                {
                    throw new ArgumentException($"Option '{argument}' requires a value.");
                }

                if (argument == "--regression")
                {
                    if (!double.TryParse(arguments[index], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var percent)
                        || !double.IsFinite(percent) || percent < 0)
                    {
                        throw new ArgumentException("--regression requires a non-negative percentage.");
                    }

                    regression = percent;
                }
                else if (argument == "--memory-budget")
                {
                    if (!long.TryParse(arguments[index], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes) || bytes < 1)
                    {
                        throw new ArgumentException("--memory-budget requires a positive byte count.");
                    }

                    budget = bytes;
                }
                else
                {
                    var path = Path.GetFullPath(arguments[index]);
                    if (argument == "--compare") { compare = path; }
                    else if (argument == "--profile-use") { use = path; }
                    else if (argument == "--profile-generate") { generate = path; }
                    else { folded = path; }
                }

                continue;
            }

            if (argument is "--output" or "--target" or "--mode" or "--optimize" or "--cpu" or "--color" or "--source" or "--api-key" or "--version" or "--trusted-root" or "--fingerprint")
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
                    case "--optimize": optimization = ParseOptimization(value); break;
                    case "--cpu": processor = value; break;
                    case "--color": color = ParseColorMode(value); break;
                    case "--source": source = value; break;
                    case "--api-key": apiKey = value; break;
                    case "--version": versionOverride = value; break;
                    case "--trusted-root": trustedRootPath = Path.GetFullPath(value); break;
                    case "--fingerprint": fingerprint = value; break;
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

        if ((compare is not null && command != "bench") || (regression is not null && compare is null))
        {
            throw new ArgumentException("Use 'vela bench --compare file [--regression percent]'.");
        }

        if ((profileGc || profileMemory || profileCpu || folded is not null || generate is not null) && command != "profile")
        {
            throw new ArgumentException("--memory, --gc, --flamegraph and --profile-generate require 'vela profile'.");
        }

        if (generate is not null && string.Equals(generate, folded, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Choose separate files for the call counts and folded stacks.");
        }

        if (IsProjectFile(generate) || IsProjectFile(folded) || (command == "bench" && IsProjectFile(output)))
        {
            throw new ArgumentException("Choose output files separate from Vela sources, manifests and lock files.");
        }

        if (compare is not null && string.Equals(compare, output, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Choose separate files for the benchmark baseline and the new measurements.");
        }

        static bool IsProjectFile(string? path) => path is not null &&
            (path.EndsWith(".vela", StringComparison.OrdinalIgnoreCase)
             || Path.GetFileName(path).Equals("vela.toml", StringComparison.OrdinalIgnoreCase)
             || Path.GetFileName(path).Equals("vela.lock", StringComparison.OrdinalIgnoreCase)
             || Path.GetFileName(path).Equals("vela.nuget.lock.json", StringComparison.OrdinalIgnoreCase));

        if (performance != (command == "analyze"))
        {
            throw new ArgumentException("Usage: vela analyze --performance [file.vela | package]");
        }

        if ((report || explain || use is not null || budget is not null)
            && (command is not ("analyze" or "check" or "build" or "publish") || buildLibrary
                || target is "desktop" or "web" or "android" or "wasm" or "wasm32" or "wasi" or "kernel-x86" or "realtime-x86" or "realtime-avr"))
        {
            throw new ArgumentException("Use performance reports with check, analyze, or a host application build.");
        }

        if (hasProgramArgumentSeparator && command is not ("run" or "profile"))
        {
            throw new ArgumentException("Program arguments after '--' are supported only by 'vela run' or 'vela profile'.");
        }

        if ((optimization is not null || processor is not null) && command is not ("build" or "publish"))
        {
            throw new ArgumentException("Options --optimize and --cpu are supported only by 'vela build' and 'vela publish'.");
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

        if ((trustedRootPath is not null || allowUnsigned) && (command != "package" || subCommand is not ("restore" or "add" or "update")))
        {
            throw new ArgumentException("Options --trusted-root and --allow-unsigned are supported only by 'vela package restore', 'add' and 'update'.");
        }

        if (locked && command is not ("check" or "vet" or "run" or "profile" or "test" or "build" or "publish" or "watch" or "workspace")
            && (command != "package" || subCommand != "restore"))
        {
            throw new ArgumentException("Option --locked is supported only by 'vela package restore' and by the commands that check, run, test or build a project.");
        }

        if (offline && (command != "package" || subCommand != "restore"))
        {
            throw new ArgumentException("Option --offline is supported only by 'vela package restore'. The commands that check, run, test or build a project never use the network for its packages.");
        }

        if (fingerprint is not null && (command != "package" || subCommand != "trust"))
        {
            throw new ArgumentException("Option --fingerprint is supported only by 'vela package trust'.");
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

        return new CommandOptions(command, subCommand, input, output, target, mode, source, apiKey, versionOverride, trustedRootPath, allowUnsigned, buildLibrary, formatCheck, formatWrite, denyWarnings, quiet, verbosity, color, programArguments, check, filter, coverage, secondaryInput, watchTest)
        {
            Fingerprint = fingerprint,
            ProfileMemory = profileMemory,
            ProfileGc = profileGc,
            ProfileCpu = profileCpu,
            FoldedStacksPath = folded,
            ProfileOutput = generate,
            ProfileInput = use,
            ReportOptimizations = report || explain || performance,
            Explain = explain || performance,
            MemoryBudget = budget,
            Compare = compare,
            Regression = regression,
            Locked = locked,
            Offline = offline,
            Optimization = optimization,
            Processor = processor
        };
    }

    private static ExecutableMode ParseMode(string value) => value switch
    {
        "native-aot" => ExecutableMode.NativeAot,
        "single-file" => ExecutableMode.SingleFile,
        "framework-dependent" => ExecutableMode.FrameworkDependent,
        _ => throw new ArgumentException("The build mode must be 'native-aot', 'single-file', or 'framework-dependent'.")
    };

    private static NativeOptimization ParseOptimization(string value) => value switch
    {
        "speed" => NativeOptimization.Speed,
        "size" => NativeOptimization.Size,
        _ => throw new ArgumentException("The build is optimized for 'speed' or 'size'.")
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
            },
            // On a build server the default enrichers turn ANSI on again, even with NO_COLOR or --color never.
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
        });
        if (Console.IsOutputRedirected)
        {
            // A file has no width. The library assumes 80 columns, which splits paths and locations in the logs of a build server.
            _console.Profile.Width = int.MaxValue;
        }
    }

    public void Title(string title) => _console.MarkupLine($"[bold deepskyblue1]{Escape(title)}[/]");

    public void Status(string verb, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[bold {StatusColor(verb)}]{Escape(verb),12}[/] {Escape(message)}");
        }
    }

    public void Success(string verb, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[bold green]{Escape(verb),12}[/] [green]{Escape(message)}[/]");
        }
    }

    public void Detail(string label, string message)
    {
        if (!_options.Quiet)
        {
            _console.MarkupLine($"[dim {DetailColor(label)}]{Escape(label),12}[/] {Escape(message)}");
        }
    }

    /// <summary>Writes an error. The lines after the first one are indented, so that none of them looks like another message.</summary>
    public void Error(string code, string message) =>
        _console.MarkupLine($"[bold red]error {Escape(code)}:[/] {string.Join("\n  ", message.Split(["\r\n", "\n"], StringSplitOptions.None).Select(Escape))}");

    public void PrintDiagnostics(VelaCompilation compilation)
    {
        foreach (var diagnostic in compilation.Diagnostics.OrderBy(static diagnostic => diagnostic.Span.Start))
        {
            var mapped = compilation.MapDiagnostic(diagnostic);
            var location = mapped.Source.GetLocation(mapped.Diagnostic.Span);
            var severity = mapped.Diagnostic.Severity == DiagnosticSeverity.Error ? "red" : "yellow";
            _console.MarkupLine($"[bold {severity}]{mapped.Diagnostic.Severity.ToString().ToLowerInvariant()} {Escape(mapped.Diagnostic.Code)}:[/] {Escape(mapped.Diagnostic.Message)} [dim]at {Escape(location.FilePath)}:{location.Line}:{location.Column}[/]");
            var excerpt = SourceExcerpt.Create(mapped.Source, mapped.Diagnostic.Span);
            _console.MarkupLine($"[dim]  |[/]");
            _console.MarkupLine($"[dim]{location.Line,2} |[/] {Highlight(TerminalText.Plain(excerpt.Text))}");
            _console.MarkupLine($"[dim]  |[/] [bold {severity}]{new string(' ', excerpt.Column)}^{new string('~', excerpt.Length - 1)}[/]");

            if (!string.IsNullOrWhiteSpace(mapped.Diagnostic.Help))
            {
                _console.MarkupLine($"[dim]  = help:[/] {Escape(mapped.Diagnostic.Help)}");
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
                _console.MarkupLine($"[dim]dotnet:[/] {Escape(line)}");
            }
        }

        if (!includeStandardError)
        {
            return;
        }

        foreach (var line in SplitLines(result.StandardError))
        {
            _console.MarkupLine($"[yellow]dotnet:[/] {Escape(line)}");
        }
    }

    private static string Escape(string text) => Markup.Escape(TerminalText.Plain(text));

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
            if (source[index] == '#' || (source[index] == '/' && index + 1 < source.Length && source[index + 1] == '/'))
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
                var style = token is "fn" or "let" or "var" or "const" or "return" or "if" or "else" or "for" or "in" or "while" or "break" or "continue" or "switch" or "match" or "case" or "default" or "record" or "class" or "struct" or "interface" or "enum" or "public" or "ffi" or "include" or "implements"
                    or "as" or "async" or "await" or "assert" or "defer" or "try" or "catch" or "finally" or "true" or "false" or "nil"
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
