using System.Diagnostics;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class ColorTests
{
    /// <summary>On a build server the console library turns formatting on by itself, whatever the command line decided.</summary>
    [Theory]
    [InlineData("never", "", false)]
    [InlineData("auto", "1", false)]
    [InlineData("auto", "", false)]
    [InlineData("always", "", true)]
    public async Task ABuildServerDoesNotChangeTheChosenColor(string color, string noColor, bool formatted)
    {
        var start = new ProcessStartInfo(
            Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), ["check", "missing.vela", "--color", color])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["GITHUB_ACTIONS"] = "true";
        start.Environment["NO_COLOR"] = noColor;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();

        // The path is longer than the 80 columns of a small terminal.
        Assert.Contains(Path.GetFullPath("missing.vela"), output, StringComparison.Ordinal);
        Assert.Equal(formatted, output.Contains('\e'));
    }
}
