using System.Runtime.InteropServices;
using System.Text;
using Vela.Core.Lexing;

namespace Vela.Core.Formatting;

/// <summary>
/// Re-emits a lexed Vela file in one pass over its tokens and comments: indentation is recomputed from bracket
/// nesting, spacing between the items of a line is normalized, and line breaks stay where the author put them.
/// </summary>
/// <remarks>
/// Output goes to a single <see cref="StringBuilder"/> sized from the source. Token and comment text is appended
/// straight from the lexer's strings or from spans of the source, so the pass allocates nothing per token.
/// </remarks>
internal sealed class FormattingWriter
{
    private const int TabWidth = 4;
    private const string Blanks = " \t";

    private readonly string _source;
    private readonly List<int> _markers;
    private readonly string _newLine;
    private readonly StringBuilder _output;

    // One entry per open bracket: (indent of the line that opened it << 1) | 1 for a generic '<'. Generic
    // brackets are tracked so multi-line type argument lists indent, but they never outlive a real closer.
    private int[] _openers = new int[32];
    private int _openerCount;
    private int _markerIndex;

    private bool _hasOutput;
    private bool _atLineStart = true;
    private int _pendingLineBreaks;
    private int _lineIndent;

    // The previous item on the current line, which decides the spacing before the next one.
    private TokenKind _previousKind;
    private TokenRole _previousRole;
    private bool _previousIsComment;
    private bool _spaceAfterComment;

    // The last token (not comment) on the current line, remembered when the line ends.
    private bool _lineHasToken;
    private TokenKind _lineLastKind;
    private bool _previousLineOpenedBrace;

    private FormattingWriter(string source, List<int> markers)
    {
        _source = source;
        _markers = markers;
        _newLine = DetectNewLine(source);

        // Formatting mostly moves whitespace around; a little headroom covers files that gain indentation.
        _output = new StringBuilder(source.Length + (source.Length >> 4) + 16);
    }

    private enum TokenRole : byte
    {
        None,
        Binary,
        Unary,
        Generic,
        ContextualKeyword
    }

    /// <summary>Formats the tokens and comments of <paramref name="lex"/>, which was produced from <paramref name="source"/>.</summary>
    /// <param name="markers">Sorted positions from <see cref="OperatorMarkerCollector"/>.</param>
    public static string Write(string source, LexResult lex, List<int> markers) =>
        new FormattingWriter(source, markers).Run(lex);

    private string Run(LexResult lex)
    {
        ReadOnlySpan<SyntaxToken> tokens = lex.Tokens is List<SyntaxToken> list
            ? CollectionsMarshal.AsSpan(list)
            : lex.Tokens.ToArray();
        var trivia = lex.Trivia;
        var triviaIndex = 0;

        foreach (var token in tokens)
        {
            while (triviaIndex < trivia.Count && trivia[triviaIndex].Span.Start < token.Span.Start)
            {
                WriteComment(trivia[triviaIndex++]);
            }

            switch (token.Kind)
            {
                case TokenKind.NewLine:
                    EndLine();
                    break;
                case TokenKind.EndOfFile:
                    break;
                default:
                    WriteToken(token);
                    break;
            }
        }

        while (triviaIndex < trivia.Count)
        {
            WriteComment(trivia[triviaIndex++]);
        }

        if (_hasOutput)
        {
            _output.Append(_newLine);
        }

        return _output.ToString();
    }

    private void WriteToken(SyntaxToken token)
    {
        var kind = token.Kind;
        var role = Classify(token);
        if (_atLineStart)
        {
            BeginLine(IsCloser(kind, role) ? kind : TokenKind.BadToken, role);
        }
        else if (_previousIsComment ? _spaceAfterComment : NeedsSpace(_previousKind, _previousRole, kind, role))
        {
            _output.Append(' ');
        }

        _output.Append(token.Text);
        TrackBrackets(kind, role);

        _previousKind = kind;
        _previousRole = role;
        _previousIsComment = false;
        _lineHasToken = true;
        _lineLastKind = kind;
    }

    private void WriteComment(SyntaxTrivia comment)
    {
        var start = comment.Span.Start;
        var text = _source.AsSpan(start, comment.Span.Length);
        var isLineComment = comment.Kind is SyntaxTriviaKind.LineComment or SyntaxTriviaKind.DocumentationLineComment;
        var startsLine = _atLineStart;
        if (startsLine)
        {
            BeginLine(TokenKind.BadToken, TokenRole.None);
        }
        else if (isLineComment || IsBlank(start - 1))
        {
            // A trailing comment keeps exactly one space; an inline block comment keeps its separation.
            _output.Append(' ');
        }

        if (isLineComment)
        {
            _output.Append(text.TrimEnd(Blanks));
        }
        else
        {
            WriteBlockComment(text, start, startsLine);
        }

        _previousIsComment = true;
        _spaceAfterComment = IsBlank(comment.Span.End);
    }

