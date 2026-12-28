using System.Diagnostics;
using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class IncrementalBuildTests
{
    [Fact]
    public async Task RunPreparationReusesAnUnchangedBuild()
    {
        var service = new VelaBuildService(RuntimeProjectPath());
        var identity = Path.Combine(Path.GetTempPath(), "vela-backend-tests", "incremental-run.vela");
        var marker = Guid.NewGuid().ToString("N");

        using (var first = await service.PrepareRunAsync(Compile($"fn main() -> Void {{ print(\"{marker}\"); }}"), "IncrementalRun", identity))
        {
            Assert.True(first.Succeeded, first.BuildOutput.StandardOutput + first.BuildOutput.StandardError);
            Assert.False(first.UpToDate);
        }

        using (var second = await service.PrepareRunAsync(Compile($"fn main() -> Void {{ print(\"{marker}\"); }}"), "IncrementalRun", identity))
        {
            Assert.True(second.Succeeded);
            Assert.True(second.UpToDate);
        }

        using var changed = await service.PrepareRunAsync(Compile($"fn main() -> Void {{ print(\"{marker}-changed\"); }}"), "IncrementalRun", identity);
        Assert.True(changed.Succeeded);
        Assert.False(changed.UpToDate);
    }

    [Fact]
    public async Task RunRepairsMissingRuntimeConfigurationAndCopiedAssemblies()
    {
        var service = new VelaBuildService(RuntimeProjectPath());
        var identity = Path.Combine(Path.GetTempPath(), "vela-backend-tests", "repair-run.vela");
        var compilation = Compile("fn main() -> Void { print(\"ok\"); }");
        string output;
        using (var first = await service.PrepareRunAsync(compilation, "RepairRun", identity))
        {
            Assert.True(first.Succeeded);
            output = Path.GetDirectoryName(first.EntryAssemblyPath!)!;
            File.Delete(Path.Combine(output, "RepairRun.runtimeconfig.json"));
            File.Delete(Path.Combine(output, "Vela.Runtime.dll"));
        }

        using (var repair = await service.PrepareRunAsync(compilation, "RepairRun", identity))
        {
            Assert.True(repair.Succeeded, repair.BuildOutput.StandardError);
            Assert.False(repair.UpToDate);
            Assert.True(File.Exists(Path.Combine(output, "RepairRun.runtimeconfig.json")));
            Assert.True(File.Exists(Path.Combine(output, "Vela.Runtime.dll")));
        }

        using var clean = await service.PrepareRunAsync(compilation, "RepairRun", identity);
        Assert.True(clean.UpToDate);
    }

    [Fact]
    public async Task ConcurrentRunOfTheSameProgramUsesAPrivateWorkspace()
    {
        var service = new VelaBuildService(RuntimeProjectPath());
        var identity = Path.Combine(Path.GetTempPath(), "vela-backend-tests", "concurrent-run.vela");
        var compilation = Compile("fn main() -> Void { print(\"concurrent\"); }");

        using var holder = await service.PrepareRunAsync(compilation, "ConcurrentRun", identity);
        using var concurrent = await service.PrepareRunAsync(compilation, "ConcurrentRun", identity);

        Assert.True(holder.Succeeded);
        Assert.True(concurrent.Succeeded);
        Assert.False(concurrent.UpToDate);
        Assert.NotEqual(Path.GetDirectoryName(holder.EntryAssemblyPath), Path.GetDirectoryName(concurrent.EntryAssemblyPath));
    }

    [Fact]
    public async Task CancellingARunningProgramKillsIt()
    {
        var service = new VelaBuildService(RuntimeProjectPath());
        var identity = Path.Combine(Path.GetTempPath(), "vela-backend-tests", "endless-run.vela");
        using var prepared = await service.PrepareRunAsync(
            Compile("fn main() -> Void { var spins: Long = 0; while spins >= 0 { spins = spins + 1; } }"),
            "EndlessRun",
            identity);
        Assert.True(prepared.Succeeded, prepared.BuildOutput.StandardOutput + prepared.BuildOutput.StandardError);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var timer = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VelaBuildService.RunInteractiveAsync(prepared.EntryAssemblyPath!, [], cancellation.Token));
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task PublishIsSkippedWhileOutputsAreCurrent()
    {
        var service = new VelaBuildService(RuntimeProjectPath());
        var output = Path.Combine(Path.GetTempPath(), "vela-backend-tests", "incremental-publish");
        var marker = Guid.NewGuid().ToString("N");
        var compilation = Compile($"fn main() -> Void {{ print(\"{marker}\"); }}");
        var options = new BuildOptions("IncrementalPublish", output, Mode: ExecutableMode.FrameworkDependent);

        var first = await service.BuildAsync(compilation, options);
        Assert.True(first.Succeeded, first.StandardOutput + first.StandardError);
        Assert.False(first.UpToDate);

        var second = await service.BuildAsync(compilation, options);
        Assert.True(second.Succeeded);
        Assert.True(second.UpToDate);
        Assert.Equal(first.ExecutablePath, second.ExecutablePath);

        File.Delete(first.ExecutablePath!);
        var repaired = await service.BuildAsync(compilation, options);
        Assert.True(repaired.Succeeded);
        Assert.False(repaired.UpToDate);
        Assert.True(File.Exists(repaired.ExecutablePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SdkFilesInParentDirectoriesDoNotAffectAWorkspace(bool isolated)
    {
        var parent = Directory.CreateTempSubdirectory("vela-parent-").FullName;
        try
        {
            const string injected = "<Project><Target Name=\"Injected\" BeforeTargets=\"Restore;Build\"><Error Text=\"injected\" /></Target></Project>";
            string[] names = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
            foreach (var name in names)
            {
                File.WriteAllText(Path.Combine(parent, name), injected);
            }

            var project = new VelaBuildService(RuntimeProjectPath()).WriteSourceProject(Compile("fn main() -> Void { print(\"ok\"); }"),
                new BuildOptions("Isolated", Path.Combine(parent, "work"), Mode: ExecutableMode.FrameworkDependent));
            if (!isolated)
            {
                // Without the files of the workspace the same build must fail, or this test proves nothing.
                Array.ForEach(names, name => File.Delete(Path.Combine(project.SourceDirectory, name)));
            }

            using var process = Process.Start(new ProcessStartInfo("dotnet",
                ["build", project.ProjectPath, "--verbosity", "quiet", "--artifacts-path", Path.Combine(parent, "artifacts")])
            {
                WorkingDirectory = project.SourceDirectory, RedirectStandardOutput = true
            })!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(isolated == (process.ExitCode == 0), output);
            Assert.Equal(!isolated, output.Contains("injected", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task SdkFilesAboveTheCompilerDoNotAffectItsRuntime()
    {
        var parent = Directory.CreateTempSubdirectory("vela-parent-").FullName;
        try
        {
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "NuGet.Config" })
            {
                File.WriteAllText(Path.Combine(parent, name),
                    "<Project><Target Name=\"Injected\" BeforeTargets=\"Restore;Build;CoreCompile\"><Error Text=\"injected\" /></Target></Project>");
            }

            // The files that an installer puts beside the compiler.
            var repository = Path.GetFullPath(Path.Combine(RuntimeProjectPath(), "..", "..", ".."));
            foreach (var (source, installed) in new[] { ("src/Vela.Runtime", "runtime"), ("src/Vela.Runtime/Interop", "runtime/Interop"), ("eng/capabilities", "eng/capabilities") })
            {
                var folder = Directory.CreateDirectory(Path.Combine(parent, "vela", installed)).FullName;
                foreach (var file in Directory.EnumerateFiles(Path.Combine(repository, source)))
                {
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
                }
            }

            var build = await new VelaBuildService(Path.Combine(parent, "vela", "runtime", "Vela.Runtime.csproj")).BuildAsync(Compile("fn main() -> Void { print(\"ok\"); }"),
                new BuildOptions("Installed", Path.Combine(parent, "output"), Mode: ExecutableMode.FrameworkDependent));

            Assert.True(build.Succeeded, build.StandardOutput + build.StandardError);
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private static VelaCompilation Compile(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "incremental.vela"));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        return compilation;
    }

    private static string RuntimeProjectPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Vela.Runtime", "Vela.Runtime.csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Unable to locate the Vela runtime project.");
    }
}
