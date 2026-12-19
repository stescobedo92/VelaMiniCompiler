using Vela.Backend.Semantics;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>The signature displayed while typing a call: its label, parameter labels, and the active parameter.</summary>
internal sealed record SignatureHelpInfo(string Label, IReadOnlyList<string> Parameters, int ActiveParameter);

/// <summary>An inlay hint rendered inline by the editor, such as the inferred type of a <c>let</c> binding.</summary>
internal readonly record struct InlayHintEntry(int Offset, string Label);

/// <summary>One text edit of a quick fix, in current-text offsets.</summary>
internal readonly record struct QuickFixEdit(TextSpan Span, string NewText);

/// <summary>A machine-applicable fix for one diagnostic, ready to serialize as an LSP code action.</summary>
internal sealed record QuickFix(string Title, Diagnostic Diagnostic, TextSpan DiagnosticSpan, IReadOnlyList<QuickFixEdit> Edits);

/// <summary>
/// The second wave of editor features: signature help, inlay hints, semantic tokens, and quick fixes.
/// Like <see cref="LanguageFeatures"/>, everything here reads the shared per-version semantic view.
/// </summary>
internal static class AdvancedLanguageFeatures
{
    /// <summary>
    /// Finds the call whose argument list contains <paramref name="offset"/> and describes its signature.
    /// The enclosing '(' is found by scanning backwards with bracket depth, the callee is resolved through
    /// the semantic model (or the built-in table), and the active parameter is the number of top-level
    /// commas between that '(' and the cursor.
    /// </summary>
    public static bool TryGetSignatureHelp(in SemanticView view, int offset, out SignatureHelpInfo info)
    {
        info = null!;
        var text = view.Current.Text;
        offset = Math.Clamp(offset, 0, text.Length);
        var depth = 0;
        var activeParameter = 0;
        var openParen = -1;
        for (var index = offset - 1; index >= 0; index--)
        {
            var character = text[index];
            if (character is ')' or ']' or '}')
            {
                depth++;
            }
            else if (character is '(' or '[' or '{')
            {
                if (depth == 0)
                {
                    if (character != '(')
                    {
                        return false;
                    }

                    openParen = index;
                    break;
                }

                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                activeParameter++;
            }
            else if (character == ';' && depth == 0)
            {
                return false;
            }
        }

        if (openParen < 0)
        {
            return false;
        }

        var nameEnd = openParen;
        while (nameEnd > 0 && text[nameEnd - 1] is ' ' or '\t')
        {
            nameEnd--;
        }

        // A generic call (name<T>(...)) puts '>' directly before '('; step over the type argument list.
        if (nameEnd > 0 && text[nameEnd - 1] == '>')
        {
            var angleDepth = 0;
            var cursor = nameEnd - 1;
            for (; cursor >= 0; cursor--)
            {
                if (text[cursor] == '>')
                {
                    angleDepth++;
                }
                else if (text[cursor] == '<' && --angleDepth == 0)
                {
                    break;
                }
            }

            nameEnd = cursor;
        }

        var nameStart = nameEnd;
        while (nameStart > 0 && Identifiers.IsPart(text[nameStart - 1]))
        {
            nameStart--;
        }

        if (nameStart == nameEnd || !Identifiers.IsStart(text[nameStart]))
        {
            return false;
        }

        string? label = null;
        if (LanguageFeatures.TryFindSymbol(view, nameStart, out var symbol, out _)
            && symbol.Kind is VelaSymbolKind.Function or VelaSymbolKind.Method)
        {
            label = symbol.Detail;
        }
        else if (nameStart == 0 || text[nameStart - 1] != '.')
        {
            if (LanguageFeatures.TryFindBuiltin(view, nameStart, out var builtin, out _))
            {
                label = builtin!.Signature;
            }
            else if (view.HasModel && view.Index.FindTopLevel(text.AsSpan(nameStart, nameEnd - nameStart)) is { Kind: VelaSymbolKind.Function } function)
            {
                label = function.Detail;
            }
        }

        if (label is null)
        {
            return false;
        }

        var parameters = SplitParameters(label);
        info = new SignatureHelpInfo(label, parameters, Math.Min(activeParameter, Math.Max(0, parameters.Count - 1)));
        return true;
    }

