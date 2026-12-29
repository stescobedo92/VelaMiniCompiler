using Vela.Backend;
using Vela.Backend.Abi;
using Vela.Backend.Capabilities;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class CallbackAndCapabilityTests
{
    [Fact]
    public void CapturingLambdaEmitsTypedDelegate()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            fn main() -> Int {
                let prefix = "Hello ";
                let format: Fn<(Text), Text> = fn(name: Text) -> Text {
                    return prefix + name;
                };
                print(format("Vela"));
                return 0;
            }
            """, "callback.vela"));

        Assert.False(compilation.HasErrors);
        Assert.Contains("Func<string, string>", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("((Func<string, string>)((string name) =>", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void CatalogLoadsAndRejectsUnknownCapability()
    {
        var catalogPath = Path.Combine(VelaBackendTests.FindRepositoryRoot(), "eng", "capabilities", "vela-capabilities.json");

        Assert.True(File.Exists(catalogPath), $"Missing catalog at {catalogPath}");
        var catalog = VelaCapabilityCatalog.Load(catalogPath);
        Assert.Throws<VelaCapabilityException>(() => catalog.Resolve(["unknown"]));
        var resolved = catalog.Resolve(["sqlite", "aspnet-server"]);
        Assert.Equal(2, resolved.Count);
        Assert.Equal("sqlite", resolved[0].Id);
    }

    [Fact]
    public void CompileConsumerBindsTextAndDecimalLibraryImport()
    {
        var manifest = VelaAbiManifest.Create(
            "vela.echo",
            "0.1.0",
            "win-x64",
            "vela_echo.dll",
            [
                new VelaFfiExport("echo", "vela_vela_echo_echo", ["Text"], "Text"),
                new VelaFfiExport("scale", "vela_vela_echo_scale", ["Decimal"], "Decimal")
            ]);
        var compilation = VelaCompiler.Compile(
            new SourceText("""
                include vela.echo as echo;
                fn main() -> Int {
                    print(echo.echo("hi"));
                    return 0;
                }
                """, "app.vela"),
            [new VelaLibraryImport("vela.echo", "vela_echo.dll", manifest)]);

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("VelaText.FromString", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Matches(@"string Import_echo_echo\(string value0, string sourceLocation\)\s*\{\s*VelaConsole\.Flush\(\);", compilation.GeneratedSource!);
        Assert.Contains("out VelaAbiBuffer", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("VelaAbiStatus.Success", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("ToUtf8String()", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(\"hi\", \"app.vela:3:11\")", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("throw VelaAbiFailure.Create(__status, sourceLocation);", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ToManagedString()", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void CompileConsumerSupportsLegacyAbiV1TextImport()
    {
        var manifest = VelaAbiManifest.Create(
            "vela.echo",
            "0.1.0",
            "win-x64",
            "vela_echo.dll",
            [new VelaFfiExport("echo", "vela_vela_echo_echo", ["Text"], "Text"), new VelaFfiExport("beep", "vela_vela_echo_beep", [], "Unit")],
            abiVersion: 1);
        var compilation = VelaCompiler.Compile(
            new SourceText("""
                include vela.echo as echo;
                fn main() -> Int {
                    print(echo.echo("hi"));
                    return 0;
                }
                """, "app.vela"),
            [new VelaLibraryImport("vela.echo", "vela_echo.dll", manifest)]);

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("ToManagedString()", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("out VelaAbiBuffer", compilation.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("internal static void Import_echo_beep() { VelaConsole.Flush(); RawImport_echo_beep(); }", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AbiHeaderWriterEmitsTextAndDecimalTypes()
    {
        var manifest = VelaAbiManifest.Create(
            "acme.echo",
            "1.0.0",
            "win-x64",
            "acme_echo.dll",
            [new VelaFfiExport("echo", "vela_acme_echo_echo", ["Text"], "Text")]);
        var header = VelaAbiHeaderWriter.Write(manifest);
        Assert.Contains("typedef struct vela_text", header, StringComparison.Ordinal);
        Assert.Contains("typedef struct vela_buffer", header, StringComparison.Ordinal);
        Assert.Contains("vela_status vela_acme_echo_echo", header, StringComparison.Ordinal);
        Assert.Contains("vela_buffer_release", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.2.0-beta.1+5", "v1.2.0-beta.1+5 ")]
    [InlineData("1.0 */ int x; /*", "v1.0____int_x____ ")]
    [InlineData("1\n#define A", "v1__define_A ")]
    [InlineData("1\\\n\u2028é", "v1____ ")]
    public void AHeaderNamesThePackageOnlyInItsComment(string version, string expected)
    {
        var export = new VelaFfiExport("echo", "vela_acme_echo", ["Int"], "Int");

        var header = VelaAbiHeaderWriter.Write(VelaAbiManifest.Create("acme", version, "win-x64", "acme.dll", [export]));

        var comment = Assert.Single(header.Split('\n'), static line => line.StartsWith("/* package: ", StringComparison.Ordinal));
        Assert.Contains(expected, comment, StringComparison.Ordinal);
        Assert.Equal(comment.Length - 2, comment.IndexOf("*/", StringComparison.Ordinal));
        Assert.Equal(VelaAbiHeaderWriter.Write(VelaAbiManifest.Create("acme", "1", "win-x64", "acme.dll", [export])).Split('\n').Length, header.Split('\n').Length);
    }

    [Fact]
    public void TheNamesOfAnImportedLibraryAreTextsOfTheProgram()
    {
        const string name = "a\"\n\u2028b";
        var manifest = VelaAbiManifest.Create("vela.echo", "0.1.0", "win-x64", name + ".dll", [new VelaFfiExport("echo", name, ["Int"], "Int")]);

        var compilation = VelaCompiler.Compile(
            new SourceText("include vela.echo as echo; fn main() -> Int { return echo.echo(1); }", "app.vela"),
            [new VelaLibraryImport("vela.echo", "echo.dll", manifest)]);

        Assert.False(compilation.HasErrors);
        Assert.Contains("[LibraryImport(\"a\\\"\\n\\u2028b\", EntryPoint = \"a\\\"\\n\\u2028b\")]", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryExportUsesAbiV2StatusOutProtocol()
    {
        var library = VelaCompiler.CompileLibrary(
            new SourceText("""
                public ffi fn echo(value: Text) -> Text {
                    return value;
                }
                """, "echo.vela"),
            "acme.echo");

        Assert.False(library.Compilation.HasErrors, string.Join(Environment.NewLine, library.Compilation.Diagnostics.Select(static item => item.Message)));
        Assert.Contains("VelaAbiBuffer* result", library.Compilation.GeneratedSource!, StringComparison.Ordinal);
        Assert.Contains("VelaAbiBuffer.FromUtf8", library.Compilation.GeneratedSource!, StringComparison.Ordinal);
        Assert.Contains("vela_buffer_release", library.Compilation.GeneratedSource!, StringComparison.Ordinal);
        Assert.Contains("(int)VelaAbiStatus.Success", library.Compilation.GeneratedSource!, StringComparison.Ordinal);
    }

    [Fact]
    public void SqliteModuleMarksRequiresSqlite()
    {
        var compilation = VelaCompiler.Compile(new SourceText("""
            include vela.core.sqlite as db;
            fn main() -> Void {
                let database = db.open(":memory:");
                db.close(database);
            }
            """, "sqlite.vela"));

        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics.Select(static item => item.Message)));
        Assert.True(compilation.RequiresSqlite);
        Assert.Contains("using Vela.Sqlite;", compilation.GeneratedSource, StringComparison.Ordinal);
    }
}
