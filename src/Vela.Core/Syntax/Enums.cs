using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.Core.Syntax;

/// <summary>Declares a strongly typed ordinal value set.</summary>
public sealed record EnumDeclarationSyntax(
    SyntaxToken? PublicKeyword,
    SyntaxToken EnumKeyword,
    SyntaxToken Identifier,
    SyntaxToken LeftBrace,
    IReadOnlyList<EnumMemberSyntax> Members,
    SyntaxToken RightBrace,
    DocumentationCommentSyntax? Documentation = null,
    IReadOnlyList<AttributeSyntax>? Attributes = null) : StatementSyntax
{
    public override TextSpan Span => TextSpan.FromBounds((PublicKeyword ?? EnumKeyword).Span.Start, RightBrace.Span.End);
}

/// <summary>
/// Declares one enum member. A member with a field list, such as <c>Circle(radius: Double)</c>, is a variant
/// that carries data; an enum with at least one such variant is an algebraic data type.
/// </summary>
public sealed record EnumMemberSyntax(
    SyntaxToken Identifier,
    SyntaxToken? Separator,
    DocumentationCommentSyntax? Documentation = null,
    IReadOnlyList<AttributeSyntax>? Attributes = null,
    SyntaxToken? LeftParenthesis = null,
    IReadOnlyList<ParameterSyntax>? Fields = null,
    SyntaxToken? RightParenthesis = null) : SyntaxNode
{
    /// <summary>Gets whether this variant declares a field list (possibly empty).</summary>
    public bool HasFields => LeftParenthesis is not null;

    public override TextSpan Span => TextSpan.FromBounds(Identifier.Span.Start, (Separator ?? RightParenthesis ?? Identifier).Span.End);
}
