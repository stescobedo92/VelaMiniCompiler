using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Core.Tests;

public sealed class InterpolatedStringTests
{
    [Fact]
    public void LexerSplitsTextSegmentsAroundHoles()
    {
        var tokens = Lex("$\"a {x} b {y + 1} c\"");

        Assert.Equal(
            [TokenKind.InterpolatedStringStart, TokenKind.Identifier, TokenKind.InterpolatedStringMiddle, TokenKind.Identifier, TokenKind.Plus, TokenKind.IntegerLiteral, TokenKind.InterpolatedStringEnd, TokenKind.EndOfFile],
            tokens.Select(static token => token.Kind));
        Assert.Equal("a ", tokens[0].Value);
        Assert.Equal(" b ", tokens[2].Value);
        Assert.Equal(" c", tokens[6].Value);
    }

    [Fact]
    public void HolesTrackNestedBracesAndInterpolatedStrings()
    {
        var tokens = Lex("$\"x{apply(fn(a: Int) -> Text { return $\"<{a}>\"; }, 1)}w\"");

        Assert.Equal(TokenKind.InterpolatedStringStart, tokens[0].Kind);
        Assert.Equal(2, tokens.Count(static token => token.Kind == TokenKind.InterpolatedStringStart));
        Assert.Equal(2, tokens.Count(static token => token.Kind == TokenKind.InterpolatedStringEnd));
        Assert.Equal("w", tokens[^2].Value);
    }

    [Fact]
    public void DoubledBracesAndEscapesAreLiteralText()
    {
        var tokens = Lex("$\"{{set}}\\t\\\"q\\\"\"");

        var literal = Assert.Single(tokens, static token => token.Kind == TokenKind.StringLiteral);
        Assert.Equal("{set}\t\"q\"", literal.Value);
    }

    [Fact]
    public void SingleClosingBraceIsReported()
    {
        var result = new VelaLexer(new SourceText("$\"a } b\"", "interp.vela")).Lex();

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == "L011");
    }

    [Fact]
    public void ParserBuildsInterpolatedStringExpressions()
    {
        var result = VelaParser.Parse(new SourceText("let greeting = $\"Hi {name}, {count + 1}!\";", "interp.vela"));

        Assert.Empty(result.Diagnostics);
        var let = Assert.IsType<LetStatementSyntax>(result.Root.Members[0]);
        var interpolated = Assert.IsType<InterpolatedStringExpressionSyntax>(let.Initializer);
        Assert.Equal(2, interpolated.Holes.Count);
        Assert.Equal(3, interpolated.TextTokens.Count);
        Assert.IsType<BinaryExpressionSyntax>(interpolated.Holes[1]);
        Assert.Equal("!", interpolated.TextTokens[2].Value);
    }

    private static IReadOnlyList<SyntaxToken> Lex(string text)
    {
        var result = new VelaLexer(new SourceText(text, "interp.vela")).Lex();
        Assert.Empty(result.Diagnostics);
        return result.Tokens;
    }
}
