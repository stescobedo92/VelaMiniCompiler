using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A match over <c>Bool</c>, whose two values are all that it can have.</summary>
[Collection(GeneratedBuildGroup.Name)]
public sealed class BoolMatchTests
{
    [Fact]
    public async Task TrueAndFalseAreEveryCase()
    {
        var lines = await LanguageFeatureTests.RunAsync("""
            const YES = true;
            fn word(flag: Bool) -> Text { return match flag { case true => "yes", case false => "no" }; }
            fn number(flag: Bool) -> Int { match flag { case false { return 0; } case YES { return 1; } } }
            fn other(flag: Bool) -> Int { return match flag { case true => 1, default => 2 }; }
            fn main() -> Void { print($"{word(true)} {word(false)} {number(true)} {number(false)} {other(false)}"); }
            """);
        Assert.Equal(["yes no 1 0 2"], lines);
    }

    [Theory]
    [InlineData("print(match flag { case true => 1 });", "Match over 'Bool' is not exhaustive; missing: false.")]
    [InlineData("match flag { case false { } }", "Match over 'Bool' is not exhaustive; missing: true.")]
    [InlineData("print(match flag { case true => 1, case false => 2, default => 3 });", "The default arm is unreachable because all variants are already matched.")]
    public void AMissingOrRepeatedCaseIsReported(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($"fn show(flag: Bool) -> Void {{ {statement} }} fn main() -> Void {{ show(true); }}", "bool.vela"));
        Assert.Equal(message, Assert.Single(compilation.Diagnostics).Message);
    }
}
