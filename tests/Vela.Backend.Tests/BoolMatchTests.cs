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

    [Fact]
    public void AnOperationNeedsNoParentheses() => Assert.Equal("1 2 2 1 1 1 found 1 1", GeneratedProgram.RunBothWays("""
        fn number(flag: Bool) -> Int { return match flag { case true => 1, case false => 2 }; }
        fn show(k: Double, n: Int, t: Text) -> Void {
            let first = match k > 1.0 { case true => 1, case false => 2 };
            let second = match n != 3 && k > 1.0 { case true => 1, case false => 2 };
            let third = match k < 1.0 { case true => match n == 3 { case true => 3, case false => 4 }, case false => 2 };
            let fourth = match t == "a" { case true => 1, case false => 2 };
            let fifth = match true ^ (n > 3) { case true => 1, case false => 2 };
            let sixth = match n < 3 || k >= 1.5 { case true => 1, case false => 2 };
            let text = match t + "b" { case "ab" => "found", default => "unknown" };
            let part = match "x" + t + "b" { case "xab" => 1, default => 2 };
            let whole = match n * 2 - 1 { case 5 => 1, default => 2 };
            print($"{first} {second} {third} {fourth} {fifth} {sixth} {text} {part} {whole}");
        }
        fn main() -> Void { show(1.5, 3, "a"); }
        """).Trim());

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
