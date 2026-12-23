using System.Runtime.InteropServices;
using System.Text;
using Vela.Core.Lexing;

namespace Vela.Core.Formatting;

/// <summary>
/// Re-emits a lexed Vela file in one pass over its tokens and comments: indentation is recomputed from bracket
/// nesting, spacing between the items of a line is normalized, line breaks stay where the author put them, and
/// lines longer than <see cref="VelaFormatter.MaxLineWidth"/> are wrapped at a bracketed list when they have one.
/// </summary>
/// <remarks>
/// <para>
/// Output goes to a single <see cref="StringBuilder"/> sized from the source. Token and comment text is appended
/// straight from the lexer's strings or from spans of the source, so the pass allocates nothing per token.
/// </para>
/// <para>
/// Every output line remembers where it starts and the writer state just before it. When a finished line is too
/// long and contains a '(' or '[' list that opens and closes on it, the writer records line breaks after the
/// opener, after each top-level ',', and before the closer, truncates the output back to the start of the line,
/// and writes the line again. The new lines are checked the same way, so nested lists wrap recursively; lines
/// before the rewound one are never touched, and short lines cost one length comparison.
/// </para>
/// </remarks>
internal sealed class FormattingWriter
{
    private const int TabWidth = 4;
    private const string Blanks = " \t";

    private readonly string _source;
    private readonly List<int> _markers;
    private readonly IReadOnlyList<SyntaxTrivia> _trivia;
    private readonly string _newLine;
    private readonly StringBuilder _output;

    // One entry per open bracket: (indent of the line that opened it << 1) | 1 for a generic '<'. Generic
    // brackets are tracked so multi-line type argument lists indent, but they never outlive a real closer.
    private int[] _openers = new int[32];
    private int _openerCount;
    private int _markerIndex;
    private int _interpolationDepth;

    // The next token and comment to write.
    private int _tokenIndex;
    private int _triviaIndex;
    private int _followingIndex = -1;

    private bool _hasOutput;
    private bool _atLineStart = true;
    private int _pendingLineBreaks;
    private int _lineIndent;

    // The first token of the current statement, whose line decides the indentation of the block that it opens.
    private bool _startsStatement = true;
    private int _statementIndent;
    private int _statementDepth;
    private bool _statementOpensBlock;

    // The previous item on the current line, which decides the spacing before the next one.
    private TokenKind _previousKind;
    private TokenRole _previousRole;
    private bool _previousIsComment;
    private bool _spaceAfterComment;

    // The last token (not comment) on the current line, remembered when the line ends.
    private bool _lineHasToken;
    private TokenKind _lineLastKind;
    private TokenRole _lineLastRole;
    private bool _previousLineOpenedBracket;

    // Where the current output line starts and the state just before it, so a too-long line can be rewritten.
    private LineStart _line;
    private int[] _lineOpeners = new int[32];
    private bool _lineSpansLines;

    // Token indices before which a wrapping line break goes, sorted; created by the first line that wraps.
    private List<int>? _breaks;
    private int _breakCursor;
    private int _nextBreak = -1;
    private Group[]? _groups;

