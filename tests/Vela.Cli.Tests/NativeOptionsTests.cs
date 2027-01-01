using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class NativeOptionsTests
{
    [Fact]
    public void ABuildReadsWhatTheNativeCompilerPrefers()
    {
        var options = CommandOptions.Parse(["build", "main.vela", "--optimize", "size", "--cpu", "x86-64-v3"]);

        Assert.Equal(NativeOptimization.Size, options.Optimization);
        Assert.Equal("x86-64-v3", options.Processor);
        Assert.False(CommandOptions.Parse(["build", "main.vela"]).HasNativeOptions);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["build", "main.vela", "--optimize", "fast"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["run", "main.vela", "--cpu", "native"]));
    }

    [Theory]
    [InlineData(false, "build", "main.vela")]
    [InlineData(false, "build", "main.vela", "--optimize", "speed")]
    [InlineData(true, "build", "main.vela", "--optimize", "size")]
    [InlineData(true, "build", "main.vela", "--target", "android")]
    public void AProgramForWhichTheSizeMattersIsCompiledForIt(bool prefersSize, params string[] arguments) =>
        Assert.Equal(prefersSize, VelaCommandLine.CompileOptions(CommandOptions.Parse(arguments)).PrefersSize);

    [Theory]
    [InlineData("win-x64", "x86-64-v3", null)]
    [InlineData("linux-arm64", "x86-64-v3", "The processor 'x86-64-v3' needs a target for x64, and the target is 'linux-arm64'.")]
    [InlineData("plan9-x64", "native", "The processor 'native' is the one of this computer, and the target is 'plan9-x64'.")]
    [InlineData("win-x64", "avx2", "The processor 'avx2' is unknown. Use x86-64-v2, x86-64-v3, x86-64-v4 or native.")]
    public void AProcessorMustBelongToTheTarget(string target, string processor, string? expected) =>
        Assert.Equal(expected, BuildTargetResolver.FindProcessorMistake(BuildTargetResolver.Resolve(target), processor));

    [Fact]
    public async Task AProgramOfTheRuntimeRefusesTheOptionsOfTheNativeCompiler()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "global.json")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var service = new VelaBuildService(Path.Combine(root, "src", "Vela.Runtime", "Vela.Runtime.csproj"));
        var program = VelaCompiler.Compile(new SourceText("fn main() -> Void { print(1); }", "main.vela"));

        var result = await service.BuildAsync(program, new BuildOptions("main", Path.Combine(root, "unused"), Mode: ExecutableMode.FrameworkDependent) { Processor = "x86-64-v3" });

        Assert.False(result.Succeeded);
        Assert.Equal(VelaBuildService.NativeOptionsMessage, result.StandardError);
        Assert.False(Directory.Exists(Path.Combine(root, "unused")));
    }
}
