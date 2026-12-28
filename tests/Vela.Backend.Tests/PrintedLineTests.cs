using Xunit;

namespace Vela.Backend.Tests;

/// <summary><c>print($"...")</c> does not create the text, and prints the same as if it did.</summary>
public sealed class PrintedLineTests
{
    private const string Printed = "VelaConsole.WriteLine($\"";

    [Theory]
    [InlineData("print($\"{name}\");", true)]
    [InlineData("print($\"{number} {name}\");", true)]
    [InlineData("print($\"{number} {name}: {number}, {numbers}\");", true)]
    [InlineData("console.write_line($\"{number} {name}\");", true)]
    [InlineData("print(\"text\");", false)]
    [InlineData("print($\"{number}\" + name);", false)]
    [InlineData("print($\"{number} {await wait(2)}\");", false)]
    [InlineData("console.write_line($\"{number} {await wait(2)}\");", false)]
    [InlineData("console.write($\"{number} {name}\");", false)]
    [InlineData("console.write_error_line($\"{number} {name}\");", false)]
    public void OnlyALineThatIsAnInterpolatedStringGoesWithoutItsText(string statement, bool isPrinted)
    {
        var source = $$"""
            include vela.core.console as console;
            async fn wait(value: Int) -> Int { return value; }
            async fn show(name: Text, number: Int, numbers: List<Int>) -> Void { {{statement}} }
            async fn main() -> Void { await show("ñ {0} }", -7, [1]); }
            """;
        Assert.Equal(isPrinted, GeneratedProgram.Generate(source, optimize: true).Contains(Printed, StringComparison.Ordinal));
        Assert.DoesNotContain(Printed, GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void WhatAValuePrintsGoesBeforeItsLine()
    {
        var output = GeneratedProgram.RunBothWays("""
            fn number(value: Int) -> Int { print($"number {value}"); return value; }
            fn nested(value: Int) -> Int { print($"nested {number(value)} of {number(value + 1)}"); return value; }
            fn main() -> Void {
                print($"{number(1)} {nested(2)} {number(4)}");
                try { print($"{number(5)} {10 / number(0)} {number(6)}"); } catch VelaRuntimeException error { print("failed"); }
                print($"{number(7)}");
            }
            """);

        Assert.Equal(
            ["number 1", "number 2", "number 3", "nested 2 of 3", "number 4", "1 2 4", "number 5", "number 0", "failed", "number 7", "7"],
            output.ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void AValueThatChangesLaterIsPrintedAsItWas()
    {
        var output = GeneratedProgram.RunBothWays("""
            include vela.core.text;
            fn grow(numbers: List<Int>) -> Int { numbers.append(numbers.count); return numbers.count; }
            fn main() -> Void {
                let numbers: List<Int> = [];
                var total = 0;
                for i in 0..3 { print($"{numbers.count} {grow(numbers)} {numbers.count} {total}"); total += i; }
                let long = text.repeat("long ", 10000);
                print($"{long}{total}{long}");
                print($"{total}");
            }
            """);

        var lines = output.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        Assert.Equal(["0 1 1 0", "1 2 2 0", "2 3 3 1"], lines[..3]);
        Assert.Equal(100_001, lines[3].Length);
        Assert.Equal("3", lines[4]);
    }

    [Fact]
    public void AFunctionThatPrintsHasNoRoomOfItsOwnForTheLine()
    {
        // With the handler of .NET in the function, each call would clear it, also when it prints nothing.
        var generated = GeneratedProgram.Generate("""
            fn walk(depth: Int) -> Int {
                if depth < 0 { print($"{depth} {depth} {depth} {depth} {depth}"); return 0; }
                return walk(depth - 1) + walk(depth - 2);
            }
            fn main() -> Void { print(walk(5)); }
            """, optimize: true);
        Assert.Contains(Printed, generated, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Create(", generated, StringComparison.Ordinal);
    }
}
