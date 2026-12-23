using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.Core.Syntax;

public abstract record ExpressionSyntax : SyntaxNode;

public sealed record LiteralExpressionSyntax(SyntaxToken LiteralToken) : ExpressionSyntax
{
    public override TextSpan Span => LiteralToken.Span;
}

public sealed record NameExpressionSyntax(SyntaxToken Identifier) : ExpressionSyntax
{
    public override TextSpan Span => Identifier.Span;
}

public sealed record MemberAccessExpressionSyntax(
    ExpressionSyntax Receiver,
    SyntaxToken DotToken,
    SyntaxToken Member) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Receiver.Span.Start, Member.Span.End);
}

public sealed record IndexExpressionSyntax(
    ExpressionSyntax Receiver,
    SyntaxToken LeftBracket,
    ExpressionSyntax Index,
    SyntaxToken RightBracket) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Receiver.Span.Start, RightBracket.Span.End);
}

public sealed record UnaryExpressionSyntax(
    SyntaxToken OperatorToken,
    ExpressionSyntax Operand) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(OperatorToken.Span.Start, Operand.Span.End);
}

/// <summary>Waits asynchronously for a Vela future within an async function.</summary>
public sealed record AwaitExpressionSyntax(
    SyntaxToken AwaitKeyword,
    ExpressionSyntax Expression) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(AwaitKeyword.Span.Start, Expression.Span.End);
}

public sealed record BinaryExpressionSyntax(
    ExpressionSyntax Left,
    SyntaxToken OperatorToken,
    ExpressionSyntax Right) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Left.Span.Start, Right.Span.End);
}

/// <summary>An assignment; <see cref="EqualsToken"/> is '=' or a compound operator such as '+='.</summary>
public sealed record AssignmentExpressionSyntax(
    ExpressionSyntax Target,
    SyntaxToken EqualsToken,
    ExpressionSyntax Value) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Target.Span.Start, Value.Span.End);

    /// <summary>Gets whether this is a compound assignment such as <c>x += 1</c>.</summary>
    public bool IsCompound => EqualsToken.Kind != TokenKind.Equals;

    /// <summary>Gets the binary operator a compound assignment applies, or <see cref="TokenKind.BadToken"/> for '='.</summary>
    public TokenKind BinaryOperatorKind => EqualsToken.Kind switch
    {
        TokenKind.PlusEquals => TokenKind.Plus,
        TokenKind.MinusEquals => TokenKind.Minus,
        TokenKind.StarEquals => TokenKind.Star,
        TokenKind.SlashEquals => TokenKind.Slash,
        TokenKind.PercentEquals => TokenKind.Percent,
        TokenKind.AmpersandEquals => TokenKind.Ampersand,
        TokenKind.PipeEquals => TokenKind.Pipe,
        TokenKind.CaretEquals => TokenKind.Caret,
        TokenKind.LessLessEquals => TokenKind.LessLess,
        TokenKind.GreaterGreaterEquals => TokenKind.GreaterGreater,
        _ => TokenKind.BadToken
    };
}

public sealed record ParenthesizedExpressionSyntax(
    SyntaxToken LeftParenthesis,
    ExpressionSyntax Expression,
    SyntaxToken RightParenthesis) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(LeftParenthesis.Span.Start, RightParenthesis.Span.End);
}

/// <summary>Represents a fixed-arity tuple value.</summary>
public sealed record TupleExpressionSyntax(
    SyntaxToken LeftParenthesis,
    IReadOnlyList<ExpressionSyntax> Elements,
    SyntaxToken RightParenthesis) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(LeftParenthesis.Span.Start, RightParenthesis.Span.End);
}

public sealed record CallExpressionSyntax(
    ExpressionSyntax Callee,
    SyntaxToken? LessToken,
    IReadOnlyList<TypeSyntax> TypeArguments,
    SyntaxToken? GreaterToken,
    SyntaxToken LeftParenthesis,
    IReadOnlyList<CallArgumentSyntax> Arguments,
    SyntaxToken RightParenthesis) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Callee.Span.Start, RightParenthesis.Span.End);
}

/// <summary>Represents one positional or named call argument.</summary>
public sealed record CallArgumentSyntax(
    SyntaxToken? Name,
    SyntaxToken? ColonToken,
    ExpressionSyntax Expression) : SyntaxNode
{
    public bool IsNamed => Name is not null;

    public override TextSpan Span => TextSpan.FromBounds((Name?.Span.Start ?? Expression.Span.Start), Expression.Span.End);
}

