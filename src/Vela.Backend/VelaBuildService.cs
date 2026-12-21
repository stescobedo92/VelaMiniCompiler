using System.Diagnostics;
using System.Security;
using Vela.Backend.Abi;
using Vela.Backend.Capabilities;

namespace Vela.Backend;

/// <summary>Writes generated source projects and invokes the local .NET publishing toolchain.</summary>
public sealed class VelaBuildService
{
    private readonly string _runtimeProjectPath;
    private readonly string? _uiRuntimeProjectPath;
    private readonly string? _httpRuntimeProjectPath;
    private readonly string? _grpcRuntimeProjectPath;
    private readonly string? _sqliteRuntimeProjectPath;
    private readonly string? _postgresRuntimeProjectPath;
    private readonly string? _duckDbRuntimeProjectPath;
    private readonly string? _yamlRuntimeProjectPath;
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
        string? yamlRuntimeProjectPath = null)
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
        _globalJsonPath = FindFileInAncestors(Path.GetDirectoryName(_runtimeProjectPath)!, "global.json");
    }

    public async Task<BuildResult> BuildAsync(VelaCompilation compilation, BuildOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(options);
        if (compilation.HasErrors || compilation.GeneratedSource is null)
        {
            throw new InvalidOperationException("Cannot build source that contains compiler errors.");
        }

        var target = BuildTargetResolver.Resolve(options.RuntimeIdentifier);
        var publishMode = compilation.ResolvePublishMode(options.Mode);
        if (publishMode == ExecutableMode.NativeAot
            && BuildTargetResolver.NativeAotSupport(target) is (false, var unsupportedReason))
        {
            // Fail in milliseconds with the actionable reason instead of after minutes of raw SDK errors.
            return new BuildResult(false, target.RuntimeIdentifier, null, string.Empty, unsupportedReason);
        }
        var outputDirectory = Path.GetFullPath(options.OutputDirectory);

        // The staging workspace is stable per output/target/mode, so NuGet restore, the C# compiler and ILC
        // reuse their intermediates, and an unchanged program skips the SDK entirely.
        using var workspace = AcquireWorkspace(
            "publish",
            outputDirectory,
            target.RuntimeIdentifier,
            publishMode.ToString(),
            options.ArtifactKind.ToString(),
            options.ApplicationName);
        var layout = WriteSourceProject(compilation, options with { OutputDirectory = workspace.Root, RuntimeIdentifier = target.RuntimeIdentifier });
        var arguments = CreatePublishArguments(layout, target.RuntimeIdentifier, publishMode, options.ArtifactKind);
        var fingerprint = VelaBuildCache.Key(layout.InputFingerprint, string.Join('\n', arguments));
        var stampPath = Path.Combine(workspace.Root, OutputStampFileName);
        if (TryGetCurrentArtifacts(stampPath, fingerprint) is { } cachedArtifact)
        {
            return options.ArtifactKind == VelaArtifactKind.Application
                ? new BuildResult(true, target.RuntimeIdentifier, cachedArtifact, string.Empty, string.Empty, UpToDate: true)
                : new BuildResult(true, target.RuntimeIdentifier, null, string.Empty, string.Empty, cachedArtifact, UpToDate: true);
        }

        VelaBuildCache.InvalidateStamp(stampPath);
        ResetDirectory(layout.PublishDirectory);
        if (compilation.NuGetLock is not null)
        {
            arguments.Add("-p:RestoreForce=true");
        }

        var process = await RunDotnetAsync(arguments, layout.SourceDirectory, cancellationToken);
        if (process.ExitCode != 0)
        {
            return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput, process.StandardError);
        }

        var applicationName = SanitizeApplicationName(options.ApplicationName);
        var primaryArtifact = options.ArtifactKind == VelaArtifactKind.Application
            ? FindPrimaryExecutable(layout.PublishDirectory, applicationName)
            : FindPrimaryLibrary(layout.PublishDirectory, applicationName);
        if (primaryArtifact is null)
        {
            var kind = options.ArtifactKind == VelaArtifactKind.Application ? "executable" : "shared library";
            var message = $"The publish output did not contain the expected {kind} for '{applicationName}'.";
            return new BuildResult(false, target.RuntimeIdentifier, null, process.StandardOutput, AppendError(process.StandardError, message));
        }

        var committed = CommitPublishedArtifacts(layout.PublishDirectory, primaryArtifact, outputDirectory);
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
    public async Task<VelaRunPreparation> PrepareRunAsync(
        VelaCompilation compilation,
        string applicationName,
        string identity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);

        var workspace = AcquireWorkspace("run", identity, applicationName);
        try
        {
            var layout = WriteSourceProject(compilation, new BuildOptions(applicationName, workspace.Root, Mode: ExecutableMode.FrameworkDependent));
            var outputDirectory = Path.Combine(workspace.Root, "app");
            var entryAssembly = Path.Combine(outputDirectory, layout.AssemblyName + ".dll");
            var stampPath = Path.Combine(workspace.Root, OutputStampFileName);
            var stamp = VelaBuildCache.ReadStamp(stampPath);
            if (string.Equals(stamp.GetValueOrDefault("fingerprint"), layout.InputFingerprint, StringComparison.Ordinal)
                && string.Equals(stamp.GetValueOrDefault("entry"), VelaBuildCache.FileStamp(entryAssembly), StringComparison.Ordinal))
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

            VelaBuildCache.WriteStamp(stampPath, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fingerprint"] = layout.InputFingerprint,
                ["entry"] = VelaBuildCache.FileStamp(entryAssembly) ?? string.Empty
            });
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
                FileName = "dotnet",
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

    /// <summary>Returns the directory that holds Vela's reusable build workspaces.</summary>
    public static string CacheDirectory => Path.Combine(Path.GetTempPath(), "vela");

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
        string? runtimeIdentifier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var folder = Directory.CreateTempSubdirectory("vela-restore-");
        try
        {
            var project = WriteSourceProject(compilation with { GenerateNuGetLock = true, NuGetLock = null },
                new BuildOptions("VelaLock", folder.FullName, Mode: ExecutableMode.FrameworkDependent));
            var args = new List<string> { "restore", project.ProjectPath, "--force-evaluate", "--verbosity", "quiet" };
            if (runtimeIdentifier is not null)
            {
                args.AddRange(["--runtime", runtimeIdentifier]);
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

        var sourcePath = Path.Combine(sourceDirectory, "Program.g.cs");
        var projectPath = Path.Combine(sourceDirectory, "Vela.Generated.csproj");
        var projectFile = CreateProjectFile(applicationName, options.ArtifactKind, compilation);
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
            "isolated-sdk-artifacts-v1",
            inputs["global"],
            VelaBuildCache.RuntimeStamp(GetReferencedRuntimeProjects(compilation)));
        return new GeneratedProject(sourceDirectory, sourcePath, projectPath, publishDirectory, applicationName, fingerprint);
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

    private IEnumerable<string> GetReferencedRuntimeProjects(VelaCompilation compilation)
    {
        yield return _runtimeProjectPath;
        if (compilation.RequiresGui && _uiRuntimeProjectPath is not null)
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

    private string CreateProjectFile(string applicationName, VelaArtifactKind artifactKind, VelaCompilation compilation)
    {
        var escapedRuntimePath = SecurityElement.Escape(_runtimeProjectPath) ?? throw new InvalidOperationException("Unable to escape the runtime project path.");
        var escapedApplicationName = SecurityElement.Escape(applicationName) ?? throw new InvalidOperationException("Unable to escape the application name.");
        var outputType = artifactKind == VelaArtifactKind.SharedLibrary ? "Library" : "Exe";
        var nativeLibraryProperty = artifactKind == VelaArtifactKind.SharedLibrary
            ? "                   <NativeLib>Shared</NativeLib>" + Environment.NewLine
            : string.Empty;

        if ((compilation.RequiresFrameworkDependentPublish || compilation.RequiresHttp) && artifactKind == VelaArtifactKind.SharedLibrary)
        {
            throw new InvalidOperationException("Applications using these runtime adapters cannot be published as shared libraries.");
        }

        var references = new List<string> { escapedRuntimePath };
        var extraProperties = new List<string>();
        if (compilation.RequiresGui)
        {
            if (_uiRuntimeProjectPath is null)
            {
                throw new InvalidOperationException("This program imports vela.core.gui, but the Vela UI runtime project was not located.");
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
            (compilation.RequiresYaml, _yamlRuntimeProjectPath, "YAML")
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

        var aotCompatible = compilation.RequiresFrameworkDependentPublish ? "false" : "true";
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
               <Project Sdk="Microsoft.NET.Sdk">
                 <PropertyGroup>
                   <OutputType>{outputType}</OutputType>
                   <TargetFramework>net10.0</TargetFramework>
                   <AssemblyName>{escapedApplicationName}</AssemblyName>
                   <Nullable>enable</Nullable>
                   <ImplicitUsings>enable</ImplicitUsings>
                   <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                   <NoWarn>$(NoWarn);CS0162;CS0168;CS0219</NoWarn>
                   <NuGetAudit>true</NuGetAudit>
                   <NuGetAuditMode>all</NuGetAuditMode>
                   <WarningsAsErrors>$(WarningsAsErrors);NU1900;NU1901;NU1902;NU1903;NU1904</WarningsAsErrors>
                   <IsAotCompatible>{aotCompatible}</IsAotCompatible>
                   <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
               {nativeLibraryProperty}{propertyExtras}
                 </PropertyGroup>
                 <ItemGroup>
               {projectReferences}
               {frameworkRefs}
               {packageRefs}
               {managedReferences}
                 </ItemGroup>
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
            "--nologo"
        };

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

    private static CommittedArtifacts CommitPublishedArtifacts(string publishDirectory, string executablePath, string outputDirectory)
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
        RemoveObsoleteDebugArtifacts(normalizedOutputDirectory, stagedFiles.Select(static file => file.RelativePath));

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

    private static bool IsRuntimeArtifact(string path)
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
            || !int.TryParse(stamp.GetValueOrDefault("files"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count))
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

    private static async Task<ProcessResult> RunDotnetAsync(List<string> arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        // All SDK stages must isolate adapter bin/obj trees. An installed SDK may be read-only
        // and multiple unrelated Vela applications can build at the same time.
        process.StartInfo.ArgumentList.Add(arguments[0]);
        process.StartInfo.ArgumentList.Add("--artifacts-path");
        process.StartInfo.ArgumentList.Add(Path.GetFullPath(Path.Combine(workingDirectory, "..", "artifacts")));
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
