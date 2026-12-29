using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.Core.Syntax;

public sealed record CompilationUnitSyntax(
    IReadOnlyList<StatementSyntax> Members,
    SyntaxToken EndOfFileToken) : SyntaxNode
{
    /// <summary>The number of nested levels of the tree. <see cref="DeepSyntax"/> uses it.</summary>
    public int Depth { get; init; }

    /// <summary>
    /// The levels of all the default values that are not a literal or a name together. A default value can call a function
    /// that has another one, and the compiler emits it there, so the walk of a program can need these levels too.
    /// </summary>
    public int DefaultLevels { get; init; }

    public override TextSpan Span => Members.Count == 0
        ? EndOfFileToken.Span
        : TextSpan.FromBounds(Members[0].Span.Start, EndOfFileToken.Span.End);
}
