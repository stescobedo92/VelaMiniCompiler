using Vela.Core.Lexing;
using Vela.Core.Source;
using Xunit;

namespace Vela.Core.Tests;

public sealed class NumericLiteralTests
{
    [Theory]
    [InlineData("0xFF", 255L)]
    [InlineData("0Xff_ff", 65535L)]
    [InlineData("0b1010", 10L)]
    [InlineData("0B1111_0000", 240L)]
    [InlineData("1_000_000", 1_000_000L)]
    [InlineData("3_000_000_000L", 3_000_000_000L)]
    [InlineData("0x7FFF_FFFF_FFFF_FFFFL", long.MaxValue)]
    [InlineData("42u", 42L)]
    public void IntegerLiteralsSupportRadixSeparatorsAndSuffixes(string text, long expected)
    {
        var token = LexSingle(text);

        Assert.Equal(TokenKind.IntegerLiteral, token.Kind);
        Assert.Equal(expected, token.Value);
        Assert.Equal(text, token.Text);
    }

    [Theory]
    [InlineData("1.5", 1.5d)]
    [InlineData("1e3", 1000d)]
    [InlineData("2.5E-3", 0.0025d)]
    [InlineData("6.022_140e+23", 6.02214e23d)]
    [InlineData("10d", 10d)]
    public void DoubleLiteralsSupportExponentsAndSeparators(string text, double expected)
    {
        var token = LexSingle(text);

        Assert.Equal(TokenKind.FloatLiteral, token.Kind);
        Assert.Equal(expected, (double)token.Value!);
    }

    [Fact]
    public void FloatAndDecimalSuffixesProduceTypedValues()
    {
        Assert.Equal(2.5f, LexSingle("2.5f").Value);
        Assert.Equal(19.99m, LexSingle("19.99m").Value);
        Assert.Equal(1500m, LexSingle("1.5e3M").Value);
        Assert.Equal(TokenKind.FloatLiteral, LexSingle("7f").Kind);
    }

    [Theory]
    [InlineData("1_", "L010")]
    [InlineData("1__0", "L010")]
    [InlineData("0x", "L010")]
    [InlineData("0x_F", "L010")]
    [InlineData("1.5L", "L010")]
    [InlineData("1e400", "L006")]
    [InlineData("1e39f", "L006")]
    [InlineData("9223372036854775808", "L007")]
    [InlineData("0x1_0000_0000_0000_0000", "L007")]
    public void MalformedOrOversizedLiteralsReportDiagnostics(string text, string code)
    {
        var result = new VelaLexer(new SourceText(text, "literal.vela")).Lex();

        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == code);
    }

    [Fact]
    public void SuffixLettersFollowedByWordCharactersAreNotSuffixes()
    {
        var result = new VelaLexer(new SourceText("10fx", "literal.vela")).Lex();

        Assert.Equal(TokenKind.IntegerLiteral, result.Tokens[0].Kind);
        Assert.Equal("10", result.Tokens[0].Text);
        Assert.Equal(TokenKind.Identifier, result.Tokens[1].Kind);
    }

    private static SyntaxToken LexSingle(string text)
    {
        var result = new VelaLexer(new SourceText(text, "literal.vela")).Lex();
        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.Tokens.Count);
        return result.Tokens[0];
    }
}
