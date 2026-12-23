using Xunit;

namespace Vela.Backend.Tests;

public sealed class NativeLinkerTests
{
    private const string Installer = @"C:\Program Files (x86)\Microsoft Visual Studio\Installer";

    [Fact]
    public void TheChildProcessCanStartVswhereByName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var environment = new Dictionary<string, string?> { ["PATH"] = @"C:\tools", ["ProgramFiles(x86)"] = @"C:\Program Files (x86)" };
        VelaNativeLinker.AddInstaller(environment, path => path == Path.Combine(Installer, "vswhere.exe"));

        Assert.Equal(@"C:\tools;" + Installer, environment["PATH"]);
        Assert.Equal(@"C:\Program Files (x86)", environment["ProgramFiles(x86)"]);
    }

    [Fact]
    public void AShellWithoutTheProgramFilesVariableGetsIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var environment = new Dictionary<string, string?>();
        VelaNativeLinker.AddInstaller(environment, static _ => true);

        Assert.Equal(programs, environment["ProgramFiles(x86)"]);
        Assert.Equal(Path.Combine(programs, "Microsoft Visual Studio", "Installer"), environment["PATH"]);
    }

    [Fact]
    public void WithoutVisualStudioTheEnvironmentStaysTheSame()
    {
        var environment = new Dictionary<string, string?> { ["PATH"] = "tools" };
        VelaNativeLinker.AddInstaller(environment, static _ => false);

        Assert.Equal("tools", Assert.Single(environment).Value);
    }

    [Theory]
    [InlineData("win", "x64", "Microsoft.VisualStudio.Workload.VCTools --includeRecommended\"")]
    [InlineData("win", "arm64", "Microsoft.VisualStudio.Component.VC.Tools.ARM64")]
    [InlineData("linux", "x64", "sudo apt-get install clang")]
    [InlineData("osx", "arm64", "xcode-select --install")]
    public void TheMessageSaysWhatToInstall(string system, string architecture, string expected)
    {
        var message = VelaNativeLinker.MissingMessage(system, architecture);

        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Contains("--mode framework-dependent", message, StringComparison.Ordinal);
        // The command line shows the first line of a failed build.
        Assert.DoesNotContain('\n', message);
    }

    [Fact]
    public void OnUnixTheLinkerIsTheFirstCompilerOfThePath()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = string.Join(Path.PathSeparator, "/a", "/b");
        Assert.Equal("/b/clang", VelaNativeLinker.FindOnPath(path, static file => file is "/a/gcc" or "/b/clang", "clang", "gcc"));
        Assert.Equal("/a/gcc", VelaNativeLinker.FindOnPath(path, static file => file == "/a/gcc", "clang", "gcc"));
        Assert.Null(VelaNativeLinker.FindOnPath(path, static _ => false, "clang", "gcc"));
    }
}
