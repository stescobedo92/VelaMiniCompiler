using Vela.Core.Formatting;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

public sealed class GenericCloseSplitTests
{
    [Theory]
    [InlineData("let xs: List<Int>=[1, 2];")]
    [InlineData("var table: HashMap<Text, List<Int>>= HashMap<Text, List<Int>>();")]
    [InlineData("let pair: Fn<(Int), Int>=fn(x: Int) -> Int { return x; };")]
    public void GenericCloseFollowedByEqualsParses(string code)
    {
        var result = VelaParser.Parse(new SourceText(code, "split.vela"));

        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == Diagnostics.DiagnosticSeverity.Error);
        Assert.NotNull(Assert.IsAssignableFrom<StatementSyntax>(result.Root.Members[0]));
    }

    [Fact]
    public void ComparisonsWithGreaterOrEqualStillParseAsOperators()
    {
        var result = VelaParser.Parse(new SourceText("let ok = count>=limit;", "compare.vela"));

        Assert.Empty(result.Diagnostics);
        var let = Assert.IsType<LetStatementSyntax>(result.Root.Members[0]);
        Assert.Equal(Lexing.TokenKind.GreaterOrEqual, Assert.IsType<BinaryExpressionSyntax>(let.Initializer).OperatorToken.Kind);
    }

    [Fact]
    public void FormatterSeparatesSplitGenericCloseFromAssignment()
    {
        var source = new SourceText("fn main() -> Void {\n    let xs: List<Int>=[1, 2];\n    print(xs.count>=2);\n}\n", "fmt.vela");

        var formatted = VelaFormatter.Format(source);

        Assert.Equal("fn main() -> Void {\n    let xs: List<Int> = [1, 2];\n    print(xs.count >= 2);\n}\n", formatted);
        Assert.True(VelaFormatter.IsFormatted(new SourceText(formatted, "fmt.vela")));
    }
}
