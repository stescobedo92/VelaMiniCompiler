using Xunit;

namespace Vela.Cli.Tests;

public sealed class WorkspaceOptionsTests
{
    [Fact]
    public void ParsesWorkspacePathSeparatelyFromItsOperation()
    {
        var options = CommandOptions.Parse(["workspace", "check", "examples/packages"]);
        Assert.Equal("check", options.SubCommand);
        Assert.Equal("examples/packages", options.InputPath);
    }

    [Fact]
    public void WatchingTestsKeepsFilterAndCoverage()
    {
        var options = CommandOptions.Parse(["test", ".", "--watch", "--coverage", "--filter", "create"]);
        Assert.Equal("watch", options.Command);
        Assert.True(options.WatchTest);
        Assert.True(options.Coverage);
        Assert.Equal("create", options.Filter);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "--watch"]));
    }
}
