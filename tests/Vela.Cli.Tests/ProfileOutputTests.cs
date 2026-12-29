using System.Diagnostics;
using System.Text.Json;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class ProfileOutputTests
{
    [Theory]
    [InlineData("--flamegraph", "src/other.vela")]
    [InlineData("--profile-generate", "main.vela")]
    [InlineData("--flamegraph", "vela.toml")]
    [InlineData("--profile-generate", "vela.lock")]
    [InlineData("--profile-generate", "vela.nuget.lock.json")]
    public void ProfilingCannotReplaceTheProject(string option, string path) =>
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["profile", "main.vela", option, path]));

    [Fact]
    public void AComparisonPreservesTheSourceAndTheOriginalBaseline()
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["bench", "main.vela", "--output", "main.vela"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(
            ["bench", "main.vela", "--compare", "original.json", "--output", "./original.json"]));
    }

    [Fact]
    public void AProfileOrBaselineHasABoundedSize()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var file = File.OpenWrite(path))
            {
                file.SetLength(4 * 1024 * 1024 + 1);
            }

            Assert.Throws<Vela.Backend.VelaPackageException>(() => VelaCommandLine.ReadMeasurementFile(path));
            File.WriteAllText(path, "{}");
            Assert.Equal("{}"u8.ToArray(), VelaCommandLine.ReadMeasurementFile(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnInterruptedReportLeavesThePreviousMeasurementIntact()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "previous");
            Assert.Throws<InvalidOperationException>(() => Vela.Runtime.VelaIo.WriteReport(path, stream =>
            {
                stream.Write("partial"u8);
                throw new InvalidOperationException();
            }));
            Assert.Equal("previous", File.ReadAllText(path));
            Vela.Runtime.VelaIo.WriteReport(path, stream => stream.Write("complete"u8));
            Assert.Equal("complete", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>.NET counts the memory of each thread, and most of a compilation is not on the thread that starts it.</summary>
    [Fact]
    public async Task ABenchmarkCountsTheMemoryOfTheWholeCompilation()
    {
        var folder = Directory.CreateTempSubdirectory("vela-bench-");
        try
        {
            var source = Path.Combine(folder.FullName, "main.vela");
            var report = Path.Combine(folder.FullName, "report.json");
            var program = string.Concat(Enumerable.Range(0, 100).Select(static index => $"fn f{index}(a: Int) -> Int {{ return a + {index}; }} ")) + "fn main() -> Void { print(f1(2)); }";
            await File.WriteAllTextAsync(source, program);
            var start = new ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), ["bench", source, "--output", report])
            {
                RedirectStandardOutput = true
            };
            using var process = Process.Start(start)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, output);

            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = VelaParser.Parse(new SourceText(program, source));
            var parser = GC.GetAllocatedBytesForCurrentThread() - before;
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(report));
            var bytes = json.RootElement.GetProperty("full").GetProperty("bytes").GetInt64();
            Assert.True(bytes > 3 * parser, $"{bytes} bytes, and the parser needs {parser}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void OutputNamesAreResolvedBeforeComparingThem()
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(
            ["profile", "main.vela", "--profile-generate", "run.txt", "--flamegraph", "./run.txt"]));
        var options = CommandOptions.Parse(
            ["profile", "main.vela", "--profile-generate", "calls.txt", "--flamegraph", "run.txt", "--", "--gc"]);
        Assert.Equal(Path.GetFullPath("calls.txt"), options.ProfileOutput);
        Assert.Equal(Path.GetFullPath("run.txt"), options.FoldedStacksPath);
        Assert.False(options.ProfileGc);
        Assert.Equal(["--gc"], options.ProgramArguments);
    }
}
