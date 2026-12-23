using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The function that a program starts with, and the statements outside of it.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class EntryPointTests
{
    [Fact]
    public async Task MainWithoutAReturnTypeReturnsVoid()
    {
        Assert.Equal(["ran"], await LanguageFeatureTests.RunAsync("""fn main() { print("ran"); }"""));
        Assert.Equal(["waited"], await LanguageFeatureTests.RunAsync("""async fn main() { print("waited"); }"""));
    }

    [Fact]
    public void AStatementNextToMainNeverRuns()
    {
        const string Code = """
            const LIMIT = 3;
            fn main() -> Void { print(LIMIT); }
            print("lost");
            print("lost too");
            """;
        var warning = Assert.Single(VelaCompiler.Compile(new SourceText(Code, "main.vela")).Diagnostics);
        Assert.Equal("VELW008", warning.Code);
        Assert.StartsWith("print(\"lost\")", Code[warning.Span.Start..], StringComparison.Ordinal);
        Assert.Empty(VelaCompiler.Compile(new SourceText("const LIMIT = 3; print(LIMIT);", "script.vela")).Diagnostics);
    }
}
