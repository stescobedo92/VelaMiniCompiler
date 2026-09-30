using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Core.Parsing;

/// <summary>The syntax tree of one document and the diagnostics found while producing it.</summary>
/// <param name="Lex">The tokens and trivia the tree was built from, so tools need not lex the source again.</param>
public sealed record ParseResult(CompilationUnitSyntax Root, IReadOnlyList<Diagnostic> Diagnostics, LexResult? Lex = null)
{
    public bool HasErrors => Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}
