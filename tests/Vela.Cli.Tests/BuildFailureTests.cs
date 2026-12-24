using Vela.Backend;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class BuildFailureTests
{
    [Theory]
    [InlineData("", "Vela needs a folder.\nMore text", "Vela needs a folder.")]
    [InlineData("a.targets(38,5): error NETSDK1147: Install wasm-tools [C:\\one.csproj]\na.targets(38,5): error NETSDK1147: Install wasm-tools [C:\\two.csproj]",
        "", "NETSDK1147: Install wasm-tools Run with -vv to see the SDK diagnostics.")]
    [InlineData("a.csproj : error NU1004: The package references have changed for net10.0. Disable RestoreLockedMode", "",
        "The NuGet lock of this target does not match the program or the .NET SDK. If you expect that change, run 'vela nuget-lock' with the same --target and --mode, and review the new file. NU1004: The package references have changed for net10.0. Disable RestoreLockedMode Run with -vv to see the SDK diagnostics.")]
    [InlineData("Restoring", "", "The .NET SDK could not publish the program. Run with -vv to see the SDK diagnostics.")]
    public void AFailedPublishSaysWhy(string output, string error, string expected) =>
        Assert.Equal(expected, VelaCommandLine.BuildFailureMessage(new BuildResult(false, "browser-wasm", null, output, error)));
}
