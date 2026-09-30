using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class LanguageFeatureTests
{
    [Fact]
    public async Task LogicalOperatorsShortCircuitAndFollowCPrecedence()
    {
        var lines = await RunAsync("""
            fn touch(result: Bool) -> Bool {
                print("evaluated");
                return result;
            }

            fn main() -> Void {
                let age: Int = 20;
                let blocked: Bool = false;
                print(age >= 18 && !blocked);
                print(false && touch(true));
                print(true || touch(false));
                print(false || touch(true));
                print(true || false && false);
                print(!(age == 20) || age < 30 && !blocked);
                if age > 65 || age < 18 {
                    print("discount");
                } else if !blocked && age != 0 {
                    print("regular");
                }
            }
            """);

        // touch runs only for `false || touch(true)`: the other two calls are short-circuited.
        Assert.Equal(["True", "False", "True", "evaluated", "True", "True", "True", "regular"], lines);
    }

    [Theory]
    [InlineData("print(1 && true);", "Operator '&&' requires Bool operands, but found Int.")]
    [InlineData("print(!5);", "Operator '!' requires Bool operands, but found Int.")]
    public void LogicalOperatorsRequireBoolOperands(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn main() -> Void {{ {statement} }}", "logical.vela"));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "VEL3002" && diagnostic.Message == message);
    }

    [Fact]
    public void SingleAmpersandSuggestsTheLogicalOperator()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { print(true & false); }", "bitwise.vela"));

        var diagnostic = Assert.Single(compilation.Diagnostics, static item => item.Code == "L001");
        Assert.Contains("'&&'", diagnostic.Help, StringComparison.Ordinal);
    }

    internal static async Task<string[]> RunAsync(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "feature.vela"));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));

        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new VelaBuildService(RuntimeProjectPath()).WriteSourceProject(
                compilation,
                new BuildOptions("FeatureProgram", directory, Mode: ExecutableMode.FrameworkDependent));
            var result = await VelaBuildService.RunGeneratedProjectAsync(project);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            return result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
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
