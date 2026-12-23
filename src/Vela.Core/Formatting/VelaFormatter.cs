using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Core.Formatting;

/// <summary>
/// Formats Vela source: re-indents with four spaces per nesting level, normalizes spacing within each line, and
/// wraps lines longer than <see cref="MaxLineWidth"/> at a bracketed list, while keeping the author's line breaks,
/// comments, literal spellings, and token sequence.
/// </summary>
/// <remarks>
/// <para>
/// Indentation follows brackets: every line that opens '{', '(' or '[' indents the lines up to the matching
/// closer by one level, and a line whose first token is a closer (even after a leading block comment) aligns
/// with the line that opened it. A line that continues an expression or a declaration of the previous line goes one
/// more level in, and the block that such a header opens aligns with its first line. A comment on its own line before a closer keeps the inner level, as in gofmt
/// and rustfmt. Runs of blank lines collapse to one; blank lines directly after an opening bracket or before a
/// closing one are removed.
/// </para>
/// <para>
/// A line longer than <see cref="MaxLineWidth"/> is wrapped at the outermost '(' or '[' list, first from the
/// left, that opens and closes on it and has a top-level ',': each element moves to its own line one level
/// deeper and the closer to a line of its own. Lines that are still too long are wrapped the same way. Lists
/// inside braces, generic brackets, or interpolated strings, and the name lists of <c>let (a, b)</c> and variant
/// patterns, are never wrapped; lines without a wrappable list stay long. No trailing comma is added.
/// </para>
/// <para>
/// The output uses the line ending that dominates the input and ends with exactly one line break. Formatting
/// is idempotent. Files with lexical or syntax errors are returned unchanged together with the errors.
/// </para>
/// </remarks>
public static class VelaFormatter
{
    /// <summary>The number of spaces per indentation level.</summary>
    public const int IndentSize = 4;

    /// <summary>
    /// The longest line, in characters including indentation, that the formatter leaves alone. A longer line is
    /// wrapped when it contains a '(' or '[' list with a top-level ',' that opens and closes on it.
    /// </summary>
    public const int MaxLineWidth = 100;

    /// <summary>Formats <paramref name="source"/>, or returns its text unchanged when it has syntax errors.</summary>
    public static string Format(SourceText source) => FormatWithDiagnostics(source).Text;

    /// <summary>Formats <paramref name="source"/> and reports whether it changed or could not be formatted.</summary>
    public static FormatResult FormatWithDiagnostics(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);

        // The parser decides which '<'/'>' are comparisons and which '-' are unary; it also rejects files the
        // formatter must not touch. Its tokens and comments are reused, so the source is lexed only once.
        var parse = VelaParser.Parse(source);
        var errors = CollectErrors(parse.Diagnostics);
        if (errors is not null)
        {
            return new FormatResult(source.Text, isChanged: false, errors);
        }

        var lex = parse.Lex ?? new VelaLexer(source).Lex();
        var markers = DeepSyntax.Run(parse.Root, () => OperatorMarkerCollector.Collect(parse.Root));
        lex = SplitGenericCloses(lex, markers);
        var formatted = FormattingWriter.Write(source.Text, lex, markers);
        return new FormatResult(formatted, !string.Equals(formatted, source.Text, StringComparison.Ordinal), []);
    }

    /// <summary>
    /// Returns true when <paramref name="source"/> parses and formatting would not change it. Files with syntax
    /// errors return false; use <see cref="FormatWithDiagnostics"/> to tell the two cases apart.
    /// </summary>
    public static bool IsFormatted(SourceText source) => FormatWithDiagnostics(source).IsFormatted;

    /// <summary>
    /// In <c>List&lt;Int&gt;=</c> the lexer produced one '>=' token that the parser split into a generic '>' and an
    /// '='. Every '>=' that is not a marked comparison is split the same way, and so are the '>>' and '>>='
    /// tokens that are not a marked shift or compound assignment (they close two generic lists), so the
    /// writer closes the generic lists and spaces the assignment. The token list is copied only when such
    /// a token exists.
    /// </summary>
    private static LexResult SplitGenericCloses(LexResult lex, List<int> markers)
    {
        List<SyntaxToken>? split = null;
        for (var index = 0; index < lex.Tokens.Count; index++)
        {
            var token = lex.Tokens[index];
            if (token.Kind is TokenKind.GreaterOrEqual or TokenKind.GreaterGreater or TokenKind.GreaterGreaterEquals
                && markers.BinarySearch(token.Span.Start) < 0)
            {
                if (split is null)
                {
                    split = new List<SyntaxToken>(lex.Tokens.Count + 4);
                    for (var copied = 0; copied < index; copied++)
                    {
                        split.Add(lex.Tokens[copied]);
                    }
                }

                split.Add(new SyntaxToken(TokenKind.Greater, new TextSpan(token.Span.Start, 1), ">"));
                if (token.Kind != TokenKind.GreaterOrEqual)
                {
                    split.Add(new SyntaxToken(TokenKind.Greater, new TextSpan(token.Span.Start + 1, 1), ">"));
                }

                if (token.Kind != TokenKind.GreaterGreater)
                {
                    split.Add(new SyntaxToken(TokenKind.Equals, new TextSpan(token.Span.Start + (token.Kind == TokenKind.GreaterOrEqual ? 1 : 2), 1), "="));
                }

                continue;
            }

            split?.Add(token);
        }

        return split is null ? lex : lex with { Tokens = split };
    }

    private static List<Diagnostic>? CollectErrors(IReadOnlyList<Diagnostic> diagnostics)
    {
        List<Diagnostic>? errors = null;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                (errors ??= []).Add(diagnostic);
            }
        }

        return errors;
    }
}