/// <summary>Represents <c>record with { field: value }</c>, a copy of a record in which some fields change.</summary>
public sealed record WithExpressionSyntax(
    ExpressionSyntax Receiver,
    SyntaxToken WithKeyword,
    SyntaxToken LeftBrace,
    IReadOnlyList<CallArgumentSyntax> Fields,
    SyntaxToken RightBrace) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(Receiver.Span.Start, RightBrace.Span.End);
}

public sealed record ListExpressionSyntax(
    SyntaxToken LeftBracket,
    IReadOnlyList<ExpressionSyntax> Elements,
    SyntaxToken RightBracket) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(LeftBracket.Span.Start, RightBracket.Span.End);
}

/// <summary>
/// An integer range such as <c>0..n</c> (end excluded) or <c>1..=n step 2</c> (end included). Ranges are
/// iteration headers: they are valid only as the collection of a <c>for</c> loop.
/// </summary>
public sealed record RangeExpressionSyntax(
    ExpressionSyntax Start,
    SyntaxToken OperatorToken,
    ExpressionSyntax End,
    SyntaxToken? StepKeyword,
    ExpressionSyntax? Step) : ExpressionSyntax
{
    /// <summary>Gets whether the end value is part of the range (<c>..=</c>).</summary>
    public bool IsInclusive => OperatorToken.Kind == TokenKind.DotDotEquals;

    public override TextSpan Span => TextSpan.FromBounds(Start.Span.Start, (Step ?? End).Span.End);
}

/// <summary>
/// An interpolated string such as <c>$"Hello {name}!"</c>. <see cref="TextTokens"/> holds the literal text
/// around the holes (one more entry than <see cref="Holes"/>), each token's value being its decoded text.
/// </summary>
public sealed record InterpolatedStringExpressionSyntax(
    IReadOnlyList<SyntaxToken> TextTokens,
    IReadOnlyList<ExpressionSyntax> Holes) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(TextTokens[0].Span.Start, TextTokens[^1].Span.End);
}

/// <summary>A match that produces a value: <c>match subject { case pattern => value, default => value }</c>.</summary>
public sealed record MatchExpressionSyntax(
    SyntaxToken MatchKeyword,
    ExpressionSyntax Subject,
    SyntaxToken LeftBrace,
    IReadOnlyList<MatchArmSyntax> Arms,
    SyntaxToken RightBrace) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(MatchKeyword.Span.Start, RightBrace.Span.End);
}

/// <summary>One arm of a match expression; <see cref="Pattern"/> is null for the <c>default</c> arm.</summary>
public sealed record MatchArmSyntax(
    SyntaxToken Keyword,
    MatchPatternSyntax? Pattern,
    SyntaxToken Arrow,
    ExpressionSyntax Value) : SyntaxNode
{
    public bool IsDefault => Pattern is null;

    public override TextSpan Span => TextSpan.FromBounds(Keyword.Span.Start, Value.Span.End);
}

/// <summary>
/// A conditional that produces a value: <c>if condition { a } else { b }</c>. <see cref="WhenFalse"/> is either the
/// else branch's expression or, for <c>else if</c>, a nested <see cref="IfExpressionSyntax"/>.
/// </summary>
public sealed record IfExpressionSyntax(
    SyntaxToken IfKeyword,
    ExpressionSyntax Condition,
    ExpressionSyntax WhenTrue,
    SyntaxToken ElseKeyword,
    ExpressionSyntax WhenFalse,
    SyntaxToken EndToken) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(IfKeyword.Span.Start, Math.Max(EndToken.Span.End, WhenFalse.Span.End));
}

/// <summary>Represents an anonymous function value such as <c>fn() -&gt; Void { ... }</c>.</summary>
public sealed record LambdaExpressionSyntax(
    SyntaxToken FnKeyword,
    SyntaxToken LeftParenthesis,
    IReadOnlyList<ParameterSyntax> Parameters,
    SyntaxToken RightParenthesis,
    SyntaxToken Arrow,
    TypeSyntax ReturnType,
    BlockSyntax Body) : ExpressionSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(FnKeyword.Span.Start, Body.Span.End);
}
