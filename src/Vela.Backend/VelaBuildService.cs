using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Security;
using Vela.Backend.Abi;
using Vela.Backend.Capabilities;

namespace Vela.Backend;

/// <summary>Writes generated source projects and invokes the local .NET publishing toolchain.</summary>
public sealed class VelaBuildService
{
    // What a valid program can cause in its C# code: code after a return, a variable that nothing reads, a value that is
    // assigned to itself or compared with itself, and a condition that assigns a constant.
    internal const string AllowedWarnings = "CS0162;CS0168;CS0219;CS0665;CS1717;CS1718";

    private readonly string _runtimeProjectPath;
    private readonly string? _uiRuntimeProjectPath;
    private readonly string? _httpRuntimeProjectPath;
    private readonly string? _grpcRuntimeProjectPath;
    private readonly string? _sqliteRuntimeProjectPath;
    private readonly string? _postgresRuntimeProjectPath;
    private readonly string? _duckDbRuntimeProjectPath;
    private readonly string? _yamlRuntimeProjectPath;
    private readonly string? _appRuntimeProjectPath;
    private readonly string? _globalJsonPath;
    private VelaCapabilityCatalog? _capabilityCatalog;

    public VelaBuildService(
        string runtimeProjectPath,
        string? uiRuntimeProjectPath = null,
        string? httpRuntimeProjectPath = null,
        string? grpcRuntimeProjectPath = null,
        string? sqliteRuntimeProjectPath = null,
        string? postgresRuntimeProjectPath = null,
        string? duckDbRuntimeProjectPath = null,
        string? yamlRuntimeProjectPath = null,
        string? appRuntimeProjectPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeProjectPath);
        _runtimeProjectPath = Path.GetFullPath(runtimeProjectPath);
        if (!File.Exists(_runtimeProjectPath))
        {
            throw new FileNotFoundException("The Vela runtime project was not found.", _runtimeProjectPath);
        }

        if (uiRuntimeProjectPath is not null)
        {
            _uiRuntimeProjectPath = Path.GetFullPath(uiRuntimeProjectPath);
            if (!File.Exists(_uiRuntimeProjectPath))
            {
                throw new FileNotFoundException("The Vela UI runtime project was not found.", _uiRuntimeProjectPath);
            }
        }

        if (httpRuntimeProjectPath is not null)
        {
            _httpRuntimeProjectPath = Path.GetFullPath(httpRuntimeProjectPath);
            if (!File.Exists(_httpRuntimeProjectPath))
            {
                throw new FileNotFoundException("The Vela HTTP runtime project was not found.", _httpRuntimeProjectPath);
            }
        }

        if (grpcRuntimeProjectPath is not null)
        {
            _grpcRuntimeProjectPath = Path.GetFullPath(grpcRuntimeProjectPath);
            if (!File.Exists(_grpcRuntimeProjectPath))
            {
                throw new FileNotFoundException("The Vela gRPC runtime project was not found.", _grpcRuntimeProjectPath);
            }
        }

        if (sqliteRuntimeProjectPath is not null)
        {
            _sqliteRuntimeProjectPath = Path.GetFullPath(sqliteRuntimeProjectPath);
            if (!File.Exists(_sqliteRuntimeProjectPath))
            {
                throw new FileNotFoundException("The Vela SQLite runtime project was not found.", _sqliteRuntimeProjectPath);
            }
        }

        if (postgresRuntimeProjectPath is not null)
        {
            _postgresRuntimeProjectPath = Path.GetFullPath(postgresRuntimeProjectPath);
            if (!File.Exists(_postgresRuntimeProjectPath))
            {
                throw new FileNotFoundException("The Vela PostgreSQL runtime project was not found.", _postgresRuntimeProjectPath);
            }
        }

