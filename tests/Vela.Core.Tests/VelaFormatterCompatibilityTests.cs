using Vela.Core.Formatting;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Core.Tests;

/// <summary>Scenarios ported from the v0.4 formatter branch onto the canonical formatter.</summary>
public sealed class VelaFormatterCompatibilityTests
{
    [Fact]
    public void FormatNormalizesSpacingAndIndentation()
    {
        const string code = "fn   main( )  ->  Int {\nlet x:Int=1+2;\nif(x>1){\nprint( \"hi\" );}\nreturn x;\n}\n";

        Assert.Equal(
            "fn main() -> Int {\n    let x: Int = 1 + 2;\n    if (x > 1) {\n        print(\"hi\"); }\n    return x;\n}\n",
            Format(code));
    }

    [Fact]
    public void FormatKeepsElseOnSameLineAsClosingBrace()
    {
        const string code = "fn f(value: Int) -> Int {\n    if value == 1 {\n        return 1;\n    } else {\n        return 0;\n    }\n}\n";

        var formatted = Format(code);
        Assert.Contains("} else {", formatted, StringComparison.Ordinal);
        Assert.Equal(code, formatted);
    }

    [Fact]
    public void FormatPreservesCommentsVerbatim()
    {
        const string code = """
            # Hash comment
            // Line comment
            /// Doc comment
            /* Block comment */
            /** Doc block */
            /* outer /* nested */ still comment */
            fn main() -> Int {
                let message: Text = "Hello"; // trailing
                return 0;
            }
            """;

        var formatted = Format(code + "\n");
        Assert.Contains("# Hash comment", formatted, StringComparison.Ordinal);
        Assert.Contains("// Line comment", formatted, StringComparison.Ordinal);
        Assert.Contains("/// Doc comment", formatted, StringComparison.Ordinal);
        Assert.Contains("/* Block comment */", formatted, StringComparison.Ordinal);
        Assert.Contains("/** Doc block */", formatted, StringComparison.Ordinal);
        Assert.Contains("/* outer /* nested */ still comment */", formatted, StringComparison.Ordinal);
        Assert.Contains("// trailing", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Format(formatted));
    }

    [Fact]
    public void FormatPreservesGenericAndNullableSpacing()
    {
        const string code = """
            record Box<T> {
                value: T;
            }

            fn identity<T>(value: T) -> T {
                return value;
            }

            fn main() -> Int {
                var boxed: Box<Int> = Box<Int>(identity<Int>(1));
                let optional: Int? = boxed.value;
                let negative: Int = -1;
                let same: Bool = optional == 1;
                return negative;
            }
            """;

        var formatted = Format(code + "\n");
        Assert.Contains("Box<Int>", formatted, StringComparison.Ordinal);
        Assert.Contains("identity<Int>(1)", formatted, StringComparison.Ordinal);
        Assert.Contains("Int?", formatted, StringComparison.Ordinal);
        Assert.Contains("= -1;", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Format(formatted));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FormatIsIdempotentOnRealisticSource(string newline)
    {
        const string code = """
            include vela.core;

            fn factorial(value: Int) -> Int {
                if value <= 1 {
                    return 1;
                } else {
                    return value * factorial(value - 1);
                }
            }

            fn main() -> Int {
                var total: Int = 0;
                for level in [1, 2, 3] {
                    total = total + factorial(level);
                }

                switch total {
                    case 9 {
                        print("nine");
                    }
                    default {
                        print(total);
                    }
                }

                return 0;
            }
            """;

        var once = Format(code.ReplaceLineEndings(newline) + newline);
        Assert.Equal(code.ReplaceLineEndings(newline) + newline, once);
        Assert.Equal(once, Format(once));
    }

    [Fact]
    public void FormatKeepsRecordPatternsOnOneLine()
    {
        const string code = """
            record ServerConfig {
                host: Text;
                port: Int;
            }

            fn main() -> Void {
                let (name, workers) = ("api", 8);
                let config = ServerConfig("localhost", 8080);
                let ServerConfig { host, port } = config;
                print(host);
                print(port);
            }
            """;

        var before = VelaParser.Parse(new SourceText(code + "\n", "destructuring.vela"));
        var formatted = Format(code + "\n");
        var after = VelaParser.Parse(new SourceText(formatted, "destructuring.vela"));

        Assert.Empty(before.Diagnostics);
        Assert.Empty(after.Diagnostics);
        Assert.Contains("let ServerConfig { host, port } = config;", formatted, StringComparison.Ordinal);
        Assert.Equal(before.Root.Members.Count, after.Root.Members.Count);
    }

    [Fact]
    public void FormatRefusesLexErrorsWithoutChangingText()
    {
        const string code = "fn main() -> Int {\n    let broken: Text = \"oops;\n    return 0;\n}\n";

        Assert.Equal(code, Format(code));
    }

    [Fact]
    public void FormatCollapsesBlankLinesAndEndsWithSingleNewline()
    {
        Assert.Equal(
            "fn main() -> Int {\n    return 0;\n}\n",
            Format("fn main() -> Int {\n\n\n    return 0;\n}\n\n"));
        Assert.Equal(string.Empty, Format("   \n  "));
    }

    private static string Format(string source) => VelaFormatter.Format(new SourceText(source, "format.vela"));
}