    private FormattingWriter(string source, List<int> markers, IReadOnlyList<SyntaxTrivia> trivia)
    {
        _source = source;
        _markers = markers;
        _trivia = trivia;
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

    private enum GroupKind : byte
    {
        Parenthesis,
        Bracket,
        Brace,
        Generic,
        Interpolation
    }

    /// <summary>Formats the tokens and comments of <paramref name="lex"/>, which was produced from <paramref name="source"/>.</summary>
    /// <param name="markers">
    /// Sorted positions from <see cref="OperatorMarkerCollector"/>: operators whose role depends on the grammar,
    /// and the '(' of lists that must stay on one line.
    /// </param>
    public static string Write(string source, LexResult lex, List<int> markers) =>
        new FormattingWriter(source, markers, lex.Trivia).Run(lex.Tokens);

    private string Run(IReadOnlyList<SyntaxToken> tokenList)
    {
        ReadOnlySpan<SyntaxToken> tokens = tokenList is List<SyntaxToken> list
            ? CollectionsMarshal.AsSpan(list)
            : tokenList.ToArray();
        var trivia = _trivia;

        while (_tokenIndex < tokens.Length)
        {
            var token = tokens[_tokenIndex];

            // A wrapping break before a closer comes after the comments that precede it, so they stay with the
            // last element; any other break comes first, so the comments move down with their element.
            var closesList = token.Kind is TokenKind.RightParen or TokenKind.RightBracket;
            if (_tokenIndex == _nextBreak && !closesList && BreakLine(tokens))
            {
                continue;
            }

            while (_triviaIndex < trivia.Count && trivia[_triviaIndex].Span.Start < token.Span.Start)
            {
                WriteComment(trivia[_triviaIndex], token, _atLineStart ? FollowingToken(tokens) : null);
                _triviaIndex++;
            }

            if (_tokenIndex == _nextBreak && closesList && BreakLine(tokens))
            {
                continue;
            }

            switch (token.Kind)
            {
                case TokenKind.NewLine:
                    if (EndLine(tokens))
                    {
                        continue;
                    }

                    break;
                case TokenKind.EndOfFile:
                    if (WrapIfTooLong(tokens))
                    {
                        continue;
                    }

                    break;
                default:
                    WriteToken(token);
                    break;
            }

            _tokenIndex++;
        }

        while (_triviaIndex < trivia.Count)
        {
            WriteComment(trivia[_triviaIndex++], next: null, following: null);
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
            BeginLine(IsCloser(kind, role) ? kind : TokenKind.BadToken, role, ContinuesLine(kind, role));
        }
        else if (_previousIsComment ? _spaceAfterComment : NeedsSpace(_previousKind, _previousRole, kind, role))
        {
            _output.Append(' ');
        }

        _output.Append(token.Text);
        TrackStatement(token);
        TrackBrackets(kind, role);

        _previousKind = kind;
        _previousRole = role;
        _previousIsComment = false;
        _lineHasToken = true;
        _lineLastKind = kind;
        _lineLastRole = role;
    }

    /// <summary>
    /// Whether a token that starts a line continues what the previous line left unfinished: an operator, a member or a
    /// type goes one level deeper. The '{' of a block written on its own line does not.
    /// </summary>
    private bool ContinuesLine(TokenKind kind, TokenRole role)
    {
        if (!_hasOutput || kind is TokenKind.LeftBrace)
        {
            return false;
        }

        var continues = role is TokenRole.Binary or TokenRole.ContextualKeyword
            || kind is TokenKind.Dot or TokenKind.DotDot or TokenKind.DotDotEquals or TokenKind.Colon or TokenKind.Question
                or TokenKind.ImplementsKeyword or TokenKind.AsKeyword or TokenKind.InKeyword;
        return continues
            || _lineLastRole is TokenRole.Binary or TokenRole.Unary or TokenRole.ContextualKeyword
            || _lineLastKind is TokenKind.Dot or TokenKind.DotDot or TokenKind.DotDotEquals or TokenKind.Colon
                or TokenKind.LetKeyword or TokenKind.VarKeyword or TokenKind.ConstKeyword or TokenKind.FnKeyword
                or TokenKind.AwaitKeyword or TokenKind.ReturnKeyword or TokenKind.AssertKeyword or TokenKind.DeferKeyword
                or TokenKind.IfKeyword or TokenKind.WhileKeyword or TokenKind.ForKeyword or TokenKind.InKeyword
                or TokenKind.SwitchKeyword or TokenKind.MatchKeyword or TokenKind.CaseKeyword or TokenKind.CatchKeyword
                or TokenKind.IncludeKeyword or TokenKind.AsKeyword or TokenKind.ImplementsKeyword;
    }

    /// <summary>Remembers the line where a statement starts and whether its first word opens a block.</summary>
    private void TrackStatement(SyntaxToken token)
    {
        var kind = token.Kind;
        if (_startsStatement)
        {
            _statementIndent = _lineIndent;
            _statementDepth = _openerCount;
            _statementOpensBlock = kind is TokenKind.IfKeyword or TokenKind.ElseKeyword or TokenKind.WhileKeyword
                or TokenKind.ForKeyword or TokenKind.SwitchKeyword or TokenKind.MatchKeyword or TokenKind.CaseKeyword
                or TokenKind.CatchKeyword or TokenKind.FnKeyword or TokenKind.AsyncKeyword or TokenKind.FfiKeyword
                or TokenKind.PublicKeyword or TokenKind.ClassKeyword or TokenKind.StructKeyword
                or TokenKind.InterfaceKeyword or TokenKind.RecordKeyword or TokenKind.EnumKeyword
                || (kind == TokenKind.Identifier && token.Text is "private" or "internal");
        }

        _startsStatement = kind is TokenKind.Semicolon or TokenKind.LeftBrace or TokenKind.RightBrace;
    }

    /// <summary>The next token that is not a line break. Consecutive comments share the search.</summary>
    private SyntaxToken FollowingToken(ReadOnlySpan<SyntaxToken> tokens)
    {
        if (_followingIndex < _tokenIndex)
        {
            _followingIndex = _tokenIndex;
            while (tokens[_followingIndex].Kind == TokenKind.NewLine)
            {
                _followingIndex++;
            }
        }

        return tokens[_followingIndex];
    }

    /// <summary>
    /// Writes a comment. <paramref name="next"/> is the token after it, which can be a line break, and
    /// <paramref name="following"/> the first token that is not one.
    /// </summary>
    private void WriteComment(SyntaxTrivia comment, SyntaxToken? next, SyntaxToken? following)
    {
        var start = comment.Span.Start;
        var text = _source.AsSpan(start, comment.Span.Length);
        var isLineComment = comment.Kind is SyntaxTriviaKind.LineComment or SyntaxTriviaKind.DocumentationLineComment;
        var startsLine = _atLineStart;
        if (startsLine)
        {
            // A line such as '/* end */ }' is indented by its first token: the closer, not the comment.
            var closer = TokenKind.BadToken;
            var role = TokenRole.None;
            if (!isLineComment && next is not null)
            {
                var nextRole = Classify(next);
                if (IsCloser(next.Kind, nextRole))
                {
                    closer = next.Kind;
                    role = nextRole;
                }
            }

            BeginLine(closer, role, following is not null && ContinuesLine(following.Kind, Classify(following)));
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

        _lineSpansLines = true;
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

    /// <summary>
    /// Ends the current line at a source line break. Returns true when the line was too long and has been rewound
    /// for wrapping; the caller then continues from <see cref="_tokenIndex"/>.
    /// </summary>
    private bool EndLine(ReadOnlySpan<SyntaxToken> tokens)
    {
        if (_atLineStart)
        {
            // A blank line; leading blank lines of the file are dropped.
            if (_hasOutput)
            {
                _pendingLineBreaks++;
            }

            return false;
        }

        if (WrapIfTooLong(tokens))
        {
            return true;
        }

        _atLineStart = true;
        _pendingLineBreaks = 1;
        _previousLineOpenedBracket = _lineHasToken
            && _lineLastKind is TokenKind.LeftBrace or TokenKind.LeftParen or TokenKind.LeftBracket;
        _lineHasToken = false;
        if (_breaks is not null && _breakCursor == _breaks.Count)
        {
            // Every wrapping break has been written; later lines start from an empty list.
            _breaks.Clear();
            _breakCursor = 0;
        }

        return false;
    }

    /// <summary>Consumes the wrapping break at the current token and ends the line there.</summary>
    private bool BreakLine(ReadOnlySpan<SyntaxToken> tokens)
    {
        AdvanceBreak(_breakCursor + 1);
        return !_atLineStart && EndLine(tokens);
    }

    private void AdvanceBreak(int cursor)
    {
        _breakCursor = cursor;
        _nextBreak = _breaks is not null && cursor < _breaks.Count ? _breaks[cursor] : -1;
    }

    /// <summary>
    /// Starts an output line: writes the line break (plus at most one blank line, never right after an opening
    /// bracket or right before a closing one) and the indentation. <paramref name="closer"/> is the closing bracket
    /// that starts the line, or <see cref="TokenKind.BadToken"/> when the line starts with anything else.
    /// </summary>
    private void BeginLine(TokenKind closer, TokenRole role, bool continues)
    {
        SaveLineStart();

        var indent = closer != TokenKind.BadToken ? ClosingIndent(closer, role)
            : continues ? EnclosingIndent() + 1
            : EnclosingIndent();
        if (_hasOutput)
        {
            _output.Append(_newLine);
            if (_pendingLineBreaks > 1
                && !_previousLineOpenedBracket
                && closer is not (TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket))
            {
                _output.Append(_newLine);
            }
        }

        _line.TextStart = _output.Length;
        _output.Append(' ', indent * VelaFormatter.IndentSize);
        _lineIndent = indent;
        _atLineStart = false;
        _hasOutput = true;
    }

    private void SaveLineStart()
    {
        _line.OutputStart = _output.Length;
        _line.TokenIndex = _tokenIndex;
        _line.TriviaIndex = _triviaIndex;
        _line.MarkerIndex = _markerIndex;
        _line.BreakCursor = _breakCursor;
        _line.InterpolationDepth = _interpolationDepth;
        _line.PendingLineBreaks = _pendingLineBreaks;
        _line.HadOutput = _hasOutput;
        _line.PreviousLineOpenedBracket = _previousLineOpenedBracket;
        _line.OpenerCount = _openerCount;
        _line.StartsStatement = _startsStatement;
        _line.StatementIndent = _statementIndent;
        _line.StatementDepth = _statementDepth;
        _line.StatementOpensBlock = _statementOpensBlock;
        _line.LastKind = _lineLastKind;
        _line.LastRole = _lineLastRole;
        if (_lineOpeners.Length < _openerCount)
        {
            _lineOpeners = new int[_openers.Length];
        }

        _openers.AsSpan(0, _openerCount).CopyTo(_lineOpeners);
        _lineSpansLines = false;
    }

    private void RestoreLineStart()
    {
        _output.Length = _line.OutputStart;
        _tokenIndex = _line.TokenIndex;
        _followingIndex = -1;
        _triviaIndex = _line.TriviaIndex;
        _markerIndex = _line.MarkerIndex;
        AdvanceBreak(_line.BreakCursor);
        _interpolationDepth = _line.InterpolationDepth;
        _pendingLineBreaks = _line.PendingLineBreaks;
        _hasOutput = _line.HadOutput;
        _previousLineOpenedBracket = _line.PreviousLineOpenedBracket;
        _openerCount = _line.OpenerCount;
        _startsStatement = _line.StartsStatement;
        _statementIndent = _line.StatementIndent;
        _statementDepth = _line.StatementDepth;
        _statementOpensBlock = _line.StatementOpensBlock;
        _lineLastKind = _line.LastKind;
        _lineLastRole = _line.LastRole;
        _lineOpeners.AsSpan(0, _openerCount).CopyTo(_openers);
        _atLineStart = true;
        _lineHasToken = false;
    }

    /// <summary>
    /// When the current line is longer than <see cref="VelaFormatter.MaxLineWidth"/> and has a list to wrap, records
    /// the wrapping breaks, rewinds to the start of the line, and returns true.
    /// </summary>
    private bool WrapIfTooLong(ReadOnlySpan<SyntaxToken> tokens)
    {
        if (_atLineStart || _lineSpansLines || _output.Length - _line.TextStart <= VelaFormatter.MaxLineWidth)
        {
            return false;
        }

        if (!AddWrapBreaks(tokens[_line.TokenIndex.._tokenIndex], _line.TokenIndex))
        {
            return false;
        }

        RestoreLineStart();
        return true;
    }

    /// <summary>
    /// Finds the list to wrap on a line: the outermost '(' or '[' group, first from the left, that opens and closes
    /// on the line and has a top-level ','. Groups inside braces, generic brackets, or interpolated strings, and
    /// lists marked as unbreakable, never qualify. Records a break after its opener, after each top-level ',', and
    /// before its closer; <paramref name="offset"/> is the index of the line's first token.
    /// </summary>
    private bool AddWrapBreaks(ReadOnlySpan<SyntaxToken> line, int offset)
    {
        var groups = _groups ??= new Group[16];
        var count = 0;

        // An interpolated string that started on an earlier line is still open: everything up to its end is text.
        var openInterpolations = _line.InterpolationDepth;
        var open = -1;
        var close = -1;
        var bestDepth = int.MaxValue;
        for (var index = 0; index < line.Length; index++)
        {
            var token = line[index];
            var kind = token.Kind;
            switch (kind)
            {
                case TokenKind.LeftParen or TokenKind.LeftBracket or TokenKind.LeftBrace or TokenKind.InterpolatedStringStart:
                case TokenKind.Less when IsGeneric(token):
                    var groupKind = kind switch
                    {
                        TokenKind.LeftParen => GroupKind.Parenthesis,
                        TokenKind.LeftBracket => GroupKind.Bracket,
                        TokenKind.LeftBrace => GroupKind.Brace,
                        TokenKind.InterpolatedStringStart => GroupKind.Interpolation,
                        _ => GroupKind.Generic
                    };
                    var blocked = groupKind is GroupKind.Brace or GroupKind.Generic or GroupKind.Interpolation
                        || openInterpolations > 0
                        || (count > 0 && groups[count - 1].Blocked)
                        || (kind == TokenKind.LeftParen && _markers.BinarySearch(token.Span.Start) >= 0);
                    if (count == groups.Length)
                    {
                        Array.Resize(ref groups, count * 2);
                        _groups = groups;
                    }

                    groups[count++] = new Group(index, groupKind, blocked);
                    break;
                case TokenKind.Greater when IsGeneric(token):
                    if (count > 0 && groups[count - 1].Kind == GroupKind.Generic)
                    {
                        count--;
                    }

                    break;
                case TokenKind.Comma:
                    if (count > 0)
                    {
                        groups[count - 1].HasComma = true;
                    }

                    break;
                case TokenKind.RightParen or TokenKind.RightBracket or TokenKind.RightBrace or TokenKind.InterpolatedStringEnd:
                    while (count > 0 && groups[count - 1].Kind == GroupKind.Generic)
                    {
                        count--;
                    }

                    if (count == 0)
                    {
                        // Closes a bracket opened on an earlier line.
                        if (kind == TokenKind.InterpolatedStringEnd && openInterpolations > 0)
                        {
                            openInterpolations--;
                        }

                        break;
                    }

                    var group = groups[--count];
                    if (!group.Blocked && group.HasComma && count < bestDepth
                        && group.Kind == (kind == TokenKind.RightParen ? GroupKind.Parenthesis : GroupKind.Bracket))
                    {
                        open = group.Open;
                        close = index;
                        bestDepth = count;
                    }

                    break;
            }
        }

        if (open < 0)
        {
            return false;
        }

        var breaks = _breaks ??= [];
        var at = _line.BreakCursor;
        breaks.Insert(at++, offset + open + 1);
        var depth = 0;
        for (var index = open + 1; index < close; index++)
        {
            var token = line[index];
            switch (token.Kind)
            {
                case TokenKind.LeftParen or TokenKind.LeftBracket or TokenKind.LeftBrace or TokenKind.InterpolatedStringStart:
                case TokenKind.Less when IsGeneric(token):
                    depth++;
                    break;
                case TokenKind.RightParen or TokenKind.RightBracket or TokenKind.RightBrace or TokenKind.InterpolatedStringEnd:
                case TokenKind.Greater when IsGeneric(token):
                    depth--;
                    break;
                case TokenKind.Comma when depth == 0 && index + 1 < close:
                    breaks.Insert(at++, offset + index + 1);
                    break;
            }
        }

        breaks.Insert(at, offset + close);
        return true;
    }

    /// <summary>Whether a '&lt;' or '&gt;' is a generic bracket; used off the hot path, so it searches the markers.</summary>
    private bool IsGeneric(SyntaxToken token) => _markers.BinarySearch(token.Span.Start) < 0;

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
            case TokenKind.LeftBrace when _statementOpensBlock && _openerCount == _statementDepth:
                // The block of 'if a' and '&& b {' on two lines aligns with the 'if'.
                Push(_statementIndent << 1);
                break;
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
            case TokenKind.InterpolatedStringStart:
                _interpolationDepth++;
                break;
            case TokenKind.InterpolatedStringEnd:
                _interpolationDepth--;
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
            case TokenKind.Less or TokenKind.Greater or TokenKind.GreaterGreater:
                return IsMarked(token.Span.Start) ? TokenRole.Binary : TokenRole.Generic;
            case TokenKind.Bang or TokenKind.Tilde:
                return TokenRole.Unary;
            case TokenKind.Identifier:
                return string.Equals(token.Text, "step", StringComparison.Ordinal) && IsMarked(token.Span.Start)
                    ? TokenRole.ContextualKeyword
                    : TokenRole.None;
            case TokenKind.Plus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
                or TokenKind.EqualsEquals or TokenKind.BangEquals or TokenKind.LessOrEqual or TokenKind.GreaterOrEqual
                or TokenKind.AmpersandAmpersand or TokenKind.PipePipe
                or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret
                or TokenKind.LessLess
                or TokenKind.Equals or TokenKind.PlusEquals or TokenKind.MinusEquals or TokenKind.StarEquals
                or TokenKind.SlashEquals or TokenKind.PercentEquals
                or TokenKind.AmpersandEquals or TokenKind.PipeEquals or TokenKind.CaretEquals
                or TokenKind.LessLessEquals or TokenKind.GreaterGreaterEquals or TokenKind.Arrow or TokenKind.FatArrow:
                return TokenRole.Binary;
            default:
                return TokenRole.None;
        }
    }

    /// <summary>
    /// Tokens arrive in source order, so the sorted markers are consumed with a forward-only cursor. Asking again
    /// for the same position gives the same answer, which is what a rewound line relies on.
    /// </summary>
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

    /// <summary>The start of the current output line and the writer state just before it was begun.</summary>
    private struct LineStart
    {
        public int OutputStart;
        public int TextStart;
        public int TokenIndex;
        public int TriviaIndex;
        public int MarkerIndex;
        public int BreakCursor;
        public int InterpolationDepth;
        public int PendingLineBreaks;
        public int OpenerCount;
        public bool HadOutput;
        public bool PreviousLineOpenedBracket;
        public bool StartsStatement;
        public bool StatementOpensBlock;
        public int StatementIndent;
        public int StatementDepth;
        public TokenKind LastKind;
        public TokenRole LastRole;
    }

    /// <summary>A bracket opened on the line being wrapped.</summary>
    private struct Group(int open, GroupKind kind, bool blocked)
    {
        public readonly int Open = open;
        public readonly GroupKind Kind = kind;

        /// <summary>Neither this group nor any group inside it may be wrapped.</summary>
        public readonly bool Blocked = blocked;

        public bool HasComma;
    }
}