    /// <summary>
    /// Writes a block comment, normalizing its inner line breaks and trailing blanks. When the comment starts a
    /// line, its inner lines move by the same amount as its first line so a boxed comment stays aligned.
    /// </summary>
    private void WriteBlockComment(ReadOnlySpan<char> comment, int start, bool startsLine)
    {
        var lineBreak = comment.IndexOfAny('\r', '\n');
        if (lineBreak < 0)
        {
            _output.Append(comment);
            return;
        }

        var shift = startsLine ? (_lineIndent * VelaFormatter.IndentSize) - VisualWidth(OriginalLinePrefix(start)) : 0;
        _output.Append(comment[..lineBreak].TrimEnd(Blanks));
        var rest = comment[lineBreak..];
        while (!rest.IsEmpty)
        {
            rest = rest[(rest.StartsWith("\r\n") ? 2 : 1)..];
            lineBreak = rest.IndexOfAny('\r', '\n');
            var line = (lineBreak < 0 ? rest : rest[..lineBreak]).TrimEnd(Blanks);
            rest = lineBreak < 0 ? ReadOnlySpan<char>.Empty : rest[lineBreak..];

            _output.Append(_newLine);
            if (line.IsEmpty)
            {
                continue;
            }

            if (shift == 0)
            {
                _output.Append(line);
                continue;
            }

            var content = line.TrimStart(Blanks);
            var width = VisualWidth(line[..(line.Length - content.Length)]);
            _output.Append(' ', Math.Max(0, width + shift));
            _output.Append(content);
        }
    }

    private void EndLine()
    {
        if (_atLineStart)
        {
            // A blank line; leading blank lines of the file are dropped.
            if (_hasOutput)
            {
                _pendingLineBreaks++;
            }

            return;
        }

        _atLineStart = true;
        _pendingLineBreaks = 1;
        _previousLineOpenedBrace = _lineHasToken && _lineLastKind == TokenKind.LeftBrace;
        _lineHasToken = false;
    }

    /// <summary>
    /// Starts an output line: writes the line break (plus at most one blank line, never right after '{' or right
    /// before '}') and the indentation. <paramref name="closer"/> is the closing bracket that starts the line, or
    /// <see cref="TokenKind.BadToken"/> when the line starts with anything else.
    /// </summary>
    private void BeginLine(TokenKind closer, TokenRole role)
    {
        var indent = closer == TokenKind.BadToken ? EnclosingIndent() : ClosingIndent(closer, role);
        if (_hasOutput)
        {
            _output.Append(_newLine);
            if (_pendingLineBreaks > 1 && !_previousLineOpenedBrace && closer != TokenKind.RightBrace)
            {
                _output.Append(_newLine);
            }
        }

        _output.Append(' ', indent * VelaFormatter.IndentSize);
        _lineIndent = indent;
        _atLineStart = false;
        _hasOutput = true;
    }

    private int EnclosingIndent() => _openerCount == 0 ? 0 : (_openers[_openerCount - 1] >> 1) + 1;

    /// <summary>A line that starts with a closer aligns with the line that opened the matching bracket.</summary>
    private int ClosingIndent(TokenKind closer, TokenRole role)
    {
        for (var index = _openerCount - 1; index >= 0; index--)
        {
            var isAngle = (_openers[index] & 1) != 0;
            if (isAngle == (closer == TokenKind.Greater && role == TokenRole.Generic))
            {
                return _openers[index] >> 1;
            }

            if (!isAngle)
            {
                break;
            }
        }

        return EnclosingIndent();
    }

    private void TrackBrackets(TokenKind kind, TokenRole role)
    {
        switch (kind)
        {
            case TokenKind.LeftBrace or TokenKind.LeftParen or TokenKind.LeftBracket:
                Push(_lineIndent << 1);
                break;
            case TokenKind.Less when role == TokenRole.Generic:
                Push((_lineIndent << 1) | 1);
                break;
            case TokenKind.Greater when role == TokenRole.Generic:
                if (_openerCount > 0 && (_openers[_openerCount - 1] & 1) != 0)
                {
                    _openerCount--;
                }

                break;
            case TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket:
                // Discard generic brackets left open inside this bracket pair, then close the pair itself.
                while (_openerCount > 0 && (_openers[_openerCount - 1] & 1) != 0)
                {
                    _openerCount--;
                }

                if (_openerCount > 0)
                {
                    _openerCount--;
                }

                break;
        }
    }

    private void Push(int entry)
    {
        if (_openerCount == _openers.Length)
        {
            Array.Resize(ref _openers, _openers.Length * 2);
        }

        _openers[_openerCount++] = entry;
    }

