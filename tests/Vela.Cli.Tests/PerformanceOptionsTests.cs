using Xunit;

namespace Vela.Cli.Tests;

public sealed class PerformanceOptionsTests
{
    [Fact]
    public void ProfileCountersAndPaths()
    {
        var options = CommandOptions.Parse(["profile", "app.vela", "--cpu", "--memory", "--gc", "--flamegraph", "flame", "--profile-generate", "calls"]);
        Assert.True(options.ProfileCpu && options.ProfileMemory && options.ProfileGc);
        Assert.False(options.HasNativeOptions);
        Assert.Equal(Path.GetFullPath("flame"), options.FoldedStacksPath);
        Assert.Equal(Path.GetFullPath("calls"), options.ProfileOutput);
    }

    [Fact]
    public void ComparisonAndAnalysis()
    {
        var bench = CommandOptions.Parse(["bench", "--output", "new.json", "--compare", "ref.json", "--regression", "2.5"]);
        Assert.Equal(2.5, bench.Regression);
        Assert.Equal(Path.GetFullPath("ref.json"), bench.Compare);
        var analyze = CommandOptions.Parse(["analyze", "--performance", "--memory-budget", "1200"]);
        Assert.True(analyze.Explain && analyze.ReportOptimizations);
        Assert.Equal(1200, analyze.MemoryBudget);
    }

    [Theory]
    [InlineData("bench --regression 1")]
    [InlineData("build --gc")]
    [InlineData("build --memory-budget 0")]
    [InlineData("analyze")]
    [InlineData("profile --flamegraph x --profile-generate x")]
    [InlineData("profile --optimization-report")]
    [InlineData("bench --compare file --regression NaN")]
    public void InvalidCombinations(string line) => Assert.Throws<ArgumentException>(() => CommandOptions.Parse(line.Split(' ')));
}
