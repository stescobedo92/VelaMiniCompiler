using Xunit;

namespace Vela.Cli.Tests;

public sealed class CoverageReportTests
{
    [Fact]
    public void FilesWithTheSameNameAreToldApart()
    {
        var root = Path.Combine(Path.GetTempPath(), "shop");
        Assert.Equal("src/orders/model.vela", VelaCommandLine.CoveragePath(root, Path.Combine(root, "src", "orders", "model.vela")));
        Assert.Equal("src/clients/model.vela", VelaCommandLine.CoveragePath(root, Path.Combine(root, "src", "clients", "model.vela")));
    }

    [Fact]
    public void AFileOfAnotherFolderKeepsItsPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "shop");
        var other = Path.Combine(Path.GetTempPath(), "shop-model", "src", "lib.vela");
        Assert.Equal(other, VelaCommandLine.CoveragePath(root, other));
    }
}
