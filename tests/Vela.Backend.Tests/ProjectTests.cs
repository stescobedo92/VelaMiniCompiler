using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class ProjectTests
{
    private static VelaSourceDocument FileUnit(string path, string contents, string? package = null) =>
        new(new SourceText(contents, path), package);

    [Fact]
    public void IndependentFilesMayNotCompleteEachOthersSyntax()
    {
        var compilation = VelaCompiler.Compile([
            FileUnit("bad.vela", "fn broken() -> Int { return 1;"),
            FileUnit("main.vela", "}\nfn main() -> Void {}")]);
        Assert.True(compilation.HasErrors);
        Assert.Contains(compilation.Diagnostics, error => compilation.MapDiagnostic(error).Source.FilePath == "bad.vela");
        Assert.Contains(compilation.Diagnostics, error => compilation.MapDiagnostic(error).Source.FilePath == "main.vela");
    }

    [Fact]
    public void DistinctModulesCanUseTheSameFunctionAndAliasNames()
    {
        var compilation = VelaCompiler.Compile([
            FileUnit("a.vela", "module a.b; public fn value() -> Int { return 1; }"),
            FileUnit("b.vela", "module a_b; public fn value() -> Int { return 2; }"),
            FileUnit("one.vela", "include a.b as x; fn one() -> Int { return x.value(); }"),
            FileUnit("two.vela", "include a_b as x; fn two() -> Int { return x.value(); }"),
            FileUnit("main.vela", "fn main() -> Int { return one() + two(); }")],
            options: new VelaCompileOptions(CollectSemanticModel: true));
        Assert.Empty(compilation.Diagnostics);
        var reference = compilation.SemanticModel!.FindReference(compilation.Source.Text.LastIndexOf("x.value", StringComparison.Ordinal) + 2);
        Assert.NotNull(reference);
        Assert.Equal("b.vela", compilation.SourceBundle!.GetLocation(reference.Value.Symbol.Declaration).FilePath);
    }

    [Theory]
    [InlineData("module domain; private fn secret() -> Int { return 1; }", null)]
    [InlineData("module domain; internal fn secret() -> Int { return 1; }", "other")]
    [InlineData("module domain; fn secret() -> Int { return 1; }", "other")]
    public void VisibilityErrorsPointToTheCaller(string declaration, string? package)
    {
        var compilation = VelaCompiler.Compile([
            FileUnit("domain.vela", declaration, package),
            FileUnit("app.vela", "include domain as d;\nfn main() -> Int { return d.secret(); }")]);
        var error = Assert.Single(compilation.Diagnostics, item => item.Code == "VEL3043");
        var mapped = compilation.MapDiagnostic(error);
        Assert.Equal("app.vela", mapped.Source.FilePath);
        Assert.Equal(2, mapped.Source.GetLocation(mapped.Diagnostic.Span).Line);
    }

    [Fact]
    public void ImportCyclesAreRejectedBeforeCodeGeneration()
    {
        var result = VelaCompiler.Compile([
            FileUnit("a.vela", "module a; include b;"),
            FileUnit("b.vela", "module b; include a;")]);
        Assert.Contains(result.Diagnostics, static item => item.Code == "VEL3042");
        Assert.Null(result.GeneratedSource);
    }

    [Fact]
    public void CacheReusesUnchangedSyntaxAndRebindsReferences()
    {
        var options = new VelaCompileOptions { SyntaxCache = new VelaSyntaxCache() };
        var main = FileUnit("main.vela", "fn main() -> Int { return f(); }");
        var first = VelaCompiler.Compile([FileUnit("f.vela", "fn f() -> Int { return 0; }"), main], options: options);
        var second = VelaCompiler.Compile([FileUnit("f.vela", "fn x() -> Int { return 0; }"), main], options: options);
        Assert.False(first.HasErrors);
        Assert.True(second.HasErrors);
        Assert.Same(first.ParseResult.Root.Members[1], second.ParseResult.Root.Members[1]);
        Assert.NotSame(first.ParseResult.Root.Members[0], second.ParseResult.Root.Members[0]);
    }

    [Fact]
    public void DiscoveryIsDeterministicAndExcludesTestsAndNestedPackagesByDefault()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = new VelaPackageManifest("app", "1.0.0", VelaPackageKind.Application, root.FullName, "vela.toml", []);
            foreach (var path in new[] { "src/main.vela", "src/z.vela", "src/domain/a.vela", "src/obj/b.vela", "tests/x.vela", "src/nested/vela.toml", "src/nested/n.vela" })
            {
                var full = Path.Combine(root.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "");
            }

            var units = VelaProjectSources.ReadPackage(manifest);
            Assert.Equal(["a.vela", "z.vela", "main.vela"], units.Select(static unit => Path.GetFileName(unit.Source.FilePath)));
            Assert.Equal(4, VelaProjectSources.ReadPackage(manifest, includeTests: true).Count);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("record Bad { @max_length(0) title: Text; }", "VEL3026")]
    [InlineData("record Bad { @required number: Int; }", "VEL3026")]
    [InlineData("include vela.core.json as json; fn main() -> Void { print(json.serialize(1)); }", "VEL3045")]
    public void InvalidContractsReportSourceDiagnostics(string code, string diagnostic)
    {
        var result = VelaCompiler.Compile(new SourceText(code));
        Assert.Contains(result.Diagnostics, item => item.Code == diagnostic);
    }

    [Theory]
    [InlineData("http", ExecutableMode.NativeAot)]
    [InlineData("sqlite", ExecutableMode.NativeAot)]
    [InlineData("postgres", ExecutableMode.NativeAot)]
    [InlineData("grpc", ExecutableMode.NativeAot)]
    [InlineData("duckdb", ExecutableMode.NativeAot)]
    [InlineData("gui", ExecutableMode.NativeAot)]
    [InlineData("yaml", ExecutableMode.NativeAot)]
    public void ExplicitPublishModeDependsOnAdapterSupport(string adapter, ExecutableMode expected)
    {
        var result = VelaCompiler.Compile(new SourceText($"include vela.core.{adapter} as api; fn main() -> Void {{}}"));
        Assert.False(result.HasErrors);
        Assert.Equal(expected, result.ResolvePublishMode(ExecutableMode.NativeAot));
        Assert.Equal(ExecutableMode.SingleFile, result.ResolvePublishMode(ExecutableMode.SingleFile));
    }
}
