using System.Runtime.InteropServices;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>End-to-end coverage of the ten feature additions at the compiler boundary.</summary>
[Collection("GeneratedBuildGroup")]
public sealed class TenFeaturesTests
{
    [Fact]
    public async Task BitwiseOperatorsEvaluateWithCompoundAssignments()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core;
            fn main() -> Int {
                var flags = 0b1010;
                flags |= 0b0101;
                flags &= ~0b0010;
                flags <<= 1;
                flags ^= 3;
                flags >>= 1;
                print(flags);
                print(1 | 2 ^ 3 & 3);
                print(true & false);
                return 0;
            }
            """);

        // 1010 | 0101 = 1111; & ~0010 = 1101 (13); <<1 = 26; ^3 = 25; >>1 = 12.
        Assert.Equal(["12", "1", "False"], lines);
    }

    [Fact]
    public void BitwiseOnTextReports()
    {
        var compilation = Compile("fn main() -> Int { let x = \"a\" & \"b\"; return 0; }");

        Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3002");
    }

    [Fact]
    public async Task MapsBitSetsAndPriorityQueuesIterate()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core;
            fn main() -> Int {
                var scores = SortedMap<Text, Int>();
                scores.set("Grace", 36);
                scores.set("Ada", 42);
                var total = 0;
                for (name, score) in scores {
                    total += score;
                    print(name);
                }
                var bits = BitSet(16);
                bits.set(3);
                bits.set(7);
                for index in bits {
                    total += index;
                }
                var tasks = PriorityQueue<Int>(4);
                tasks.push(5);
                tasks.push(1);
                for task in tasks {
                    total += task;
                }
                print(total);
                print(tasks.count);
                return 0;
            }
            """);

        Assert.Equal(["Ada", "Grace", "94", "2"], lines);
    }

    [Fact]
    public async Task ChannelsMutexAndTaskGroupsCoordinate()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            include vela.core;
            include vela.concurrent as concurrent;
            async fn main() -> Int {
                let cancellation = concurrent.create();
                let channel = Channel<Int>(2);
                let group = concurrent.task_group_create(cancellation);
                let mutex = concurrent.mutex_create();
                concurrent.task_group_spawn(group, fn() -> Void {
                    concurrent.mutex_lock(mutex);
                    channel.try_send(20);
                    concurrent.mutex_unlock(mutex);
                });
                concurrent.task_group_spawn(group, fn() -> Void {
                    concurrent.mutex_lock(mutex);
                    channel.try_send(22);
                    concurrent.mutex_unlock(mutex);
                });
                await concurrent.task_group_join_async(group, cancellation);
                var total = channel.try_receive().value;
                total += await channel.receive_async(cancellation);
                channel.close();
                print(total);
                return 0;
            }
            """);

        Assert.Equal(["42"], lines);
    }

    [Fact]
    public void HttpDetailedOperationsAndMembersCompile()
    {
        var compilation = Compile("""
            include vela.core.http as http;
            fn main() -> Int {
                let response = http.request_send("GET", "https://example.com", "", "Accept: text/plain", 5000, 3);
                let stream = http.request_stream("https://example.com", "", 5000);
                let chunk = http.stream_read(stream, 1024);
                http.stream_close(stream);
                print(response.headers);
                print(chunk);
                return response.status;
            }
            """);

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("VelaHttpClient.Send(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaHttpClient.OpenStream(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains(".StatusCode", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AbiV3LibraryExportsArraysAndOptions()
    {
        var library = VelaCompiler.CompileLibrary(new SourceText("""
            public ffi fn sum(values: Array<Int>) -> Option<Int> {
                if values.length < 2 { return none<Int>(); }
                return some<Int>(values[0] + values[1]);
            }
            """, "sum.vela"), "acme.sum");

        Assert.False(library.Compilation.HasErrors, string.Join(Environment.NewLine, library.Compilation.Diagnostics.Select(static item => item.Message)));
        var exportItem = Assert.Single(library.Exports);
        Assert.Equal(["Array<Int>"], exportItem.Parameters);
        Assert.Equal("Option<Int>", exportItem.ReturnType);
        Assert.Equal(3, VelaAbiManifest.RequiredVersion(library.Exports));
        Assert.Contains("VelaAbiCodec.DecodeArray<int>", library.Compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaAbiCodec.EncodeOption(", library.Compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AbiV3ImportsCompileAndV2CompositesAreRejected()
    {
        var exports = new[] { new VelaFfiExport("sum", "vela_acme_sum_sum", ["Array<Int>"], "Option<Int>") };
        foreach (var (version, expectError) in new[] { (3, false), (2, true) })
        {
            var manifest = VelaAbiManifest.Create("acme.sum", "0.1.0", "win-x64", "acme_sum.dll", exports, version);
            var compilation = VelaCompiler.Compile(
                new SourceText("""
                    include vela.core;
                    include acme.sum as sum;
                    fn main() -> Int {
                        var values = Array<Int>(2);
                        values[0] = 20;
                        values[1] = 22;
                        let result = sum.sum(values);
                        return result.value;
                    }
                    """, "app.vela"),
                [new VelaLibraryImport("acme.sum", "acme_sum.dll", manifest)]);

            if (expectError)
            {
                Assert.Contains(compilation.Diagnostics, static item => item.Code == "VEL3010");
            }
            else
            {
                Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
                Assert.Contains("VelaAbiCodec.EncodeArray(", compilation.GeneratedSource, StringComparison.Ordinal);
                Assert.Contains("VelaAbiCodec.DecodeOption<int>", compilation.GeneratedSource, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("wasm32", "browser-wasm", true, ".wasm")]
    [InlineData("windows", "win-x64", false, ".exe")]
    [InlineData("linux-arm64", "linux-arm64", false, "")]
    [InlineData("osx-arm64", "osx-arm64", false, "")]
    public void TargetAliasesResolve(string alias, string rid, bool wasm, string extension)
    {
        var target = BuildTargetResolver.Resolve(alias);

        Assert.Equal(rid, target.RuntimeIdentifier);
        Assert.Equal(wasm, target.IsWebAssembly);
        Assert.Equal(extension, target.ExecutableExtension);
    }

    /// <summary>The .NET that a distribution builds names itself, and packages only exist for the names that every distribution shares.</summary>
    [Theory]
    [InlineData("linux-x64", Architecture.X64, "linux-x64")]
    [InlineData("linux-musl-arm64", Architecture.Arm64, "linux-musl-arm64")]
    [InlineData("ubuntu.24.04-x64", Architecture.X64, "linux-x64")]
    [InlineData("fedora.42-arm64", Architecture.Arm64, "linux-arm64")]
    [InlineData("alpine.3.22-x64", Architecture.X64, "linux-musl-x64")]
    public void ALinuxDistributionUsesTheSharedTarget(string identifier, Architecture architecture, string expected) =>
        Assert.Equal(expected, BuildTargetResolver.PortableLinuxIdentifier(identifier, architecture));

    [Fact]
    public void SharedLibraryNamesFollowTheTarget()
    {
        Assert.Equal("acme_math.dll", BuildTargetResolver.Resolve("win-x64").SharedLibraryFileName("acme_math"));
        Assert.Equal("libacme_math.dylib", BuildTargetResolver.Resolve("osx-arm64").SharedLibraryFileName("acme_math"));
        Assert.Equal("libacme_math.so", BuildTargetResolver.Resolve("linux-x64").SharedLibraryFileName("acme_math"));
    }

    [Fact]
    public void CoverageInstrumentationMatchesItsAnalyzer()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            include vela.core;
            fn classify(x: Int) -> Int {
                if x > 10 { return 2; }
                return 1;
            }
            @test
            fn test_small() -> Void {
                assert classify(3) == 1, "small";
            }
            """, "coverage.vela"), new VelaCompileOptions(TestMode: true, Coverage: true));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        var locations = VelaCoverageAnalyzer.ExtractStatementLocations(compilation.GeneratedSource!);
        Assert.NotEmpty(locations);
        var all = VelaCoverageAnalyzer.Analyze(compilation.GeneratedSource!, new HashSet<string>(locations, StringComparer.Ordinal));
        Assert.Equal(100, all.Percent);
        var none = VelaCoverageAnalyzer.Analyze(compilation.GeneratedSource!, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal(0, none.CoveredStatements);
        Assert.Equal(all.TotalStatements, none.TotalStatements);
        Assert.Contains("coverage.vela", none.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void DebugHooksEmitStatementHookCalls()
    {
        var compilation = CompileWithOptions(
            "fn main() -> Int { let x = 1; return x; }",
            new VelaCompileOptions(DebugHooks: true));

        Assert.False(compilation.HasErrors);
        Assert.Contains("VelaDebugger.Statement(", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("new VelaDebugVariable(\"x\", \"Int\", () => (object)(x))", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("(object?)", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void DocumentationGeneratorRendersTagsAndSkipsHidden()
    {
        var result = VelaDocumentationGenerator.Generate(new SourceText("""
            /// Adds two numbers.
            /// @param a First addend.
            /// @param b Second addend.
            /// @returns The sum.
            fn add(a: Int, b: Int) -> Int { return a + b; }

            /// Internal helper.
            @doc(hidden)
            fn secret() -> Int { return 0; }
            """, "math.vela"));

        Assert.False(result.HasErrors);
        Assert.Contains("## `add`", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("| `a` | First addend. |", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("**Returns** The sum.", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.Markdown, StringComparison.Ordinal);
    }

    private static VelaCompilation Compile(string code) => VelaCompiler.Compile(new SourceText(code, "feature.vela"));

    private static VelaCompilation CompileWithOptions(string code, VelaCompileOptions options) =>
        VelaCompiler.Compile(new SourceText(code, "feature.vela"), options);
}
