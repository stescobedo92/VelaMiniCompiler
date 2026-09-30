using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;

namespace Vela.Core.Formatting;

/// <summary>
/// Formats Vela source: re-indents with four spaces per nesting level and normalizes spacing within each line
/// while keeping the author's line breaks, comments, literal spellings, and token sequence.
/// </summary>
/// <remarks>
/// <para>
/// Indentation follows brackets: every line that opens '{', '(' or '[' indents the lines up to the matching
/// closer by one level, a line that starts with a closer aligns with the line that opened it, and a line that
/// continues an expression (it starts with, or the previous line ends with, a binary operator or '.') gets one
/// extra level. Runs of blank lines collapse to one; blank lines directly after '{' or before '}' are removed.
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

    /// <summary>Formats <paramref name="source"/>, or returns its text unchanged when it has syntax errors.</summary>
    public static string Format(SourceText source) => FormatWithDiagnostics(source).Text;

    /// <summary>Formats <paramref name="source"/> and reports whether it changed or could not be formatted.</summary>
    public static FormatResult FormatWithDiagnostics(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);

        // The parser decides which '<'/'>' are comparisons and which '-' are unary; it also rejects files the
        // formatter must not touch. Its own token list is not exposed, so the formatter lexes once more to get
        // the line breaks and comments.
        var parse = VelaParser.Parse(source);
        var errors = CollectErrors(parse.Diagnostics);
        if (errors is not null)
        {
            return new FormatResult(source.Text, isChanged: false, errors);
        }

        var lex = new VelaLexer(source).Lex();
        var markers = OperatorMarkerCollector.Collect(parse.Root);
        var formatted = FormattingWriter.Write(source.Text, lex, markers);
        return new FormatResult(formatted, !string.Equals(formatted, source.Text, StringComparison.Ordinal), []);
    }

    /// <summary>
    /// Returns true when <paramref name="source"/> parses and formatting would not change it. Files with syntax
    /// errors return false; use <see cref="FormatWithDiagnostics"/> to tell the two cases apart.
    /// </summary>
    public static bool IsFormatted(SourceText source) => FormatWithDiagnostics(source).IsFormatted;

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