        _duckDbRuntimeProjectPath = duckDbRuntimeProjectPath is null ? null : Path.GetFullPath(duckDbRuntimeProjectPath);
        _yamlRuntimeProjectPath = yamlRuntimeProjectPath is null ? null : Path.GetFullPath(yamlRuntimeProjectPath);
        _appRuntimeProjectPath = appRuntimeProjectPath is null ? null : Path.GetFullPath(appRuntimeProjectPath);
        _globalJsonPath = FindFileInAncestors(Path.GetDirectoryName(_runtimeProjectPath)!, "global.json");
    }

    /// <summary>Gets the reason to refuse the options of the native compiler in a build that does not use it.</summary>
    public static string NativeOptionsMessage =>
        "Only a native program can be optimized for a size or a processor. Omit --optimize and --cpu. A program that uses the .NET runtime adapts to the processor when it runs, or can be native with --mode native-aot.";

    public async Task<BuildResult> BuildAsync(VelaCompilation compilation, BuildOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(options);
        if (compilation.HasErrors || compilation.GeneratedSource is null)
        {
            throw new InvalidOperationException("Cannot build source that contains compiler errors.");
        }

        compilation = compilation.WithoutLocalPaths();
        var target = BuildTargetResolver.Resolve(options.RuntimeIdentifier);
        var publishMode = compilation.ResolvePublishMode(options.Mode);
        var browser = target.RuntimeIdentifier == "browser-wasm";
        if (options.EmitApplicationBitcode && (!browser || publishMode != ExecutableMode.NativeAot))
        {
            throw new ArgumentException("Application bitcode requires browser-wasm AOT.", nameof(options));
        }

        if ((options.Optimization is not null || options.Processor is not null) && (browser || publishMode != ExecutableMode.NativeAot || options.AndroidTools is not null))
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty, NativeOptionsMessage);
        }

        if (options.Processor is { } processor && BuildTargetResolver.FindProcessorMistake(target, processor) is { } mistake)
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty, mistake);
        }

        if (browser && (options.ArtifactKind != VelaArtifactKind.Application || compilation.RequiresGui ||
            compilation.RequiresGrpc || compilation.RequiresPostgres || compilation.RequiresDuckDb || compilation.RequiresSqlite ||
            compilation.RequiresHttp))
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty,
                "browser-wasm supports managed applications without desktop, server or database adapters.");
        }

        if (browser && publishMode == ExecutableMode.SingleFile)
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty, "browser-wasm publishes a web directory. Omit --mode single-file.");
        }

        if (!browser && publishMode == ExecutableMode.NativeAot && options.AndroidTools is null
            && BuildTargetResolver.NativeAotSupport(target) is (false, var unsupportedReason))
        {
            // Fail in milliseconds with the actionable reason instead of after minutes of raw SDK errors.
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty, unsupportedReason);
        }
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        if (compilation.RequiresApp)
        {
            options = options with { App = options.App ?? VelaAppInfo.Default(options.ApplicationName) };
        }

        var app = browser ? options.App : null;

        // The staging workspace is stable per output/target/mode, so NuGet restore, the C# compiler and ILC
        // reuse their intermediates, and an unchanged program skips the SDK entirely.
        using var workspace = AcquireWorkspace(
            options.EmitApplicationBitcode ? "llvm" : "publish",
            outputDirectory,
            target.RuntimeIdentifier,
            publishMode.ToString(),
            options.ArtifactKind.ToString(),
            options.ApplicationName);
        var layout = WriteSourceProject(compilation, options with { OutputDirectory = workspace.Root, RuntimeIdentifier = target.RuntimeIdentifier });
        var arguments = CreatePublishArguments(layout, target.RuntimeIdentifier, publishMode, options.ArtifactKind);
        if (!browser && publishMode == ExecutableMode.NativeAot)
        {
            // A package for Android has a library for each processor, so their size counts more.
            arguments.Add("-p:OptimizationPreference=" + (options.AndroidTools is null ? options.Optimization ?? NativeOptimization.Speed : NativeOptimization.Size));
            if (options.Processor is not null)
            {
                arguments.Add("-p:IlcInstructionSet=" + options.Processor);
            }
        }

        if (options.AndroidTools is not null)
        {
            // The SDK does not install a workload for this: it links the runtime for Android with the compiler of the NDK.
            arguments.AddRange(["-p:DisableUnsupportedError=true", "-p:PublishAotUsingRuntimePack=true", "-p:CppCompilerAndLinker=clang" + (OperatingSystem.IsWindows() ? ".exe" : ""),
                "-p:SysRoot=" + Path.Combine(Path.GetDirectoryName(options.AndroidTools)!, "sysroot"), "-p:ConcurrentGarbageCollection=false"]);
        }

        if (publishMode == ExecutableMode.SingleFile && compilation.NuGet.Count != 0)
        {
            // This analyzer adds a package of the SDK to the project, so the lock of the target would not match.
            arguments.Add("-p:EnableSingleFileAnalyzer=false");
        }

        if (compilation.RequiresDuckDb && publishMode == ExecutableMode.NativeAot)
        {
            arguments.Add("-p:VelaNativeDuckDb=true");
        }

        var fingerprint = VelaBuildCache.Key(layout.InputFingerprint, string.Join('\n', arguments), browser ? BrowserLauncher + CompressedLoader + BrowserPage + "assets-v2" + (app is null ? "" : VelaAppSite.Fingerprint(app)) : options.App?.FilesFingerprint() ?? string.Empty);
        var stampPath = Path.Combine(workspace.Root, OutputStampFileName);
        if (TryGetCurrentArtifacts(stampPath, fingerprint) is { } cachedArtifact)
        {
            return options.ArtifactKind == VelaArtifactKind.Application
                ? new BuildResult(true, target.RuntimeIdentifier, cachedArtifact, string.Empty, string.Empty, UpToDate: true)
                : new BuildResult(true, target.RuntimeIdentifier, null, string.Empty, string.Empty, cachedArtifact, UpToDate: true);
        }

        if (!browser && publishMode == ExecutableMode.NativeAot && options.AndroidTools is null
            && await VelaNativeLinker.FindAsync(target.Architecture, cancellationToken) is null)
        {
            // The SDK says this only after it compiled the whole program, and with a link instead of the steps.
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty,
                VelaNativeLinker.MissingMessage(target.OperatingSystem, target.Architecture));
        }

        VelaBuildCache.InvalidateStamp(stampPath);
        ResetDirectory(layout.PublishDirectory);
        if (compilation.NuGetLock is not null)
        {
            arguments.Add("-p:RestoreForce=true");
        }

        var browserAot = browser && publishMode == ExecutableMode.NativeAot;
        var proof = Path.Combine(layout.SourceDirectory, "vela-aot.stamp");
        if (browserAot)
        {
            File.Delete(proof);
            File.Delete(Path.Combine(layout.SourceDirectory, "vela-application.bc"));
        }

        var process = await RunDotnetAsync(arguments, layout.SourceDirectory, cancellationToken, options.AndroidTools);
        if (process.ExitCode != 0)
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput, process.StandardError);
        }

        var applicationName = SanitizeApplicationName(options.ApplicationName);
        var artifacts = layout.PublishDirectory;
        if (browser)
        {
            if (browserAot && !File.Exists(proof))
            {
                return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput,
                    "The SDK did not link WebAssembly AOT code. Install wasm-tools for the selected SDK or omit --mode native-aot.");
            }

            if (options.EmitApplicationBitcode)
            {
                var source = Path.Combine(layout.SourceDirectory, "vela-application.bc");
                if (!File.Exists(source) || !IsLlvmBitcode(source))
                {
                    return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput,
                        "The SDK did not emit LLVM bitcode for this application.");
                }

                var directory = Directory.CreateDirectory(Path.Combine(artifacts, "bitcode")).FullName;
                var module = Path.Combine(directory, applicationName + ".bc");
                File.Copy(source, module);
                var bitcode = CommitPublishedArtifacts(directory, module, outputDirectory, browser: true);
                WriteOutputStamp(stampPath, fingerprint, bitcode);
                return new BuildResult(true, target.RuntimeIdentifier, bitcode.Primary, process.StandardOutput, process.StandardError);
            }

            artifacts = Path.Combine(artifacts, "wwwroot");
            if (!File.Exists(Path.Combine(artifacts, "_framework", "dotnet.js")))
            {
                return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput, "Missing .NET WebAssembly browser assets.");
            }

            if (app is null)
            {
                var launcher = PackBrowserModules(artifacts) + BrowserLauncher;
                File.WriteAllText(Path.Combine(artifacts, "vela-main.js"), launcher);
                File.WriteAllText(Path.Combine(artifacts, "index.html"), BrowserPage);
            }
            else
            {
                VelaAppSite.RemoveUnusedFiles(artifacts);
                VelaAppSite.Write(artifacts, app, PackBrowserModules(artifacts));
            }
        }

        else if (compilation.RequiresApp && options.AndroidTools is null)
        {
            options.App!.CopyFiles(artifacts);
        }

        var primaryArtifact = browser ? Path.Combine(artifacts, "index.html")
            : options.ArtifactKind == VelaArtifactKind.Application
            ? FindPrimaryExecutable(layout.PublishDirectory, applicationName)
            : FindPrimaryLibrary(layout.PublishDirectory, applicationName);
        if (primaryArtifact is null)
        {
            var kind = options.ArtifactKind == VelaArtifactKind.Application ? "executable" : "shared library";
            var message = $"The publish output did not contain the expected {kind} for '{applicationName}'.";
            return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput, AppendError(process.StandardError, message));
        }

        // Publish modes and application names have separate SDK caches but can share a single site.
        var siteKey = browser ? Path.Combine(CacheDirectory, "browser-sites",
            VelaBuildCache.Key(Path.TrimEndingDirectorySeparator(outputDirectory))) : null;
        using var siteLock = siteKey is null ? null : VelaBuildCache.TryLock(siteKey);
        VelaBrowserAssets? site = null;
        if (siteKey is not null)
        {
            if (siteLock is null)
            {
                return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput,
                    "Another Vela process is publishing to this web directory.");
            }

            site = new VelaBrowserAssets(outputDirectory, Path.Combine(siteKey, OutputStampFileName));
            if (site.Check(artifacts) is { } conflict)
            {
                return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput,
                    $"Cannot replace web asset '{conflict}'. Use a separate output directory.");
            }
        }

        var committed = CommitPublishedArtifacts(artifacts, primaryArtifact, outputDirectory, browser);
        site?.Complete();
        WriteOutputStamp(stampPath, fingerprint, committed);
        return options.ArtifactKind == VelaArtifactKind.Application
            ? new BuildResult(true, target.RuntimeIdentifier, committed.Primary, process.StandardOutput, process.StandardError)
            : new BuildResult(true, target.RuntimeIdentifier, null, process.StandardOutput, process.StandardError, committed.Primary);
    }

    /// <summary>
    /// Builds a program for <c>vela run</c> in a stable per-input workspace. When neither the generated code
    /// nor the linked runtime changed since the last successful build, the SDK is not invoked at all.
    /// </summary>
    /// <param name="compilation">The error-free compilation to run.</param>
    /// <param name="applicationName">The program name.</param>
    /// <param name="identity">A stable identity for the program, such as the full path of its entry file.</param>
    /// <param name="cancellationToken">Cancels the build and kills the SDK process tree.</param>
    /// <returns>The prepared program; dispose it after the program exits to release the workspace.</returns>
    public Task<VelaRunPreparation> PrepareRunAsync(
        VelaCompilation compilation,
        string applicationName,
        string identity,
        CancellationToken cancellationToken = default) =>
        PrepareRunAsync(compilation, applicationName, identity, null, cancellationToken);

    /// <summary>Builds a program for <c>vela run</c>. With <paramref name="app"/>, a program of <c>vela.core.app</c> opens a window.</summary>
    public async Task<VelaRunPreparation> PrepareRunAsync(
        VelaCompilation compilation,
        string applicationName,
        string identity,
        VelaAppInfo? app,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);

        var workspace = AcquireWorkspace("run", identity, applicationName);
        try
        {
            var layout = WriteSourceProject(compilation, new BuildOptions(applicationName, workspace.Root, Mode: ExecutableMode.FrameworkDependent) { App = app });
            var outputDirectory = Path.Combine(workspace.Root, "app");
            var entryAssembly = Path.Combine(outputDirectory, layout.AssemblyName + ".dll");
            var stampPath = Path.Combine(workspace.Root, OutputStampFileName);
            // A framework-dependent run needs the SDK sidecars and all copied dependencies.
            // A surviving entry DLL alone cannot establish that a temporary workspace is usable.
            if (string.Equals(TryGetCurrentArtifacts(stampPath, layout.InputFingerprint), entryAssembly, StringComparison.Ordinal))
            {
                return new VelaRunPreparation(true, true, entryAssembly, EmptyProcessResult) { Lease = workspace };
            }

            VelaBuildCache.InvalidateStamp(stampPath);
            var arguments = new List<string> { "build", layout.ProjectPath, "--configuration", "Release",
                "--output", outputDirectory, "--nologo", "--verbosity", "quiet" };
            if (compilation.NuGetLock is not null)
            {
                // A changed lock invalidates Vela's stamp but can still hit NuGet's project-only no-op cache.
                arguments.Add("-p:RestoreForce=true");
            }

            var process = await RunDotnetAsync(arguments, layout.SourceDirectory, cancellationToken);
            if (process.ExitCode != 0 || !File.Exists(entryAssembly))
            {
                workspace.Dispose();
                return new VelaRunPreparation(false, false, null, process);
            }

            var outputs = Directory.EnumerateFiles(outputDirectory, "*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint,
                RecurseSubdirectories = true,
                IgnoreInaccessible = false
            }).ToList();
            if (!outputs.Contains(Path.ChangeExtension(entryAssembly, ".runtimeconfig.json"), StringComparer.Ordinal)
                || !outputs.Contains(Path.ChangeExtension(entryAssembly, ".deps.json"), StringComparer.Ordinal))
            {
                workspace.Dispose();
                return new VelaRunPreparation(false, false, null,
                    new ProcessResult(1, process.StandardOutput, "The .NET SDK omitted the runtime configuration or dependency manifest."));
            }

            WriteOutputStamp(stampPath, layout.InputFingerprint, new CommittedArtifacts(entryAssembly, outputs));
            return new VelaRunPreparation(true, false, entryAssembly, process) { Lease = workspace };
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs a built program attached to the caller's console: output streams live, standard input works,
    /// and the program's working directory is the caller's. Cancellation kills the program's process tree.
    /// </summary>
    /// <param name="entryAssemblyPath">The program assembly produced by <see cref="PrepareRunAsync"/>.</param>
    /// <param name="programArguments">Arguments passed to the program.</param>
    /// <param name="cancellationToken">Cancels the program.</param>
    /// <returns>The program's exit code.</returns>
    public static Task<int> RunInteractiveAsync(
        string entryAssemblyPath,
        IReadOnlyList<string> programArguments,
        CancellationToken cancellationToken = default) =>
        RunInteractiveAsync(entryAssemblyPath, programArguments, null, cancellationToken);

    /// <summary>Optionally report child CPU time and peak resident memory when supported by the host.</summary>
    public static async Task<int> RunInteractiveAsync(
        string entryAssemblyPath,
        IReadOnlyList<string> programArguments,
        Action<TimeSpan?, long?>? onExit,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryAssemblyPath);
        ArgumentNullException.ThrowIfNull(programArguments);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = VelaTools.Dotnet(),
                WorkingDirectory = Environment.CurrentDirectory,
                UseShellExecute = false
            }
        };
        process.StartInfo.ArgumentList.Add("exec");
        process.StartInfo.ArgumentList.Add(entryAssemblyPath);
        foreach (var argument in programArguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (!process.Start())
        {
            throw new InvalidOperationException("Unable to start the Vela program.");
        }

        await WaitForExitOrKillAsync(process, cancellationToken);
        if (onExit is not null)
        {
            // Some operating systems discard process statistics when the child is reaped.
            TimeSpan? cpu = null;
            long? peak = null;
            try
            {
                cpu = process.TotalProcessorTime;
                peak = process.PeakWorkingSet64;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
                // Missing optional counters must not replace the application's exit code.
            }

            onExit(cpu, peak);
        }

        return process.ExitCode;
    }

    /// <summary>Environment variable that chooses the directory in which Vela creates its build cache.</summary>
    public const string CacheDirectoryVariable = "VELA_BUILD_DIR";

    private static readonly Lazy<string?> UserCacheDirectory = new(FindCacheDirectory);

    /// <summary>
    /// Returns the directory that holds Vela's reusable build workspaces. Its content is compiled and executed, so
    /// other accounts must not be able to write there.
    /// </summary>
    /// <exception cref="VelaPackageException">No such directory exists and none was chosen.</exception>
    public static string CacheDirectory => UserCacheDirectory.Value ?? throw new VelaPackageException(
        $"Vela found no build directory that only the current user can write to. Set HOME to a writable directory, or set {CacheDirectoryVariable} to one that other accounts cannot change. Vela creates it if it does not exist.");

    private static string? FindCacheDirectory()
    {
        var chosen = Environment.GetEnvironmentVariable(CacheDirectoryVariable) is { Length: > 0 } value ? Path.GetFullPath(value) : null;
        if (OperatingSystem.IsWindows())
        {
            // The temporary directory of Windows belongs to the user.
            return chosen is null ? Path.Combine(Path.GetTempPath(), "vela") : Path.Combine(chosen, "vela-build");
        }

        // The administrator can change the files of any account, and HOME may still name the account that ran sudo.
        // These parents can only be written by the administrator.
        var parent = chosen ?? (!Environment.IsPrivilegedProcess
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vela")
            : OperatingSystem.IsMacOS() ? "/var/root/.vela" : "/var/cache/vela");
        if (!Path.IsPathRooted(parent))
        {
            return null;
        }

        const UnixFileMode onlyUser = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        // vela clean deletes the whole cache, so it never shares a directory with other files.
        var directory = Path.Combine(parent, chosen is null ? "build" : "vela-build");
        try
        {
            // Only the owner may change a mode, so these calls fail on a directory of somebody else.
            Directory.CreateDirectory(parent, onlyUser);
            var mode = File.GetUnixFileMode(parent);
            if (chosen is null)
            {
                File.SetUnixFileMode(parent, mode & ~(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
            }
            else if ((mode & UnixFileMode.OtherWrite) != 0)
            {
                // Another account could have prepared the cache. The mode of this directory is not Vela's to change.
                return null;
            }

            Directory.CreateDirectory(directory, onlyUser);
            File.SetUnixFileMode(directory, onlyUser);
            return directory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns the file that keeps the generated bodies of a package, or null without a build directory. Test builds
    /// contain more files and use their own.
    /// </summary>
    public static string? GetDeclarationCachePath(string manifestPath, bool testMode) => UserCacheDirectory.Value is not { } cache
        ? null
        : Path.Combine(cache, "declarations", VelaBuildCache.Key(Path.GetFullPath(manifestPath), testMode ? "test" : "build") + ".bin");

    /// <summary>Publishes a Vela library and writes its ABI manifest beside the native artifact.</summary>
    public async Task<VelaLibraryBuildResult> BuildLibraryAsync(
        VelaLibraryCompilation compilation,
        BuildOptions options,
        string packageVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageVersion);
        if (compilation.Compilation.HasErrors || compilation.Compilation.GeneratedSource is null)
        {
            throw new InvalidOperationException("Cannot build a library source that contains compiler errors.");
        }

        var build = await BuildAsync(
            compilation.Compilation,
            options with { ArtifactKind = VelaArtifactKind.SharedLibrary, Mode = ExecutableMode.NativeAot },
            cancellationToken);
        if (!build.Succeeded || build.LibraryPath is null)
        {
            return new VelaLibraryBuildResult(build, null);
        }

        var artifactDirectory = Path.GetDirectoryName(build.LibraryPath)!;
        var sanitizedName = SanitizeApplicationName(options.ApplicationName);
        var manifest = VelaAbiManifest.Create(
            options.ApplicationName,
            packageVersion,
            build.RuntimeIdentifier,
            Path.GetFileName(build.LibraryPath),
            compilation.Exports,
            VelaAbiManifest.RequiredVersion(compilation.Exports));
        var manifestPath = Path.Combine(artifactDirectory, $"{sanitizedName}.velaabi.json");
        manifest.Write(manifestPath);
        File.WriteAllText(
            Path.Combine(artifactDirectory, $"{sanitizedName}.h"),
            VelaAbiHeaderWriter.Write(manifest));
        return new VelaLibraryBuildResult(build, manifest);
    }

    /// <summary>Resolve the generated app in isolation and commit a new lock only after successful restore.</summary>
    public async Task<ProcessResult> LockNuGetAsync(VelaCompilation compilation, string destination,
        string? runtimeIdentifier, CancellationToken cancellationToken) =>
        await LockNuGetAsync(compilation, destination, runtimeIdentifier, false, cancellationToken);

    /// <summary>Resolve a separate lock for the SDK tools used by AOT publishing.</summary>
    public async Task<ProcessResult> LockNuGetAsync(VelaCompilation compilation, string destination,
        string? runtimeIdentifier, bool native, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var folder = Directory.CreateDirectory(Path.Combine(CacheDirectory, "restore", Guid.NewGuid().ToString("N")));
        try
        {
            var project = WriteSourceProject(compilation with { GenerateNuGetLock = true, NuGetLock = null },
                new BuildOptions("VelaLock", folder.FullName, runtimeIdentifier ?? BuildTargetResolver.Auto,
                    native ? ExecutableMode.NativeAot : ExecutableMode.FrameworkDependent));
            var args = new List<string> { "restore", project.ProjectPath, "--force-evaluate", "--verbosity", "quiet" };
            if (runtimeIdentifier is not null)
            {
                args.AddRange(["--runtime", runtimeIdentifier]);
            }

            if (runtimeIdentifier == "browser-wasm")
            {
                args.Add("-p:PublishTrimmed=true");
                args.Add(native ? "-p:RunAOTCompilation=true" : "-p:WasmBuildNative=false");
                if (!native) args.Add("-p:InvariantGlobalization=false");
            }
            else if (native)
            {
                args.AddRange(["-p:PublishAot=true", "-p:SelfContained=true"]);
            }

            var result = await RunDotnetAsync(args, project.SourceDirectory, cancellationToken);
            if (result.ExitCode == 0)
            {
                var source = Path.Combine(project.SourceDirectory, "vela.nuget.lock.json");
                var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(source, temporary);
                    File.Move(temporary, destination, overwrite: true);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }

            return result;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public GeneratedProject WriteSourceProject(VelaCompilation compilation, BuildOptions options)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(options);
        if (compilation.HasErrors || compilation.GeneratedSource is null)
        {
            throw new InvalidOperationException("Cannot generate a project for source that contains compiler errors.");
        }

        var applicationName = SanitizeApplicationName(options.ApplicationName);
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        var sourceDirectory = Path.Combine(outputDirectory, "source");
        var publishDirectory = Path.Combine(outputDirectory, "publish");
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(publishDirectory);
        IsolateFromParentDirectories(sourceDirectory);

        var sourcePath = Path.Combine(sourceDirectory, "Program.g.cs");
        var projectPath = Path.Combine(ResolveLinks(sourceDirectory), "Vela.Generated.csproj");
        var platform = !compilation.RequiresApp || options.App is null ? VelaAppPlatform.None
            : options.RuntimeIdentifier == "browser-wasm" ? VelaAppPlatform.Web
            : options.RuntimeIdentifier.StartsWith("linux-bionic-", StringComparison.Ordinal) ? VelaAppPlatform.Android : VelaAppPlatform.Desktop;
        // A program that runs from its workspace reads its images where they are.
        var appFiles = platform == VelaAppPlatform.None ? string.Empty
            : VelaAppProject.Write(sourceDirectory, options.App!, platform, options.RuntimeIdentifier == BuildTargetResolver.Auto ? options.App!.Folder : null);
        var projectFile = CreateProjectFile(applicationName, options.ArtifactKind, compilation, options.RuntimeIdentifier == "browser-wasm",
            options.Windowed && options.RuntimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase), platform, options.App);
        var globalJson = _globalJsonPath is null ? string.Empty : File.ReadAllText(_globalJsonPath);

        // Unchanged files keep their timestamps so MSBuild and NuGet restore stay incremental in reused workspaces.
        var inputsStampPath = Path.Combine(sourceDirectory, InputsStampFileName);
        var previousInputs = VelaBuildCache.ReadStamp(inputsStampPath);
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = WriteIfChanged(sourcePath, compilation.GeneratedSource, previousInputs.GetValueOrDefault("source")),
            ["nuget"] = compilation.NuGetLock is null ? string.Empty
                : WriteIfChanged(Path.Combine(sourceDirectory, "vela.nuget.lock.json"), compilation.NuGetLock, null),
            ["project"] = WriteIfChanged(projectPath, projectFile, previousInputs.GetValueOrDefault("project")),
            ["global"] = globalJson.Length == 0
                ? string.Empty
                : WriteIfChanged(Path.Combine(sourceDirectory, "global.json"), globalJson, previousInputs.GetValueOrDefault("global"))
        };
        VelaBuildCache.WriteStamp(inputsStampPath, inputs);

        var fingerprint = VelaBuildCache.Key(
            inputs["source"],
            inputs["project"],
            inputs["nuget"],
            "isolated-sdk-artifacts-v2",
            appFiles,
            inputs["global"],
            VelaBuildCache.RuntimeStamp(GetReferencedRuntimeProjects(compilation, platform == VelaAppPlatform.Desktop)));
        return new GeneratedProject(sourceDirectory, sourcePath, projectPath, publishDirectory, applicationName, fingerprint);
    }

    /// <summary>
    /// Follows every link in a path. NuGet writes the path to an indirect project with "..", and Linux and macOS follow links
    /// before "..", so that path would end in the wrong place from a directory such as /var on macOS.
    /// </summary>
    private static string ResolveLinks(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return directory;
        }

        var resolved = "/";
        foreach (var name in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(resolved, name);
            var target = Directory.ResolveLinkTarget(next, returnFinalTarget: false);
            resolved = target is null ? next : ResolveLinks(Path.GetFullPath(target.FullName));
        }

        return resolved;
    }

    /// <summary>
    /// The SDK searches every parent directory for these files and stops at the first one, so an unrelated file above
    /// the workspace could change the build or add code to it.
    /// </summary>
    private static void IsolateFromParentDirectories(string directory)
    {
        ReadOnlySpan<(string Name, string Content)> files =
        [
            ("Directory.Build.props", "<Project />"), ("Directory.Build.targets", "<Project />"),
            ("Directory.Packages.props", "<Project />"), ("Directory.Build.rsp", ""), (".editorconfig", "root = true\n")
        ];
        foreach (var (name, content) in files)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, content);
            }
        }
    }

    private static string WriteIfChanged(string path, string content, string? previousHash)
    {
        var hash = VelaBuildCache.HashText(content);
        if (!string.Equals(hash, previousHash, StringComparison.Ordinal) || !File.Exists(path))
        {
            File.WriteAllText(path, content);
        }

        return hash;
    }

    private IEnumerable<string> GetReferencedRuntimeProjects(VelaCompilation compilation, bool hasWindow)
    {
        yield return _runtimeProjectPath;
        if ((compilation.RequiresGui || hasWindow) && _uiRuntimeProjectPath is not null)
        {
            yield return _uiRuntimeProjectPath;
        }

        if (compilation.RequiresHttp && _httpRuntimeProjectPath is not null)
        {
            yield return _httpRuntimeProjectPath;
        }

        if (compilation.RequiresGrpc && _grpcRuntimeProjectPath is not null)
        {
            yield return _grpcRuntimeProjectPath;
        }

        if (compilation.RequiresSqlite && _sqliteRuntimeProjectPath is not null)
        {
            yield return _sqliteRuntimeProjectPath;
        }

        if (compilation.RequiresDuckDb && _duckDbRuntimeProjectPath is not null)
        {
            yield return _duckDbRuntimeProjectPath;
        }

        if (compilation.RequiresYaml && _yamlRuntimeProjectPath is not null)
        {
            yield return _yamlRuntimeProjectPath;
        }

        if (compilation.RequiresPostgres && _postgresRuntimeProjectPath is not null)
        {
            yield return _postgresRuntimeProjectPath;
        }

        if (compilation.RequiresApp && _appRuntimeProjectPath is not null)
        {
            yield return _appRuntimeProjectPath;
        }
    }

    private static string? FindFileInAncestors(string startDirectory, string fileName)
    {
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static Task<ProcessResult> RunGeneratedProjectAsync(
        GeneratedProject project,
        CancellationToken cancellationToken = default) =>
        RunGeneratedProjectAsync(project, [], cancellationToken);

    public static async Task<ProcessResult> RunGeneratedProjectAsync(
        GeneratedProject project,
        IReadOnlyList<string> programArguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(programArguments);
        var arguments = new List<string> { "run", "--configuration", "Release", "--project", project.ProjectPath };
        if (programArguments.Count > 0)
        {
            arguments.Add("--");
            arguments.AddRange(programArguments);
        }

        return await RunDotnetAsync(arguments, project.SourceDirectory, cancellationToken);
    }

    /// <summary>Finds the executable produced for an application without inferring an extension from a RID.</summary>
    public static string? FindPrimaryExecutable(string publishDirectory, string applicationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publishDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);

        var sanitizedName = SanitizeApplicationName(applicationName);
        foreach (var candidate in new[]
        {
            Path.Combine(publishDirectory, sanitizedName + ".exe"),
            Path.Combine(publishDirectory, sanitizedName)
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Finds the platform-native library output without parsing a runtime identifier.</summary>
    public static string? FindPrimaryLibrary(string publishDirectory, string applicationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publishDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);

        var sanitizedName = SanitizeApplicationName(applicationName);
        foreach (var candidate in new[]
        {
            Path.Combine(publishDirectory, sanitizedName + ".dll"),
            Path.Combine(publishDirectory, "lib" + sanitizedName + ".so"),
            Path.Combine(publishDirectory, sanitizedName + ".so"),
            Path.Combine(publishDirectory, "lib" + sanitizedName + ".dylib"),
            Path.Combine(publishDirectory, sanitizedName + ".dylib")
        })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private string CreateProjectFile(string applicationName, VelaArtifactKind artifactKind, VelaCompilation compilation, bool browser, bool windowed,
        VelaAppPlatform platform, VelaAppInfo? app)
    {
        var escapedRuntimePath = SecurityElement.Escape(_runtimeProjectPath) ?? throw new InvalidOperationException("Unable to escape the runtime project path.");
        var escapedApplicationName = SecurityElement.Escape(applicationName) ?? throw new InvalidOperationException("Unable to escape the application name.");
        var outputType = artifactKind == VelaArtifactKind.SharedLibrary ? "Library" : windowed ? "WinExe" : "Exe";
        var nativeLibraryProperty = artifactKind == VelaArtifactKind.SharedLibrary
            ? "                   <NativeLib>Shared</NativeLib>" + Environment.NewLine
            : string.Empty;

        if ((compilation.RequiresFrameworkDependentPublish || compilation.RequiresHttp || compilation.RequiresGrpc || compilation.RequiresPostgres) && artifactKind == VelaArtifactKind.SharedLibrary)
        {
            throw new InvalidOperationException("Applications using these runtime adapters cannot be published as shared libraries.");
        }

        var references = new List<string> { escapedRuntimePath };
        var extraProperties = new List<string>();
        if (platform != VelaAppPlatform.None)
        {
            extraProperties.Add(VelaAppProject.Properties(app!, platform));
        }

        if (compilation.RequiresGui || platform == VelaAppPlatform.Desktop)
        {
            if (_uiRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program opens a window, but the Vela UI runtime project was not located.");
            }

            references.Add(SecurityElement.Escape(_uiRuntimeProjectPath)
                ?? throw new InvalidOperationException("Unable to escape the UI runtime project path."));
            extraProperties.Add("<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>");
        }

        if (compilation.RequiresHttp)
        {
            if (_httpRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program imports vela.core.http/graphql, but the Vela HTTP runtime project was not located.");
            }

            references.Add(SecurityElement.Escape(_httpRuntimeProjectPath)
                ?? throw new InvalidOperationException("Unable to escape the HTTP runtime project path."));
        }

        if (compilation.RequiresGrpc)
        {
            if (_grpcRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program imports vela.core.grpc, but the Vela gRPC runtime project was not located.");
            }

            references.Add(SecurityElement.Escape(_grpcRuntimeProjectPath)
                ?? throw new InvalidOperationException("Unable to escape the gRPC runtime project path."));
        }

        if (compilation.RequiresSqlite)
        {
            if (_sqliteRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program imports vela.core.sqlite, but the Vela SQLite runtime project was not located.");
            }

            references.Add(SecurityElement.Escape(_sqliteRuntimeProjectPath)
                ?? throw new InvalidOperationException("Unable to escape the SQLite runtime project path."));
        }

        if (compilation.RequiresPostgres)
        {
            if (_postgresRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program imports vela.core.postgres, but the Vela PostgreSQL runtime project was not located.");
            }

            references.Add(SecurityElement.Escape(_postgresRuntimeProjectPath)
                ?? throw new InvalidOperationException("Unable to escape the PostgreSQL runtime project path."));
        }

        foreach (var (required, path, name) in new[]
        {
            (compilation.RequiresDuckDb, _duckDbRuntimeProjectPath, "DuckDB"),
            (compilation.RequiresYaml, _yamlRuntimeProjectPath, "YAML"),
            (compilation.RequiresApp, _appRuntimeProjectPath, "application")
        })
        {
            if (required)
            {
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException($"Missing {name} runtime project.", path);
                }

                references.Add(SecurityElement.Escape(path)!);
            }
        }

        var aotCompatible = compilation.NuGet.Count == 0 ? "true" : "false";
        var projectReferences = string.Join(
            Environment.NewLine,
            references.Select(path => $"                       <ProjectReference Include=\"{path}\" />"));

        // Framework/package allowlist comes from the ECDSA-signed SDK catalog (cached).
        // Adapter ProjectReferences remain the size-optimal path; catalog packages are emitted
        // only when an adapter project is unavailable so restore still works.
        var capabilities = CapabilityCatalog.Resolve(VelaCapabilityCatalog.CapabilitiesFor(compilation));
        var frameworkRefs = string.Join(
            Environment.NewLine,
            capabilities
                .SelectMany(static capability => capability.FrameworkReferences)
                .Distinct(StringComparer.Ordinal)
                .Select(static framework =>
                {
                    var escaped = SecurityElement.Escape(framework)
                        ?? throw new InvalidOperationException("Unable to escape a FrameworkReference.");
                    return $"                       <FrameworkReference Include=\"{escaped}\" />";
                }));

        var emitCatalogPackages = (compilation.RequiresSqlite && _sqliteRuntimeProjectPath is null)
            || (compilation.RequiresPostgres && _postgresRuntimeProjectPath is null);
        var packageRefs = emitCatalogPackages
            ? string.Join(
                Environment.NewLine,
                capabilities
                    .SelectMany(static capability => capability.PackageReferences)
                    .GroupBy(static package => package.Id, StringComparer.Ordinal)
                    .Select(static group => group.First())
                    .Select(static package =>
                    {
                        var id = SecurityElement.Escape(package.Id)
                            ?? throw new InvalidOperationException("Unable to escape a PackageReference id.");
                        var version = SecurityElement.Escape(package.Version)
                            ?? throw new InvalidOperationException("Unable to escape a PackageReference version.");
                        return $"                       <PackageReference Include=\"{id}\" Version=\"{version}\" />";
                    }))
            : string.Empty;

        if (compilation.GenerateNuGetLock || compilation.NuGetLock is not null)
        {
            extraProperties.Add("<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>");
            extraProperties.Add("<NuGetLockFilePath>$(MSBuildProjectDirectory)/vela.nuget.lock.json</NuGetLockFilePath>");
            if (!compilation.GenerateNuGetLock)
            {
                extraProperties.Add("<RestoreLockedMode>true</RestoreLockedMode>");
            }
        }

        var managedReferences = string.Join(Environment.NewLine, compilation.NuGet.Select((item, i) =>
            $"                       <PackageReference Include=\"{item.Id}\" Version=\"[{item.Version}]\" Aliases=\"VelaPackage{i}\" ExcludeAssets=\"analyzers;build;buildTransitive;buildMultitargeting;contentFiles\" />"));

        var propertyExtras = string.Join(
            Environment.NewLine,
            extraProperties.Select(static p => "                       " + p));

        return $"""
               <Project Sdk="{(browser ? "Microsoft.NET.Sdk.WebAssembly" : "Microsoft.NET.Sdk")}">
                 <PropertyGroup>
                   <OutputType>{outputType}</OutputType>
                   <TargetFramework>net10.0</TargetFramework>
                   <AssemblyName>{escapedApplicationName}</AssemblyName>
                   <Nullable>enable</Nullable>
                   <ImplicitUsings>enable</ImplicitUsings>
                   <!-- #line also refers to in-memory Vela sources that have no file to embed. -->
                   <EmbedUntrackedSources>false</EmbedUntrackedSources>
                   <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                   <NoWarn>$(NoWarn);{AllowedWarnings}</NoWarn>
                   <NuGetAudit>true</NuGetAudit>
                   <NuGetAuditMode>all</NuGetAuditMode>
                   <WarningsAsErrors>$(WarningsAsErrors);NU1900;NU1901;NU1902;NU1903;NU1904</WarningsAsErrors>
                   <IsAotCompatible>{aotCompatible}</IsAotCompatible>
                   <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                   {(browser ? "<WasmMainJSPath>vela-main.js</WasmMainJSPath><InvariantGlobalization>true</InvariantGlobalization>" : "")}
               {nativeLibraryProperty}{propertyExtras}
                 </PropertyGroup>
                 <ItemGroup>
               {projectReferences}
               {frameworkRefs}
               {packageRefs}
               {managedReferences}
                   <!-- The output of Linux and macOS. The linker finds it, so that a program does not look for the library when it starts. -->
                   <DirectPInvoke Include="libc!write" />
                 </ItemGroup>
                 {VelaAppProject.Items(platform)}
                 {(browser ? BrowserAotVerification : "")}
                 {(compilation.NuGet.Count > 0 ? PackagesWithoutAnalyzers : "")}
               </Project>
               """;
    }

    private VelaCapabilityCatalog CapabilityCatalog =>
        _capabilityCatalog ??= VelaCapabilityCatalog.LoadDefault(_runtimeProjectPath);

    private static List<string> CreatePublishArguments(GeneratedProject layout, string runtimeIdentifier, ExecutableMode mode, VelaArtifactKind artifactKind)
    {
        var arguments = new List<string>
        {
            "publish",
            layout.ProjectPath,
            "--configuration", "Release",
            "--runtime", runtimeIdentifier,
            "--output", layout.PublishDirectory,
            // Symbols are not published, and their path would show the folders of this computer in every assembly.
            "-p:DebugType=none",
            "--nologo"
        };

        if (runtimeIdentifier == "browser-wasm")
        {
            // The output is a static site. Avoid shipping every binary three times (raw, Brotli and gzip).
            arguments.AddRange(["-p:CompressionEnabled=false", "-p:PublishTrimmed=true", "-p:TrimMode=full"]);
            if (mode == ExecutableMode.NativeAot)
            {
                arguments.AddRange(["-p:RunAOTCompilation=true", "-p:WasmStripILAfterAOT=true",
                    "-p:EmccLinkOptimizationFlag=-Oz", "-p:WasmBitcodeCompileOptimizationFlag=-Oz"]);
            }
            else
            {
                // A managed browser publish uses the stock runtime pack even when wasm-tools
                // is installed. Enabling invariant globalization would force native relinking.
                arguments.AddRange(["-p:WasmBuildNative=false", "-p:InvariantGlobalization=false"]);
            }

            return arguments;
        }

        if (artifactKind == VelaArtifactKind.SharedLibrary)
        {
            if (mode != ExecutableMode.NativeAot)
            {
                throw new InvalidOperationException("Vela shared libraries require the Native AOT publishing mode.");
            }

            arguments.AddRange(["--self-contained", "true", "-p:PublishAot=true", "-p:NativeLib=Shared", "-p:InvariantGlobalization=true"]);
            return arguments;
        }

        switch (mode)
        {
            case ExecutableMode.NativeAot:
                arguments.AddRange(["--self-contained", "true", "-p:PublishAot=true", "-p:InvariantGlobalization=true"]);
                break;
            case ExecutableMode.SingleFile:
                arguments.AddRange(["--self-contained", "true", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]);
                break;
            case ExecutableMode.FrameworkDependent:
                arguments.AddRange(["--self-contained", "false"]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return arguments;
    }

    private static bool IsLlvmBitcode(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) == magic.Length
            && magic.SequenceEqual((ReadOnlySpan<byte>)[0x42, 0x43, 0xc0, 0xde]);
    }

    private const string BrowserAotVerification = """
        <Target Name="VelaConfirmAot" AfterTargets="WasmLinkDotNet"
                Condition="'$(RunAOTCompilation)' == 'true' and '$(WasmBuildNative)' == 'true' and '@(_BitcodeFile)' != ''">
          <ItemGroup>
            <_VelaApplication Include="@(_BitcodeFile)" Condition="'%(_BitcodeFile.Filename)' == '$(AssemblyName).dll'" />
          </ItemGroup>
          <Copy SourceFiles="@(_VelaApplication)" DestinationFiles="$(MSBuildProjectDirectory)/vela-application.bc"
                Condition="'@(_VelaApplication)' != ''" />
          <WriteLinesToFile File="$(MSBuildProjectDirectory)/vela-aot.stamp" Lines="linked" Overwrite="true" />
        </Target>
        """;

    // ExcludeAssets does not stop the SDK from giving the compiler the analyzers and generators of a package, nor those of its
    // dependencies. The ones of the SDK for trimming and AOT also come from a package, and stay.
    private const string PackagesWithoutAnalyzers = """
        <Target Name="VelaRemovePackageAnalyzers" AfterTargets="ResolvePackageAssets">
          <ItemGroup>
            <ResolvedAnalyzers Remove="@(ResolvedAnalyzers)" Condition="'%(ResolvedAnalyzers.NuGetPackageId)' != 'Microsoft.NET.ILLink.Tasks'" />
          </ItemGroup>
        </Target>
        """;

    // Compress the staged modules only. A .bin suffix avoids implicit Content-Encoding
    // handling by static servers. Fetch authenticates the compressed bytes before inflation.
    internal static string PackBrowserModules(string directory)
    {
        using var manifest = new MemoryStream();
        using (var json = new Utf8JsonWriter(manifest))
        {
            json.WriteStartObject();
            var framework = Path.Combine(directory, "_framework");
            foreach (var path in Directory.EnumerateFiles(framework, "*.wasm")
                .Concat(Directory.EnumerateFiles(framework, "icudt*.dat")).Order(StringComparer.Ordinal))
            {
                var packed = path + ".bin";
                using (var input = File.OpenRead(path))
                using (var file = File.Create(packed))
                using (var stream = new GZipStream(file, CompressionLevel.SmallestSize))
                {
                    input.CopyTo(stream);
                }

                using var bytes = File.OpenRead(packed);
                json.WriteString(Path.GetFileName(path), "sha256-" + Convert.ToBase64String(SHA256.HashData(bytes)));
                File.Delete(path);
            }

            json.WriteEndObject();
        }

        return "const modules = " + Encoding.UTF8.GetString(manifest.ToArray()) + ";\n" + CompressedLoader + "\n";
    }

    private const string CompressedLoader = """
        async function unpack(url, integrity) {
            let response;
            if (url.protocol === "file:" && globalThis.process?.versions?.node) {
                const { readFile } = await import("node:fs/promises");
                const data = await readFile(url);
                const digest = await crypto.subtle.digest("SHA-256", data);
                if ("sha256-" + btoa(String.fromCharCode(...new Uint8Array(digest))) !== integrity)
                    throw new Error("Invalid module integrity: " + url.pathname);
                response = new Response(data);
            } else {
                response = await fetch(url, { integrity });
                if (!response.ok) throw new Error("Module download failed: " + response.status);
            }
            const stream = response.body.pipeThrough(new DecompressionStream("gzip"));
            const mime = url.pathname.endsWith(".wasm.bin") ? "application/wasm" : "application/octet-stream";
            return new Response(stream, { headers: { "Content-Type": mime } });
        }
        dotnet.withResourceLoader((type, name, uri) => {
            const url = new URL(uri, import.meta.url);
            const file = decodeURIComponent(url.pathname.split("/").pop());
            if (!Object.hasOwn(modules, file)) return undefined;
            url.pathname += ".bin";
            return unpack(url, modules[file]).catch(error => {
                if (output) {
                    output.dataset.exitCode = "1";
                    output.textContent = String(error);
                } else if (globalThis.process?.versions?.node) {
                    // The runtime may reset exitCode while handling a failed module download.
                    process.once("exit", () => { process.exitCode = 1; });
                }
                throw error;
            });
        });
        """;

    private const string BrowserPage = """
        <!doctype html>
        <html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Vela</title><link rel="icon" href="data:,">
        <main><pre id="output" aria-live="polite"></pre></main>
        <script type="module" src="./vela-main.js"></script></html>
        """;

    private const string BrowserLauncher = """
        import { dotnet } from "./_framework/dotnet.js";
        const output = globalThis.document?.getElementById("output");
        const print = line => {
            console.log(line);
            if (output) output.append(document.createTextNode(line + "\n"));
        };
        try {
            await dotnet.withModuleConfig({ print, printErr: print }).create();
            const status = await dotnet.run();
            if (output) output.dataset.exitCode = String(status);
            else if (globalThis.process) process.exitCode = status;
        } catch (error) {
            if (output) output.textContent += String(error);
            throw error;
        }
        """;

    private static CommittedArtifacts CommitPublishedArtifacts(string publishDirectory, string executablePath, string outputDirectory, bool browser)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        var normalizedPublishDirectory = Path.GetFullPath(publishDirectory);
        var normalizedOutputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(normalizedOutputDirectory);

        var primaryRelativePath = GetSafeRelativePath(normalizedPublishDirectory, executablePath);
        var stagedFiles = Directory.EnumerateFiles(normalizedPublishDirectory, "*", SearchOption.AllDirectories)
            .Where(static file => IsRuntimeArtifact(file))
            .Select(file => new PublishedFile(file, GetSafeRelativePath(normalizedPublishDirectory, file)))
            .ToArray();
        if (!browser)
        {
            RemoveObsoleteDebugArtifacts(normalizedOutputDirectory, stagedFiles.Select(static file => file.RelativePath));
        }

        var temporaryFiles = new List<StagedArtifact>(stagedFiles.Length);
        try
        {
            foreach (var file in stagedFiles)
            {
                var destination = Path.Combine(normalizedOutputDirectory, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? normalizedOutputDirectory);
                var temporaryPath = destination + ".vela-" + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(file.SourcePath, temporaryPath, overwrite: false);
                CopyUnixFileMode(file.SourcePath, temporaryPath);
                temporaryFiles.Add(new StagedArtifact(temporaryPath, destination, string.Equals(file.RelativePath, primaryRelativePath, StringComparison.Ordinal)));
            }

            foreach (var artifact in temporaryFiles.Where(static artifact => !artifact.IsPrimary))
            {
                File.Move(artifact.TemporaryPath, artifact.DestinationPath, overwrite: true);
            }

            var primary = temporaryFiles.Single(static artifact => artifact.IsPrimary);
            File.Move(primary.TemporaryPath, primary.DestinationPath, overwrite: true);
            return new CommittedArtifacts(primary.DestinationPath, temporaryFiles.ConvertAll(static artifact => artifact.DestinationPath));
        }
        finally
        {
            foreach (var artifact in temporaryFiles)
            {
                if (File.Exists(artifact.TemporaryPath))
                {
                    File.Delete(artifact.TemporaryPath);
                }
            }
        }
    }

    private static string GetSafeRelativePath(string rootDirectory, string path)
    {
        var relativePath = Path.GetRelativePath(rootDirectory, path);
        if (Path.IsPathRooted(relativePath) || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relativePath == "..")
        {
            throw new InvalidOperationException("Publish output contains a path outside its staging directory.");
        }

        return relativePath;
    }

    internal static bool IsRuntimeArtifact(string path)
    {
        var extension = Path.GetExtension(path);
        return !string.Equals(extension, ".pdb", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes stale debug companions (<c>.pdb</c>, <c>.xml</c>, <c>.dbg</c>) of the artifacts this build publishes.
    /// Other files in the output directory belong to the user and are never touched: previously every
    /// top-level <c>*.xml</c> was deleted, so <c>--output .</c> could remove a project's own configuration.
    /// </summary>
    internal static void RemoveObsoleteDebugArtifacts(string outputDirectory, IEnumerable<string> publishedRelativePaths)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relativePath in publishedRelativePaths)
        {
            if (!string.IsNullOrEmpty(Path.GetDirectoryName(relativePath)))
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(relativePath);
            foreach (var extension in DebugArtifactExtensions)
            {
                _ = candidates.Add(stem + extension);
            }

            // Native AOT on Unix names shared-library symbols after the full file name (libapp.so.dbg).
            _ = candidates.Add(relativePath + ".dbg");
        }

        foreach (var fileName in candidates)
        {
            var path = Path.Combine(outputDirectory, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Returns the primary artifact when the stamp was written for <paramref name="fingerprint"/> and every
    /// committed file is still exactly as the last build left it; otherwise null.
    /// </summary>
    private static string? TryGetCurrentArtifacts(string stampPath, string fingerprint)
    {
        var stamp = VelaBuildCache.ReadStamp(stampPath);
        if (!string.Equals(stamp.GetValueOrDefault("fingerprint"), fingerprint, StringComparison.Ordinal)
            || !stamp.TryGetValue("primary", out var primary)
            || !int.TryParse(stamp.GetValueOrDefault("files"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
            || count <= 0 || count > stamp.Count)
        {
            return null;
        }

        for (var index = 0; index < count; index++)
        {
            var entry = stamp.GetValueOrDefault(FileStampKey(index));
            var separator = entry?.LastIndexOf('|') ?? -1;
            if (separator < 0
                || !string.Equals(VelaBuildCache.FileStamp(entry![..separator]), entry[(separator + 1)..], StringComparison.Ordinal))
            {
                return null;
            }
        }

        return primary;
    }

    private static void WriteOutputStamp(string stampPath, string fingerprint, CommittedArtifacts committed)
    {
        var stamp = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fingerprint"] = fingerprint,
            ["primary"] = committed.Primary,
            ["files"] = committed.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        for (var index = 0; index < committed.Files.Count; index++)
        {
            var file = committed.Files[index];
            stamp[FileStampKey(index)] = file + "|" + VelaBuildCache.FileStamp(file);
        }

        VelaBuildCache.WriteStamp(stampPath, stamp);
    }

    private static string FileStampKey(int index) => "file." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void ResetDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Locks the stable workspace for <paramref name="identity"/>. If another Vela process is using it, a
    /// private throwaway workspace is used instead of waiting or corrupting the shared one.
    /// </summary>
    private static Workspace AcquireWorkspace(string kind, params ReadOnlySpan<string> identity)
    {
        var shared = Path.Combine(CacheDirectory, kind, VelaBuildCache.Key(identity));
        if (VelaBuildCache.TryLock(shared) is { } workspaceLock)
        {
            return new Workspace(shared, workspaceLock, IsPrivate: false);
        }

        var privateRoot = Path.Combine(CacheDirectory, kind, "private-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(privateRoot);
        return new Workspace(privateRoot, null, IsPrivate: true);
    }

    private static string AppendError(string standardError, string message) => string.IsNullOrWhiteSpace(standardError)
        ? message + Environment.NewLine
        : standardError + Environment.NewLine + message + Environment.NewLine;

    private static void CopyUnixFileMode(string sourcePath, string destinationPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(destinationPath, File.GetUnixFileMode(sourcePath));
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A cleanup failure must not hide the compiler result.
        }
        catch (UnauthorizedAccessException)
        {
            // A cleanup failure must not hide the compiler result.
        }
    }

    /// <summary>
    /// The folder where NuGet starts to look for settings, up to the root of the drive. NuGet would start at each project, and a
    /// build must not depend on the folders above the compiler or the workspace. The settings of the user and of the computer
    /// count in any case.
    /// </summary>
    private static readonly string NuGetSettingsRoot = FindNuGetSettingsRoot();

    private static string FindNuGetSettingsRoot()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        if (folder.Length == 0)
        {
            // An empty value would leave the search as it was.
            folder = Path.GetFullPath("/");
        }

        // MSBuild gives a meaning to these characters in the value of a property.
        return string.Concat(folder.Select(static letter => "%$@'\"();,?*".Contains(letter) ? $"%{(int)letter:X2}" : letter.ToString()));
    }

    private static async Task<ProcessResult> RunDotnetAsync(List<string> arguments, string workingDirectory, CancellationToken cancellationToken, string? tools = null)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = VelaTools.Dotnet(),
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        // Redirected Vela programs write UTF-8 even when the Windows terminal uses a legacy code page.
        if (arguments[0] == "run")
        {
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
        }

        // All SDK stages must isolate adapter bin/obj trees. An installed SDK may be read-only
        // and multiple unrelated Vela applications can build at the same time.
        if (arguments.Contains("-p:RunAOTCompilation=true"))
        {
            process.StartInfo.Environment["MSBuildEnableWorkloadResolver"] = "true";
        }
        else if (arguments.Contains("-p:WasmBuildNative=false"))
        {
            // A managed web application uses the stock runtime pack. With the resolver on, the SDK would still
            // demand the wasm-tools workload, because the runtime libraries of Vela are not web projects.
            process.StartInfo.Environment["MSBuildEnableWorkloadResolver"] = "false";
        }

        // "dotnet test" sets this variable. The MSBuild processes that wait for the next build would then keep the
        // output below open, and reading it would take 15 minutes.
        process.StartInfo.Environment.Remove("MSBUILDENSURESTDOUTFORTASKPROCESSES");

        // A build does not change the SDK. "dotnet workload" updates and repairs the workloads when the user asks for it.
        process.StartInfo.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        process.StartInfo.Environment["DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK"] = "true";

        if (arguments.Contains("-p:PublishAot=true"))
        {
            VelaNativeLinker.AddInstaller(process.StartInfo.Environment);
        }

        if (tools is not null)
        {
            process.StartInfo.Environment["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        process.StartInfo.ArgumentList.Add(arguments[0]);
        process.StartInfo.ArgumentList.Add("--artifacts-path");
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(Path.Combine(workingDirectory, "..", "artifacts")));

        // The runtime projects are beside the compiler and not in the isolated folder, so the files above them do not count either.
        process.StartInfo.ArgumentList.Add("-p:ImportDirectoryBuildProps=false");
        process.StartInfo.ArgumentList.Add("-p:ImportDirectoryBuildTargets=false");
        process.StartInfo.ArgumentList.Add("-p:ImportDirectoryPackagesProps=false");
        process.StartInfo.ArgumentList.Add("-p:RestoreRootConfigDirectory=" + NuGetSettingsRoot);
        for (var i = 1; i < arguments.Count; i++)
        {
            process.StartInfo.ArgumentList.Add(arguments[i]);
        }

        if (!process.Start())
        {
            throw new InvalidOperationException("Unable to start the .NET SDK process.");
        }

        // The readers finish when the process exits or is killed, so they need no token of their own.
        var standardOutputTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var standardErrorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await WaitForExitOrKillAsync(process, cancellationToken);
        return new ProcessResult(process.ExitCode, await standardOutputTask, await standardErrorTask);
    }

    /// <summary>Waits for <paramref name="process"/>; on cancellation kills its whole tree before rethrowing.</summary>
    private static async Task WaitForExitOrKillAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                // The process already exited or cannot be signalled; the cancellation is still reported.
            }

            throw;
        }
    }

    private static string SanitizeApplicationName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sanitized = new string(name.Select(static character => char.IsLetterOrDigit(character) || character is '_' or '-' ? character : '_').ToArray());
        return string.IsNullOrWhiteSpace(sanitized) ? "VelaApplication" : sanitized;
    }

    private const string InputsStampFileName = ".vela-inputs";
    private const string OutputStampFileName = ".vela-output";
    private static readonly ProcessResult EmptyProcessResult = new(0, string.Empty, string.Empty);
    private static readonly string[] DebugArtifactExtensions = [".pdb", ".xml", ".dbg"];

    private sealed record CommittedArtifacts(string Primary, List<string> Files);

    private sealed record Workspace(string Root, IDisposable? Lock, bool IsPrivate) : IDisposable
    {
        public void Dispose()
        {
            Lock?.Dispose();
            if (IsPrivate)
            {
                TryDeleteDirectory(Root);
            }
        }
    }

    private sealed record PublishedFile(string SourcePath, string RelativePath);

    private sealed record StagedArtifact(string TemporaryPath, string DestinationPath, bool IsPrimary);
}

/// <summary>Paths of generated project files prepared for run or publish.</summary>
/// <param name="AssemblyName">The sanitized assembly name of the generated project.</param>
/// <param name="InputFingerprint">Identifies the generated inputs and linked runtime sources for incremental builds.</param>
public sealed record GeneratedProject(
    string SourceDirectory,
    string SourcePath,
    string ProjectPath,
    string PublishDirectory,
    string AssemblyName = "",
    string InputFingerprint = "");

/// <summary>A generated program built for <c>vela run</c>, holding its workspace until disposed.</summary>
/// <param name="Succeeded">Whether the program built successfully.</param>
/// <param name="UpToDate">Whether the previous build was reused without invoking the .NET SDK.</param>
/// <param name="EntryAssemblyPath">The program assembly to execute when the build succeeded.</param>
/// <param name="BuildOutput">The captured SDK output, empty when the build was reused.</param>
public sealed record VelaRunPreparation(bool Succeeded, bool UpToDate, string? EntryAssemblyPath, ProcessResult BuildOutput) : IDisposable
{
    internal IDisposable? Lease { get; init; }

    /// <summary>Releases the workspace lock, deleting a private fallback workspace.</summary>
    public void Dispose() => Lease?.Dispose();
}

/// <summary>Captured result from a local .NET SDK command.</summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