    /// <summary>Splits the parameter list of a signature label such as <c>fn add(a: Int, b: Int) -&gt; Int</c>.</summary>
    internal static IReadOnlyList<string> SplitParameters(string label)
    {
        var open = label.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
        {
            return [];
        }

        var result = new List<string>();
        var parenDepth = 0;
        var angleDepth = 0;
        var bracketDepth = 0;
        var start = open + 1;
        for (var index = open; index < label.Length; index++)
        {
            switch (label[index])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    if (--parenDepth == 0)
                    {
                        AddParameter(result, label.AsSpan(start, index - start));
                        return result;
                    }

                    break;
                case '<':
                    angleDepth++;
                    break;
                case '>':
                    angleDepth = Math.Max(0, angleDepth - 1);
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                    break;
                case ',' when parenDepth == 1 && angleDepth == 0 && bracketDepth == 0:
                    AddParameter(result, label.AsSpan(start, index - start));
                    start = index + 1;
                    break;
            }
        }

        return result;

        static void AddParameter(List<string> parameters, ReadOnlySpan<char> text)
        {
            var trimmed = text.Trim();
            if (!trimmed.IsEmpty)
            {
                parameters.Add(trimmed.ToString());
            }
        }
    }

    /// <summary>
    /// Collects inferred-type hints for local bindings whose declaration carries no type annotation,
    /// restricted to the requested current-text range. A binding counts as unannotated when the next
    /// non-blank character after its name is not ':'.
    /// </summary>
    public static void CollectInlayHints(in SemanticView view, int rangeStart, int rangeEnd, List<InlayHintEntry> results)
    {
        results.Clear();
        if (!view.HasModel)
        {
            return;
        }

        var text = view.Current.Text;
        foreach (var symbol in view.Model.Declarations)
        {
            if (symbol.Kind != VelaSymbolKind.Local || symbol.Type is not { IsUnknown: false } type)
            {
                continue;
            }

            if (!LanguageFeatures.TryGetDeclaration(view, symbol, out var nameSpan)
                || nameSpan.Start < rangeStart
                || nameSpan.Start > rangeEnd)
            {
                continue;
            }

            var afterName = nameSpan.End;
            while (afterName < text.Length && text[afterName] is ' ' or '\t')
            {
                afterName++;
            }

            if (afterName < text.Length && text[afterName] == ':')
            {
                continue;
            }

            results.Add(new InlayHintEntry(nameSpan.End, $": {type}"));
        }

        results.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
    }

    /// <summary>The token types of the semantic-token legend, in legend order.</summary>
    public static readonly string[] SemanticTokenTypes =
    [
        "keyword", "type", "function", "method", "parameter", "variable", "property", "enumMember", "number", "string", "operator", "comment"
    ];

    private const int KeywordToken = 0;
    private const int TypeToken = 1;
    private const int FunctionToken = 2;
    private const int MethodToken = 3;
    private const int ParameterToken = 4;
    private const int VariableToken = 5;
    private const int PropertyToken = 6;
    private const int EnumMemberToken = 7;
    private const int NumberToken = 8;
    private const int StringToken = 9;
    private const int OperatorToken = 10;
    private const int CommentToken = 11;

    /// <summary>
    /// Builds the delta-encoded semantic-token stream of the current text. Keywords, literals, operators,
    /// and comments come from a fresh lex of the current text; identifiers are classified through the
    /// semantic model when it is exact. Multi-line tokens (block comments, strings) are split per line,
    /// as LSP semantic tokens cannot cross line boundaries.
    /// </summary>
    public static void CollectSemanticTokens(in SemanticView view, List<int> data)
    {
        data.Clear();
        var lex = new VelaLexer(view.Current).Lex();
        var tokens = new List<(TextSpan Span, int Type)>();
        foreach (var token in lex.Tokens)
        {
            var type = ClassifyToken(view, token);
            if (type >= 0 && token.Span.Length > 0)
            {
                tokens.Add((token.Span, type));
            }
        }

        foreach (var trivia in lex.Trivia)
        {
            if (trivia.Span.Length > 0)
            {
                tokens.Add((trivia.Span, CommentToken));
            }
        }

        tokens.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        var previousLine = 0;
        var previousCharacter = 0;
        foreach (var (span, type) in tokens)
        {
            // Split a token into one segment per line it touches.
            var segmentStart = span.Start;
            while (segmentStart < span.End)
            {
                var position = LspPositions.ToPosition(view.Current, segmentStart);
                var lineSpan = view.Current.GetLineSpan(position.Line);
                var segmentEnd = Math.Min(span.End, lineSpan.Start + lineSpan.Length);
                if (segmentEnd > segmentStart)
                {
                    var character = segmentStart - lineSpan.Start;
                    data.Add(position.Line - previousLine);
                    data.Add(position.Line == previousLine ? character - previousCharacter : character);
                    data.Add(segmentEnd - segmentStart);
                    data.Add(type);
                    data.Add(0);
                    previousLine = position.Line;
                    previousCharacter = character;
                }

                segmentStart = segmentEnd;
                while (segmentStart < span.End && view.Current.Text[segmentStart] is '\r' or '\n')
                {
                    segmentStart++;
                }
            }
        }
    }

    private static int ClassifyToken(in SemanticView view, SyntaxToken token)
    {
        if (token.Kind is >= TokenKind.LetKeyword and <= TokenKind.NilKeyword)
        {
            return KeywordToken;
        }

        switch (token.Kind)
        {
            case TokenKind.IntegerLiteral or TokenKind.FloatLiteral:
                return NumberToken;
            case TokenKind.StringLiteral or TokenKind.InterpolatedStringStart
                or TokenKind.InterpolatedStringMiddle or TokenKind.InterpolatedStringEnd:
                return StringToken;
            case TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
                or TokenKind.EqualsEquals or TokenKind.BangEquals or TokenKind.Bang
                or TokenKind.AmpersandAmpersand or TokenKind.PipePipe
                or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret or TokenKind.Tilde
                or TokenKind.LessLess or TokenKind.GreaterGreater
                or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual
                or TokenKind.Arrow or TokenKind.FatArrow:
                return OperatorToken;
            case TokenKind.Identifier when view.IsExact
                && LanguageFeatures.TryFindSymbol(view, token.Span.Start, out var symbol, out _):
                return symbol.Kind switch
                {
                    VelaSymbolKind.Function => FunctionToken,
                    VelaSymbolKind.Method => MethodToken,
                    VelaSymbolKind.Parameter => ParameterToken,
                    VelaSymbolKind.Local or VelaSymbolKind.Constant => VariableToken,
                    VelaSymbolKind.Field => PropertyToken,
                    VelaSymbolKind.EnumMember => EnumMemberToken,
                    VelaSymbolKind.Record or VelaSymbolKind.Class or VelaSymbolKind.Struct
                        or VelaSymbolKind.Interface or VelaSymbolKind.Enum => TypeToken,
                    _ => -1
                };
            default:
                return -1;
        }
    }

    /// <summary>
    /// Creates the quick fix for <paramref name="diagnostic"/> when one is known to be safe to apply
    /// mechanically: VEL3008 adds (or swaps in) the <c>L</c> suffix the diagnostic itself suggests, VELW005
    /// renames every occurrence of an unused binding to its <c>_</c>-prefixed form, and VELW006 rewrites
    /// the <c>var</c> of a never-reassigned binding to <c>let</c>. Fixes are only offered on an exact
    /// model, so an edit can never land on stale offsets.
    /// </summary>
    public static bool TryCreateQuickFix(in SemanticView view, Diagnostic diagnostic, List<Occurrence> scratch, out QuickFix fix)
    {
        fix = null!;
        if (!view.IsExact || !view.Delta.TryToNew(diagnostic.Span, out var span))
        {
            return false;
        }

        var text = view.Current.Text;
        switch (diagnostic.Code)
        {
            case "VEL3008":
            {
                if (span.Length == 0 || span.End > text.Length)
                {
                    return false;
                }

                QuickFixEdit edit;
                var last = text[span.End - 1];
                if (last is 'U' or 'u')
                {
                    edit = new QuickFixEdit(new TextSpan(span.End - 1, 1), "L");
                }
                else if (char.IsAsciiDigit(last) || (span.Length > 2 && text[span.Start] == '0'))
                {
                    edit = new QuickFixEdit(new TextSpan(span.End, 0), "L");
                }
                else
                {
                    return false;
                }

                fix = new QuickFix("Use a Long literal (add 'L' suffix)", diagnostic, span, [edit]);
                return true;
            }
            case "VELW005":
            {
                if (!TryLocateBindingName(view, diagnostic, span, out var nameSpan))
                {
                    return false;
                }

                var rejection = LanguageFeatures.PrepareRename(view, nameSpan.Start, out var symbol, out _);
                if (rejection != RenameRejection.None || symbol.Name.StartsWith('_'))
                {
                    return false;
                }

                LanguageFeatures.CollectRenameSpans(view, symbol, scratch);
                var edits = new QuickFixEdit[scratch.Count];
                for (var index = 0; index < scratch.Count; index++)
                {
                    edits[index] = new QuickFixEdit(new TextSpan(scratch[index].Span.Start, 0), "_");
                }

                fix = new QuickFix($"Prefix '{symbol.Name}' with '_' (intentionally unused)", diagnostic, span, edits);
                return true;
            }
            case "VELW006":
            {
                if (!TryLocateBindingName(view, diagnostic, span, out var nameSpan))
                {
                    return false;
                }

                var keywordEnd = nameSpan.Start;
                while (keywordEnd > 0 && text[keywordEnd - 1] is ' ' or '\t')
                {
                    keywordEnd--;
                }

                if (keywordEnd < 3
                    || !text.AsSpan(keywordEnd - 3, 3).SequenceEqual("var")
                    || (keywordEnd > 3 && Identifiers.IsPart(text[keywordEnd - 4])))
                {
                    return false;
                }

                fix = new QuickFix("Declare with 'let' instead of 'var'", diagnostic, span, [new QuickFixEdit(new TextSpan(keywordEnd - 3, 3), "let")]);
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// Locates the binding name inside a lint diagnostic span (which may cover the whole declaration) by
    /// finding the quoted name of the diagnostic message as a whole word inside the span.
    /// </summary>
    private static bool TryLocateBindingName(in SemanticView view, Diagnostic diagnostic, TextSpan span, out TextSpan nameSpan)
    {
        nameSpan = default;
        var text = view.Current.Text;
        if (span.End > text.Length || span.Length == 0)
        {
            return false;
        }

        var firstQuote = diagnostic.Message.IndexOf('\'', StringComparison.Ordinal);
        var secondQuote = firstQuote < 0 ? -1 : diagnostic.Message.IndexOf('\'', firstQuote + 1);
        if (secondQuote <= firstQuote + 1)
        {
            return false;
        }

        var name = diagnostic.Message.AsSpan(firstQuote + 1, secondQuote - firstQuote - 1);
        var within = text.AsSpan(span.Start, span.Length);
        var from = 0;
        while (from < within.Length)
        {
            var found = within[from..].IndexOf(name, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            var start = from + found;
            var end = start + name.Length;
            if ((start == 0 || !Identifiers.IsPart(within[start - 1]))
                && (end == within.Length || !Identifiers.IsPart(within[end])))
            {
                nameSpan = new TextSpan(span.Start + start, name.Length);
                return true;
            }

            from = start + 1;
        }

        return false;
    }
}
