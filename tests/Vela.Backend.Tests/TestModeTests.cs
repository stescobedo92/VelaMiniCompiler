using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

[Collection(GeneratedBuildGroup.Name)]
public sealed class TestModeTests
{
    private const string Program = """
        fn add(a: Int, b: Int) -> Int {
            return a + b;
        }

        fn main() -> Void {
            print("main must not run in test mode");
        }

        @test
        fn adds_small_numbers() -> Void {
            assert add(2, 2) == 4, "2 + 2 must be 4";
        }

        @test
        fn detects_a_wrong_sum() -> Void {
            let total = add(2, 2);
            assert total == 5, $"expected 5, got {total}";
        }

        @test
        async fn runs_async_tests() -> Void {
            assert add(1, 1) == 2;
        }

        fn helper_is_not_a_test() -> Void {
            assert false;
        }
        """;

    [Fact]
    public void TestModeEmitsATableOfStaticTestCasesInDeclarationOrder()
    {
        var compilation = CompileTests(Program);

        var source = compilation.GeneratedSource!;
        Assert.Contains("VelaTestRunner.Run(args, tests)", source, StringComparison.Ordinal);
        var first = source.IndexOf("new VelaTestCase(\"adds_small_numbers\", \"tests.vela:10:4\", static () => adds_small_numbers()),", StringComparison.Ordinal);
        var second = source.IndexOf("new VelaTestCase(\"detects_a_wrong_sum\"", StringComparison.Ordinal);
        var third = source.IndexOf("static () => runs_async_tests().GetAwaiter().GetResult()", StringComparison.Ordinal);
        Assert.True(first > 0 && second > first && third > second, source);
        Assert.DoesNotContain("\"helper_is_not_a_test\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("main();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OrdinaryBuildsKeepTheirEntryPointAndStillCheckTests()
    {
        var compilation = VelaCompiler.Compile(new SourceText(Program, "tests.vela"));

        Assert.False(compilation.HasErrors);
        Assert.DoesNotContain("VelaTestRunner", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("main();", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@test fn takes(value: Int) -> Void { }", "VEL3038", "cannot declare parameters")]
    [InlineData("@test fn generic<T>() -> Void { }", "VEL3038", "cannot declare parameters or generic parameters")]
    [InlineData("@test fn returns() -> Int { return 1; }", "VEL3038", "must return Void")]
    [InlineData("@test fn main() -> Void { }", "VEL3038", "'main' cannot be a test")]
    [InlineData("@test(fast) fn named() -> Void { }", "VEL3026", "")]
    [InlineData("@test record Point { x: Int; }", "VEL3026", "valid only on top-level functions")]
    public void InvalidTestsReportDiagnostics(string code, string diagnosticCode, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "invalid.vela"), new VelaCompileOptions(TestMode: true));

        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == diagnosticCode && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void TestModeWithoutTestsWarns()
    {
        var compilation = VelaCompiler.Compile(new SourceText("fn main() -> Void { }", "empty.vela"), new VelaCompileOptions(TestMode: true));

        Assert.False(compilation.HasErrors);
        Assert.Contains(compilation.Diagnostics, static diagnostic => diagnostic.Code == "VELW007");
    }

    [Fact]
    public void OnlyTheApplicationDocumentContributesTests()
    {
        var compilation = VelaCompiler.Compile(
            [
                new VelaSourceDocument(new SourceText("@test fn dependency_test() -> Void { }\nfn dep_helper() -> Int { return 1; }", "dep.vela"), "demo.dep"),
                new VelaSourceDocument(new SourceText("include demo.dep as dep;\n@test fn app_test() -> Void { assert dep.helper() == 1; }", "app.vela"))
            ],
            options: new VelaCompileOptions(TestMode: true));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        Assert.Contains("\"app_test\"", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("\"dependency_test\"", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestProgramRunsTestsReportsFailuresAndHonorsTheFilter()
    {
        var compilation = CompileTests(Program);
        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new VelaBuildService(RuntimeProjectPath()).WriteSourceProject(
                compilation,
                new BuildOptions("TestProgram", directory, Mode: ExecutableMode.FrameworkDependent));

            var all = await VelaBuildService.RunGeneratedProjectAsync(project);
            Assert.Equal(1, all.ExitCode);
            Assert.Contains("running 3 tests", all.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("test adds_small_numbers ... ok", all.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("test detects_a_wrong_sum ... FAILED", all.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("test runs_async_tests ... ok", all.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("expected 5, got 4 (at tests.vela:17:5)", all.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("test result: FAILED. 2 passed; 1 failed; 0 filtered out;", all.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("main must not run", all.StandardOutput, StringComparison.Ordinal);

            var filtered = await VelaBuildService.RunGeneratedProjectAsync(project, ["--filter", "small"]);
            Assert.Equal(0, filtered.ExitCode);
            Assert.Contains("test result: ok. 1 passed; 0 failed; 2 filtered out;", filtered.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static VelaCompilation CompileTests(string code)
    {
        var compilation = VelaCompiler.Compile(new SourceText(code, "tests.vela"), new VelaCompileOptions(TestMode: true));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => $"{item.Code}: {item.Message}")));
        return compilation;
    }

    private static string RuntimeProjectPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Vela.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "Vela.Runtime", "Vela.Runtime.csproj");
    }
}
