using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.Core.Syntax;

public abstract record TypeSyntax : SyntaxNode;

/// <summary>Represents a named type, optionally qualified by the alias of an imported module (<c>stock.Item</c>).</summary>
public sealed record NamedTypeSyntax(
    SyntaxToken Identifier,
    SyntaxToken? LessToken,
    IReadOnlyList<TypeSyntax> TypeArguments,
    SyntaxToken? GreaterToken,
    SyntaxToken? QuestionToken,
    SyntaxToken? Qualifier = null) : TypeSyntax
{
    public override TextSpan Span => TextSpan.FromBounds((Qualifier ?? Identifier).Span.Start, (QuestionToken ?? GreaterToken ?? Identifier).Span.End);
}

/// <summary>Represents a fixed-arity tuple type.</summary>
public sealed record TupleTypeSyntax(
    SyntaxToken LeftParenthesis,
    IReadOnlyList<TypeSyntax> Elements,
    SyntaxToken RightParenthesis,
    SyntaxToken? QuestionToken = null) : TypeSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(LeftParenthesis.Span.Start, (QuestionToken ?? RightParenthesis).Span.End);
}

/// <summary>Represents a typed function value such as <c>Fn&lt;(Text), Void&gt;</c>.</summary>
public sealed record FunctionTypeSyntax(
    SyntaxToken FnKeyword,
    SyntaxToken LessToken,
    SyntaxToken LeftParenthesis,
    IReadOnlyList<TypeSyntax> ParameterTypes,
    SyntaxToken RightParenthesis,
    SyntaxToken Comma,
    TypeSyntax ReturnType,
    SyntaxToken GreaterToken,
    SyntaxToken? QuestionToken = null) : TypeSyntax
{
    public override TextSpan Span => TextSpan.FromBounds(FnKeyword.Span.Start, (QuestionToken ?? GreaterToken).Span.End);
}

public sealed record GenericParameterSyntax(
    SyntaxToken Identifier,
    SyntaxToken? ColonToken,
    TypeSyntax? Constraint) : SyntaxNode
{
    public override TextSpan Span => Constraint is null
        ? Identifier.Span
        : TextSpan.FromBounds(Identifier.Span.Start, Constraint.Span.End);
}

public sealed record ParameterSyntax(
    SyntaxToken Identifier,
    SyntaxToken ColonToken,
    TypeSyntax Type,
    SyntaxToken? EqualsToken = null,
    ExpressionSyntax? DefaultValue = null) : SyntaxNode
{
    public bool IsOptional => DefaultValue is not null;

    public override TextSpan Span => TextSpan.FromBounds(Identifier.Span.Start, (DefaultValue ?? (SyntaxNode)Type).Span.End);
}
