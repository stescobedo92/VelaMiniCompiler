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
