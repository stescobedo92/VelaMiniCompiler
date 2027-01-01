using System.Globalization;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>The optimizer creates the text of an interpolated string in several ways, which all give the same text.</summary>
public sealed class InterpolatedTextTests
{
    private const string General = "string.Create(global::System.Globalization.CultureInfo.InvariantCulture, $\"";
    private const string Joined = "string.Concat(";
    private const string WithNumbers = "VelaNumberText.Join(";
    private const string OnlyNumber = ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
    private const string Real = "new VelaReal(real)";

    [Theory]
    [InlineData("{name}", " ?? string.Empty)")]
    [InlineData("{flag}", ".ToString()")]
    [InlineData("{whole}", OnlyNumber)]
    [InlineData("{-long}", OnlyNumber)]
    [InlineData("{unsigned}", OnlyNumber)]
    [InlineData("{real}", "VelaNumberText.Of(real)")]
    [InlineData("{single}", OnlyNumber)]
    [InlineData("{money}", "VelaNumberText.Of(")]
    [InlineData("{name}{name}", Joined)]
    [InlineData("{name}, {name}", Joined)]
    [InlineData("<{name}: {flag}", Joined)]
    [InlineData("{if flag { \"yes\" } else { name }}!", Joined)]
    [InlineData("n{whole}", WithNumbers)]
    [InlineData("{whole}n", WithNumbers)]
    [InlineData("{name}:{long}", WithNumbers)]
    [InlineData("({unsigned})", WithNumbers)]
    [InlineData("{real} {name}", WithNumbers + Real)]
    [InlineData("{single} {name}.", WithNumbers)]
    [InlineData("{name} {money}.", WithNumbers)]
    [InlineData("{{{name}{whole}}}", WithNumbers)]
    [InlineData("<{name}: {whole}", WithNumbers)]
    [InlineData("{flag} {name}{whole}", WithNumbers)]
    [InlineData("{whole}:{whole}", WithNumbers)]
    [InlineData("{money};{real}", WithNumbers)]
    [InlineData("{single}{name}{unsigned}", WithNumbers)]
    [InlineData("{name}{long}{name}{money}", WithNumbers)]
    [InlineData("w{whole}h{real}", WithNumbers)]
    [InlineData("{flag}{unsigned}{flag}{single}", WithNumbers)]
    [InlineData("{whole}{whole}", General)]
    [InlineData("({long}, {whole})", General)]
    [InlineData("{whole};{whole}.", General)]
    [InlineData("{whole}: {name} {whole}", General)]
    [InlineData("<{name}> <{name}>", General)]
    [InlineData("{long};{long};{long};{long}", General)]
    [InlineData("{maybe}", General)]
    [InlineData("{name}{maybe}", General)]
    [InlineData("{numbers.count} {color}", General)]
    [InlineData("{pair}", General)]
    [InlineData("{real}{real}", General + "{" + Real + "}{" + Real + "}")]
    [InlineData("{real}; {maybe} {if flag { real } else { 1.5 }}", General + "{" + Real + "}; ")]
    public void TheTextIsTheSameHoweverItIsCreated(string text, string expected)
    {
        var source = $$"""
            include vela.core.text;
            enum Color { Red, Green }
            record Pair { left: Int; right: Text; }
            fn show(name: Text, flag: Bool, whole: Int, long: Long, unsigned: UInt, real: Double, single: Float, money: Decimal, maybe: Option<Int>, numbers: List<Int>, color: Color, pair: Pair) -> Void {
                print("[" + $"{{text}}" + "]");
            }
            fn main() -> Void {
                show("", false, 0, 0L, 0u, 0.0, 0.0f, 0.0m, text.try_parse_int("x"), [], Color.Red, Pair(1, "a"));
                show("á😀 {0}", true, 7, 300L, 4294967295u, -0.0, 0.1f, 1.50m, text.try_parse_int("7"), [1], Color.Green, Pair(-2, ""));
                show("line\nline", true, -2147483647 - 1, 9223372036854775807L, 1u, 0.1 + 0.2, -3.4028235e38f, -79228162514264337593543950335m, text.try_parse_int("-7"), [1, 2], Color.Green, Pair(-2, "b"));
                show("{", false, 2147483647, -9223372036854775807L, 12u, -2.2250738585072014e-308, 1.17549435e-38f, -0.1234567890123456789012345678m, text.try_parse_int("0"), [1], Color.Red, Pair(0, "{}"));
                show(text.repeat("long ", 40), false, 1000000, -1L, 12u, 1.7976931348623157e308, 16777216.0f, 0.0000000000000000000000000001m, text.try_parse_int("0"), [1], Color.Red, Pair(0, "{}"));
            }
            """;
        Assert.Contains(expected, Line(GeneratedProgram.Generate(source, optimize: true)), StringComparison.Ordinal);
        Assert.Contains(General, Line(GeneratedProgram.Generate(source, optimize: false)), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);

        static string Line(string generated) => generated.Split('\n').Single(static line => line.Contains("\"[\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ADoubleOfAPrintedLineIsWrittenInTheShortWay()
    {
        // The line has room for 256 characters at first, so the numbers are before its end, across it and after it.
        const string Source = """
            include vela.core.text;
            fn show(name: Text, real: Double) -> Void { print($"{name}{real};{real}"); }
            fn main() -> Void {
                for length in 230..260 { show(text.repeat("x", length), 0.1 + 0.2); }
                show("", -0.0);
                show("price ", 19.99);
                show("", 1.7976931348623157e308);
            }
            """;
        var printed = GeneratedProgram.Generate(Source, optimize: true).Split('\n').Single(static line => line.Contains("VelaConsole.WriteLine($\"", StringComparison.Ordinal));
        Assert.Contains("{" + Real + "};{" + Real + "}", printed, StringComparison.Ordinal);

        var lines = GeneratedProgram.RunBothWays(Source).ReplaceLineEndings("\n").TrimEnd().Split('\n');
        Assert.Equal(33, lines.Length);
        for (var index = 0; index < 30; index++)
        {
            Assert.Equal(new string('x', 230 + index) + "0.30000000000000004;0.30000000000000004", lines[index]);
        }

        Assert.Equal(["-0;-0", "price 19.99;19.99", "1.7976931348623157E+308;1.7976931348623157E+308"], lines[30..]);
    }

    [Fact]
    public void TheCultureOfTheSystemDoesNotChangeTheText()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus ";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(
                ["-7", "-7", "-1.5", "-2.50", "n-7", "a -1.5", "-7;-7;-1.5", "a-7b-7"],
                GeneratedProgram.RunBothWays("""
                    fn show(whole: Int, long: Long, real: Double, money: Decimal, name: Text) -> Void {
                        print($"{whole}"); print($"{long}"); print($"{real}"); print($"{money}");
                        print($"n{whole}"); print($"{name} {real}"); print($"{whole};{long};{real}"); print($"{name}{whole}b{long}");
                    }
                    fn main() -> Void { show(-7, -7L, -1.5, -2.50m, "a"); }
                    """).ReplaceLineEndings("\n").TrimEnd().Split('\n'));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("{word(1)}{word(2)}{word(3)}")]
    [InlineData("{number(1)}")]
    [InlineData("{word(1)}{number(2)}{word(3)}")]
    [InlineData("{number(1)}, {number(2)}")]
    [InlineData("{number(1)}: {word(2)} {number(3)}")]
    [InlineData("{word(1)}{10 / number(0)}{word(3)}")]
    [InlineData("{number(1)}{10 / number(0)}{number(3)}")]
    [InlineData("{10 / number(0)}")]
    [InlineData("{word(1)}{word(10 / number(0))}{word(3)}")]
    [InlineData("{number(2147483647) + number(1)}, {number(3)}")]
    [InlineData("{same($\"{number(4)}{number(5)}\" == \"45\")}")]
    public void TheValuesAreComputedInOrderUntilOneFails(string text)
    {
        var output = GeneratedProgram.RunBothWays($$"""
            fn word(value: Int) -> Text { print($"word {value}"); return $"w{value}"; }
            fn number(value: Int) -> Int { print($"number {value}"); return value; }
            fn same(value: Bool) -> Text { print($"same {value}"); return "same"; }
            fn main() -> Void {
                try { print($"{{text}}"); } catch VelaRuntimeException error { print(error.message); }
            }
            """);
        Assert.Equal(text.Contains('/', StringComparison.Ordinal) || text.Contains('+', StringComparison.Ordinal), output.Contains("(program.vela:5:", StringComparison.Ordinal));
    }

    [Fact]
    public void ATextCanBeCreatedAnywhere()
    {
        const string Source = """
            const NAME: Text = "Ada";
            class Counter(start: Int) {
                var value: Int = start;
                var label: Text = $"{start}/{start}";
                fn next() -> Text { self.value += 1; return $"{self.value}|{self.value * 2}"; }
            }
            fn later(work: Fn<(Int), Text>) -> Text { return work(4); }
            async fn wait(value: Int) -> Int { return value; }
            async fn waits(value: Int) -> Text {
                let before = $"{value};{value}";
                let one = $"{await wait(value)}";
                let two = $"{value}:{await wait(value + 1)}";
                let texts = $"{before}{one}{await wait(9)}";
                return $"{before} {one} {two} {texts}" + $"{value},{value}" + $"n{value}";
            }
            async fn main() -> Void {
                let counter = Counter(5);
                print($"{NAME}:{3}" + $"{1},{2}" + counter.label + counter.next());
                print(later(fn(value: Int) -> Text { return $"{value}-{value}" + $"{value}" + $"v{value}"; }));
                print(await waits(6));
                for i in 0..3 { if $"{i}" == "1" || $"{i}.{i}" == "2.2" { print($"{i} {i}"); } }
            }
            """;
        Assert.Contains("Ada:31,25/56|12", GeneratedProgram.RunBothWays(Source), StringComparison.Ordinal);
        Assert.Contains(WithNumbers, GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionHasNoRoomOfItsOwnForTheCharacters()
    {
        // Each call would clear that room, also when it creates no text, and calls inside calls would fill the stack sooner.
        const string Source = """
            class Tree(depth: Int) {
                var below: List<Tree> = if depth == 0 { [] } else { [Tree(depth - 1)] };
                var label: Text = $"{depth},{depth}" + $"{depth}, {depth}, {depth}";
            }
            fn label(depth: Int) -> Text { return $"{depth};{depth}" + $"({depth}, {depth})"; }
            fn even(depth: Int) -> Text { return if depth == 0 { "" } else { label(depth) + odd(depth - 1) }; }
            fn odd(depth: Int) -> Text { return if depth == 0 { $"{depth}" } else { $"{depth}.{depth}" + even(depth - 1) }; }
            fn main() -> Void { print(even(20) + Tree(20).label); }
            """;
        var generated = GeneratedProgram.Generate(Source, optimize: true);
        Assert.DoesNotContain("stackalloc", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Span<char>", generated, StringComparison.Ordinal);
        Assert.Contains(WithNumbers, generated, StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(Source);
    }
}
