using Vela.Core.Diagnostics;
using Vela.Core.Formatting;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

/// <summary>Parsing, precedence, and formatting of the bitwise operators.</summary>
public sealed class BitwiseOperatorTests
{
    [Fact]
    public void BitwisePrecedenceMatchesTheCFamily()
    {
        // 1 | 2 ^ 3 & 4 << 1 + 2 parses as 1 | (2 ^ (3 & (4 << (1 + 2)))).
        var statement = ParseSingleLet("fn main() -> Int { let x = 1 | 2 ^ 3 & 4 << 1 + 2; return x; }");

        var or = Assert.IsType<BinaryExpressionSyntax>(statement.Initializer);
        Assert.Equal(TokenKind.Pipe, or.OperatorToken.Kind);
        var xor = Assert.IsType<BinaryExpressionSyntax>(or.Right);
        Assert.Equal(TokenKind.Caret, xor.OperatorToken.Kind);
        var and = Assert.IsType<BinaryExpressionSyntax>(xor.Right);
        Assert.Equal(TokenKind.Ampersand, and.OperatorToken.Kind);
        var shift = Assert.IsType<BinaryExpressionSyntax>(and.Right);
        Assert.Equal(TokenKind.LessLess, shift.OperatorToken.Kind);
        var add = Assert.IsType<BinaryExpressionSyntax>(shift.Right);
        Assert.Equal(TokenKind.Plus, add.OperatorToken.Kind);
    }

    [Fact]
    public void ShiftsAndComplementParseAsOperators()
    {
        var statement = ParseSingleLet("fn main() -> Int { let x = ~1 >> 2; return x; }");

        var shift = Assert.IsType<BinaryExpressionSyntax>(statement.Initializer);
        Assert.Equal(TokenKind.GreaterGreater, shift.OperatorToken.Kind);
        var complement = Assert.IsType<UnaryExpressionSyntax>(shift.Left);
        Assert.Equal(TokenKind.Tilde, complement.OperatorToken.Kind);
    }

    [Theory]
    [InlineData("fn main() -> Int { var x = 1; x &= 2; return x; }")]
    [InlineData("fn main() -> Int { var x = 1; x |= 2; return x; }")]
    [InlineData("fn main() -> Int { var x = 1; x ^= 2; return x; }")]
    [InlineData("fn main() -> Int { var x = 1; x <<= 2; return x; }")]
    [InlineData("fn main() -> Int { var x = 1; x >>= 2; return x; }")]
    [InlineData("fn main() -> Int { let values: List<List<Int>> = [[1]]; return values[0][0]; }")]
    [InlineData("fn main() -> Int { var values: List<List<Int>> = [[1]]; values = [[2]]; return values[0][0]; }")]
    public void BitwiseFormsParseWithoutErrors(string code)
    {
        Assert.Empty(Errors(Parse(code)));
    }

    [Fact]
    public void FormatterSpacesBitwiseOperatorsButNotGenericCloses()
    {
        var formatted = VelaFormatter.Format(new SourceText(
            "fn main()->Int{let x=1|2^3&4;let values:List<List<Int>>=[[1]];return x<<2;}",
            "bitwise.vela"));

        Assert.Contains("let x = 1 | 2 ^ 3 & 4;", formatted, StringComparison.Ordinal);
        Assert.Contains("List<List<Int>>", formatted, StringComparison.Ordinal);
        Assert.Contains("return x << 2;", formatted, StringComparison.Ordinal);
    }

    private static LetStatementSyntax ParseSingleLet(string code)
    {
        var result = Parse(code);
        Assert.Empty(Errors(result));
        var function = Assert.IsType<FunctionDeclarationSyntax>(result.Root.Members[0]);
        return Assert.IsType<LetStatementSyntax>(function.Body.Statements[0]);
    }

    private static ParseResult Parse(string code) => VelaParser.Parse(new SourceText(code, "test.vela"));

    private static Diagnostic[] Errors(ParseResult result) =>
        result.Diagnostics.Where(static item => item.Severity == DiagnosticSeverity.Error).ToArray();
}