    private TokenRole Classify(SyntaxToken token)
    {
        switch (token.Kind)
        {
            case TokenKind.Minus:
                return IsMarked(token.Span.Start) ? TokenRole.Unary : TokenRole.Binary;
            case TokenKind.Less or TokenKind.Greater:
                return IsMarked(token.Span.Start) ? TokenRole.Binary : TokenRole.Generic;
            case TokenKind.Bang:
                return TokenRole.Unary;
            case TokenKind.Identifier:
                return string.Equals(token.Text, "step", StringComparison.Ordinal) && IsMarked(token.Span.Start)
                    ? TokenRole.ContextualKeyword
                    : TokenRole.None;
            case TokenKind.Plus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
                or TokenKind.EqualsEquals or TokenKind.BangEquals or TokenKind.LessOrEqual or TokenKind.GreaterOrEqual
                or TokenKind.AmpersandAmpersand or TokenKind.PipePipe
                or TokenKind.Equals or TokenKind.PlusEquals or TokenKind.MinusEquals or TokenKind.StarEquals
                or TokenKind.SlashEquals or TokenKind.PercentEquals or TokenKind.Arrow or TokenKind.FatArrow:
                return TokenRole.Binary;
            default:
                return TokenRole.None;
        }
    }

    /// <summary>Tokens arrive in source order, so the sorted markers are consumed with a forward-only cursor.</summary>
    private bool IsMarked(int position)
    {
        while (_markerIndex < _markers.Count && _markers[_markerIndex] < position)
        {
            _markerIndex++;
        }

        return _markerIndex < _markers.Count && _markers[_markerIndex] == position;
    }

    /// <summary>Decides whether one space separates two adjacent tokens on the same line.</summary>
    private static bool NeedsSpace(TokenKind previous, TokenRole previousRole, TokenKind current, TokenRole currentRole)
    {
        if (previous is TokenKind.LeftParen or TokenKind.LeftBracket or TokenKind.Dot or TokenKind.At
                or TokenKind.DotDot or TokenKind.DotDotEquals
                or TokenKind.InterpolatedStringStart or TokenKind.InterpolatedStringMiddle
            || previousRole == TokenRole.Unary
            || (previous == TokenKind.Less && previousRole == TokenRole.Generic))
        {
            return false;
        }

        switch (current)
        {
            case TokenKind.Comma or TokenKind.Semicolon or TokenKind.Colon or TokenKind.Dot or TokenKind.Question
                or TokenKind.RightParen or TokenKind.RightBracket or TokenKind.DotDot or TokenKind.DotDotEquals
                or TokenKind.InterpolatedStringMiddle or TokenKind.InterpolatedStringEnd:
                return false;
            case TokenKind.Less or TokenKind.Greater:
                return currentRole != TokenRole.Generic;
            case TokenKind.LeftParen:
                // Calls, declarations, lambdas ('fn('), patterns ('Some(x)'), and generic calls ('f<T>(x)').
                return !(IsPostfixTarget(previous, previousRole)
                    || previous == TokenKind.FnKeyword
                    || (previous == TokenKind.Greater && previousRole == TokenRole.Generic));
            case TokenKind.LeftBracket:
                return !(IsPostfixTarget(previous, previousRole)
                    || previous is TokenKind.StringLiteral or TokenKind.InterpolatedStringEnd);
            case TokenKind.RightBrace:
                return previous != TokenKind.LeftBrace;
            default:
                return true;
        }
    }

    private static bool IsPostfixTarget(TokenKind kind, TokenRole role) =>
        (kind == TokenKind.Identifier && role != TokenRole.ContextualKeyword)
        || kind is TokenKind.RightParen or TokenKind.RightBracket;

    private static bool IsCloser(TokenKind kind, TokenRole role) =>
        kind is TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket
        || (kind == TokenKind.Greater && role == TokenRole.Generic);

    private bool IsBlank(int position) =>
        (uint)position < (uint)_source.Length && _source[position] is ' ' or '\t';

    private ReadOnlySpan<char> OriginalLinePrefix(int position)
    {
        var lineStart = _source.AsSpan(0, position).LastIndexOfAny('\r', '\n') + 1;
        return _source.AsSpan(lineStart, position - lineStart);
    }

    private static int VisualWidth(ReadOnlySpan<char> whitespace)
    {
        var width = 0;
        foreach (var character in whitespace)
        {
            width = character == '\t' ? width + TabWidth - (width % TabWidth) : width + 1;
        }

        return width;
    }

    /// <summary>
    /// Picks the line ending used by most line breaks of the source (ties favor '\n'). Every line break the
    /// formatter writes uses it, so formatted output always detects the same ending again.
    /// </summary>
    private static string DetectNewLine(string source)
    {
        var text = source.AsSpan();
        var carriageReturns = text.Count('\r');
        if (carriageReturns == 0)
        {
            return "\n";
        }

        var pairs = text.Count("\r\n");
        var lineFeeds = text.Count('\n') - pairs;
        var lone = carriageReturns - pairs;
        if (pairs > lineFeeds && pairs >= lone)
        {
            return "\r\n";
        }

        return lone > lineFeeds && lone > pairs ? "\r" : "\n";
    }
}
