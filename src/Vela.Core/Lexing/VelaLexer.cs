using System.Buffers;
using System.Globalization;
using System.Text;
using Vela.Core.Diagnostics;
using Vela.Core.Source;

namespace Vela.Core.Lexing;

/// <summary>Converts Vela source into tokens and preserves comments as trivia.</summary>
/// <remarks>
/// The lexer allocates only what the syntax tree keeps: punctuation, keywords, and line breaks reuse
/// constant spellings, repeated identifiers share one interned string, literal values are cached for
/// the common cases, and string literals without escapes are sliced directly from the source.
/// </remarks>
public sealed class VelaLexer
{
    private const int SmallIntegerCacheSize = 256;

    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;
    private static readonly object[] SmallIntegers = CreateSmallIntegers();
    private static readonly SearchValues<char> StringTerminators = SearchValues.Create("\"\\\r\n");

    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics = new();
    private readonly List<SyntaxToken> _tokens;
    private readonly List<SyntaxTrivia> _trivia = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _nameLookup;
    private StringBuilder? _escapeBuilder;

    // One entry per interpolated string whose hole is being lexed: the brace depth inside that hole.
    private readonly Stack<int> _interpolationHoles = new();
    private readonly int _start;
    private readonly int _end;
    private int _position;

    public VelaLexer(SourceText source)
        : this(source, 0, source?.Length ?? 0)
    {
    }

    /// <summary>Lexes one segment of a larger buffer. Spans use the coordinates of that buffer.</summary>
    internal VelaLexer(SourceText source, int start, int length)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _start = _position = start;
        _end = start + length;
        _nameLookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();

        // Source averages well over four characters per token; sizing up front avoids repeated list growth.
        _tokens = new List<SyntaxToken>(Math.Max(16, length / 4));
    }

    public LexResult Lex()
    {
        var text = _source.Text;
        while (_position < _end)
        {
            var start = _position;
            var current = text[_position];

            if (current is ' ' or '\t')
            {
                _position++;
                continue;
            }

            if (IsLineBreakStart(current))
            {
                ScanNewLine(start);
                continue;
            }

            if (StartsComment())
            {
                SkipComment(start);
                continue;
            }

            if (char.IsLetter(current) || current == '_')
            {
                ScanIdentifierOrKeyword(start);
                continue;
            }

            if (char.IsAsciiDigit(current))
            {
                ScanNumber(start);
                continue;
            }

            if (current == '"')
            {
                ScanString(start);
                continue;
            }

            if (current == '$' && Peek(1) == '"')
            {
                _position += 2;
                ScanInterpolatedSegment(start, isFirst: true);
                continue;
            }

            if (_interpolationHoles.Count > 0 && current is '{' or '}' && TryTrackInterpolationBrace(start, current))
            {
                continue;
            }

            ScanPunctuation(start);
        }

        _tokens.Add(new SyntaxToken(TokenKind.EndOfFile, new TextSpan(_position, 0), string.Empty));
        return new LexResult(_tokens, _diagnostics.Items, _trivia);
    }

    private char Current => _source[_position];

    private char Peek(int offset) => _position + offset < _end ? _source[_position + offset] : '\0';

    private void ScanNewLine(int start)
    {
        string text;
        if (Current == '\r' && Peek(1) == '\n')
        {
            _position += 2;
            text = "\r\n";
        }
        else
        {
            text = Current == '\r' ? "\r" : "\n";
            _position++;
        }

        _tokens.Add(new SyntaxToken(TokenKind.NewLine, TextSpan.FromBounds(start, _position), text));
    }

    private void SkipComment(int start)
    {
        if (Current == '#')
        {
            _position++;
            SkipToLineEnd();
            _trivia.Add(new SyntaxTrivia(SyntaxTriviaKind.LineComment, TextSpan.FromBounds(start, _position), Slice(start)));
            return;
        }

        if (Current == '/' && Peek(1) == '/')
        {
            var isDocumentation = Peek(2) == '/';
            _position += 2;
            SkipToLineEnd();
            _trivia.Add(new SyntaxTrivia(
                isDocumentation ? SyntaxTriviaKind.DocumentationLineComment : SyntaxTriviaKind.LineComment,
                TextSpan.FromBounds(start, _position),
                Slice(start)));
            return;
        }

        var documentationBlock = Peek(2) == '*';
        _position += 2;
        var depth = 1;
        while (_position < _end && depth > 0)
        {
            if (Current == '/' && Peek(1) == '*')
            {
                depth++;
                _position += 2;
                continue;
            }

            if (Current == '*' && Peek(1) == '/')
            {
                depth--;
                _position += 2;
                continue;
            }

            _position++;
        }

        var span = TextSpan.FromBounds(start, _position);
        if (depth != 0)
        {
            _diagnostics.ReportError("L009", span, "Unterminated block comment.", "Close the comment with '*/'.");
        }

        _trivia.Add(new SyntaxTrivia(
            documentationBlock ? SyntaxTriviaKind.DocumentationBlockComment : SyntaxTriviaKind.BlockComment,
            span,
            Slice(start)));
    }

    private void SkipToLineEnd()
    {
        var remaining = _source.Text.AsSpan(_position, _end - _position);
        var lineBreak = remaining.IndexOfAny('\r', '\n');
        _position = lineBreak < 0 ? _end : _position + lineBreak;
    }

    private void ScanIdentifierOrKeyword(int start)
    {
        _position++;
        while (_position < _end && (char.IsLetterOrDigit(Current) || Current == '_'))
        {
            _position++;
        }

        var spelling = _source.Text.AsSpan(start, _position - start);
        var (kind, keywordText) = ClassifyWord(spelling);
        string text;
        if (kind != TokenKind.Identifier)
        {
            text = keywordText!;
        }
        else if (!_nameLookup.TryGetValue(spelling, out text!))
        {
            // Identifiers repeat heavily across a file; every occurrence shares the first allocation.
            text = spelling.ToString();
            _names.Add(text, text);
        }

        object? value = kind switch
        {
            TokenKind.TrueKeyword => BoxedTrue,
            TokenKind.FalseKeyword => BoxedFalse,
            _ => null
        };

        _tokens.Add(new SyntaxToken(kind, TextSpan.FromBounds(start, _position), text, value));
    }

    private static (TokenKind Kind, string? Text) ClassifyWord(ReadOnlySpan<char> word) => word switch
    {
        "let" => (TokenKind.LetKeyword, "let"),
        "var" => (TokenKind.VarKeyword, "var"),
        "const" => (TokenKind.ConstKeyword, "const"),
        "async" => (TokenKind.AsyncKeyword, "async"),
        "await" => (TokenKind.AwaitKeyword, "await"),
        "fn" => (TokenKind.FnKeyword, "fn"),
        "record" => (TokenKind.RecordKeyword, "record"),
        "enum" => (TokenKind.EnumKeyword, "enum"),
        "include" => (TokenKind.IncludeKeyword, "include"),
        "public" => (TokenKind.PublicKeyword, "public"),
        "ffi" => (TokenKind.FfiKeyword, "ffi"),
        "class" => (TokenKind.ClassKeyword, "class"),
        "struct" => (TokenKind.StructKeyword, "struct"),
        "interface" => (TokenKind.InterfaceKeyword, "interface"),
        "implements" => (TokenKind.ImplementsKeyword, "implements"),
        "as" => (TokenKind.AsKeyword, "as"),
        "return" => (TokenKind.ReturnKeyword, "return"),
        "assert" => (TokenKind.AssertKeyword, "assert"),
        "defer" => (TokenKind.DeferKeyword, "defer"),
        "try" => (TokenKind.TryKeyword, "try"),
        "catch" => (TokenKind.CatchKeyword, "catch"),
        "finally" => (TokenKind.FinallyKeyword, "finally"),
        "if" => (TokenKind.IfKeyword, "if"),
        "else" => (TokenKind.ElseKeyword, "else"),
        "for" => (TokenKind.ForKeyword, "for"),
        "in" => (TokenKind.InKeyword, "in"),
        "while" => (TokenKind.WhileKeyword, "while"),
        "break" => (TokenKind.BreakKeyword, "break"),
        "continue" => (TokenKind.ContinueKeyword, "continue"),
        "switch" => (TokenKind.SwitchKeyword, "switch"),
        "match" => (TokenKind.MatchKeyword, "match"),
        "case" => (TokenKind.CaseKeyword, "case"),
        "default" => (TokenKind.DefaultKeyword, "default"),
        "true" => (TokenKind.TrueKeyword, "true"),
        "false" => (TokenKind.FalseKeyword, "false"),
        "nil" => (TokenKind.NilKeyword, "nil"),
        "null" => (TokenKind.NilKeyword, "null"),
        _ => (TokenKind.Identifier, null)
    };

    /// <summary>
    /// Scans decimal, hexadecimal (<c>0x</c>) and binary (<c>0b</c>) integers, reals with an optional fraction
    /// and exponent, '_' digit separators, and the suffixes L and U (integers) or f, d and m (reals). The token
    /// text keeps the source spelling; the value is parsed from a separator-free copy on the stack.
    /// </summary>
    private void ScanNumber(int start)
    {
        if (Current == '0' && Peek(1) is 'x' or 'X' or 'b' or 'B')
        {
            ScanRadixInteger(start, isHex: Peek(1) is 'x' or 'X');
            return;
        }

        var validSeparators = ScanDigits(Radix.Decimal);
        var isReal = false;
        if (_position < _end && Current == '.' && char.IsAsciiDigit(Peek(1)))
        {
            isReal = true;
            _position++;
            validSeparators &= ScanDigits(Radix.Decimal);
        }

        if (_position < _end && Current is 'e' or 'E'
            && (char.IsAsciiDigit(Peek(1)) || (Peek(1) is '+' or '-' && char.IsAsciiDigit(Peek(2)))))
        {
            isReal = true;
            _position += Peek(1) is '+' or '-' ? 2 : 1;
            validSeparators &= ScanDigits(Radix.Decimal);
        }

        var digitsEnd = _position;
        var suffix = ScanSuffix();
        var span = TextSpan.FromBounds(start, _position);
        ReportInvalidSeparators(validSeparators, span);

        if (suffix is 'f' or 'F' or 'd' or 'D' or 'm' or 'M')
        {
            isReal = true;
        }
        else if (isReal && suffix != '\0')
        {
            ReportIntegerSuffixOnReal(suffix, span);
        }

        var digits = _source.Text.AsSpan(start, digitsEnd - start);
        if (isReal)
        {
            _tokens.Add(new SyntaxToken(TokenKind.FloatLiteral, span, Slice(start), ParseReal(digits, suffix, span)));
            return;
        }

        var valid = TryParseInteger(digits, NumberStyles.None, out var integerValue);
        AddInteger(start, span, valid, integerValue);
    }

    private void ReportIntegerSuffixOnReal(char suffix, TextSpan span) =>
        _diagnostics.ReportError("L010", span, $"The suffix '{suffix}' applies only to integer literals.", "Use f, d, or m for Float, Double, or Decimal literals.");

    private void ScanRadixInteger(int start, bool isHex)
    {
        _position += 2;
        var digitsStart = _position;
        var validSeparators = isHex
            ? ScanDigits(Radix.Hexadecimal)
            : ScanDigits(Radix.Binary);
        var digitsEnd = _position;
        _ = ScanSuffix(integerOnly: true);
        var span = TextSpan.FromBounds(start, _position);
        ReportInvalidSeparators(validSeparators && digitsEnd > digitsStart, span);

        var digits = _source.Text.AsSpan(digitsStart, digitsEnd - digitsStart);
        var style = isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.AllowBinarySpecifier;
        ulong integerValue = 0;
        var valid = digits.Length > 0 && TryParseInteger(digits, style, out integerValue);
        AddInteger(start, span, valid, integerValue);
    }

    private void AddInteger(int start, TextSpan span, bool valid, ulong value)
    {
        if (!valid || value > long.MaxValue)
        {
            _diagnostics.ReportError("L007", span, "Integer literal is outside the supported range.", "Integer literals must fit in a Long (at most 9223372036854775807).");
            value = 0;
        }

        _tokens.Add(new SyntaxToken(TokenKind.IntegerLiteral, span, Slice(start), BoxInteger((long)value)));
    }

    // Literals rarely contain '_': the separator-free copy lives in a separate frame so the common path
    // parses the source span directly without a zero-initialized stack buffer.
    private static bool TryParseInteger(ReadOnlySpan<char> digits, NumberStyles style, out ulong value) =>
        digits.Contains('_')
            ? TryParseIntegerWithSeparators(digits, style, out value)
            : ulong.TryParse(digits, style, CultureInfo.InvariantCulture, out value);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool TryParseIntegerWithSeparators(ReadOnlySpan<char> digits, NumberStyles style, out ulong value)
    {
        Span<char> buffer = stackalloc char[128];
        var cleaned = RemoveSeparators(digits, buffer);
        value = 0;
        return cleaned.Length > 0 && ulong.TryParse(cleaned, style, CultureInfo.InvariantCulture, out value);
    }

    private object ParseReal(ReadOnlySpan<char> digits, char suffix, TextSpan span)
    {
        var value = digits.Contains('_') ? ParseRealWithSeparators(digits, suffix) : ParseRealValue(digits, suffix);
        if (value is null)
        {
            _diagnostics.ReportError("L006", span, "Floating-point literal is outside the supported range.");
            return 0d;
        }

        return value;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static object? ParseRealWithSeparators(ReadOnlySpan<char> digits, char suffix)
    {
        Span<char> buffer = stackalloc char[128];
        var cleaned = RemoveSeparators(digits, buffer);
        return cleaned.IsEmpty ? null : ParseRealValue(cleaned, suffix);
    }

    private static object? ParseRealValue(ReadOnlySpan<char> digits, char suffix)
    {
        const NumberStyles Style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return suffix switch
        {
            'm' or 'M' => decimal.TryParse(digits, Style, CultureInfo.InvariantCulture, out var decimalValue) ? decimalValue : null,
            'f' or 'F' => float.TryParse(digits, Style, CultureInfo.InvariantCulture, out var floatValue) && float.IsFinite(floatValue) ? floatValue : null,
            // TryParse succeeds with infinity for values beyond double's range, so finiteness is checked explicitly.
            _ => double.TryParse(digits, Style, CultureInfo.InvariantCulture, out var doubleValue) && double.IsFinite(doubleValue) ? doubleValue : null
        };
    }

    /// <summary>Consumes digits of <paramref name="radix"/> and '_' separators; returns false for a misplaced '_'.</summary>
    private bool ScanDigits(Radix radix)
    {
        var valid = true;
        var previousWasDigit = _position > _start && IsDigit(_source[_position - 1], radix);
        while (_position < _end)
        {
            var character = Current;
            if (IsDigit(character, radix))
            {
                previousWasDigit = true;
            }
            else if (character == '_')
            {
                valid &= previousWasDigit && _position + 1 < _end && (IsDigit(Peek(1), radix) || Peek(1) == '_');
                previousWasDigit = false;
            }
            else
            {
                break;
            }

            _position++;
        }

        return valid && (_position == _start || _source[_position - 1] != '_');
    }

    /// <summary>Consumes a literal suffix only when it is not the start of a longer word.</summary>
    private char ScanSuffix(bool integerOnly = false)
    {
        if (_position >= _end)
        {
            return '\0';
        }

        var candidate = Current;
        var isSuffix = integerOnly
            ? candidate is 'L' or 'l' or 'U' or 'u'
            : candidate is 'L' or 'l' or 'U' or 'u' or 'f' or 'F' or 'd' or 'D' or 'm' or 'M';
        var next = Peek(1);
        if (!isSuffix || char.IsLetterOrDigit(next) || next == '_')
        {
            return '\0';
        }

        _position++;
        return candidate;
    }

    private void ReportInvalidSeparators(bool valid, TextSpan span)
    {
        if (!valid)
        {
            _diagnostics.ReportError("L010", span, "Malformed numeric literal.", "Separate digits with single '_' characters between digits, for example 1_000_000 or 0xFF_FF.");
        }
    }

    private static ReadOnlySpan<char> RemoveSeparators(ReadOnlySpan<char> spelling, Span<char> buffer)
    {
        if (!spelling.Contains('_'))
        {
            return spelling;
        }

        var length = 0;
        foreach (var character in spelling)
        {
            if (character != '_')
            {
                if (length == buffer.Length)
                {
                    // Longer than any representable literal: an empty span fails parsing and reports out of range.
                    return [];
                }

                buffer[length++] = character;
            }
        }

        return buffer[..length];
    }

    private void ScanString(int start)
    {
        _position++;
        var contentStart = _position;

        // Fast path: most literals have no escapes, so the value is one slice of the source.
        var terminator = _source.Text.AsSpan(contentStart, _end - contentStart).IndexOfAny(StringTerminators);
        if (terminator >= 0 && _source[contentStart + terminator] == '"')
        {
            var value = _source.Text.Substring(contentStart, terminator);
            _position = contentStart + terminator + 1;
            _tokens.Add(new SyntaxToken(TokenKind.StringLiteral, TextSpan.FromBounds(start, _position), Slice(start), value));
            return;
        }

        var builder = _escapeBuilder ??= new StringBuilder();
        builder.Clear();
        var terminated = false;

        while (_position < _end && !IsLineBreakStart(Current))
        {
            if (Current == '"')
            {
                _position++;
                terminated = true;
                break;
            }

            if (Current == '\\')
            {
                if (!TryAppendEscape(builder))
                {
                    break;
                }

                continue;
            }

            builder.Append(Current);
            _position++;
        }

        if (!terminated)
        {
            _diagnostics.ReportError(
                "L002",
                TextSpan.FromBounds(start, _position),
                "Unterminated string literal.",
                "Close the string with a double quote before the end of the line.");
        }

        _tokens.Add(new SyntaxToken(TokenKind.StringLiteral, TextSpan.FromBounds(start, _position), Slice(start), builder.ToString()));
    }

    /// <summary>
    /// Decodes the escape sequence starting at the current backslash into <paramref name="builder"/>. Returns
    /// false, without consuming the line break, when the backslash ends the line or the file.
    /// </summary>
    private bool TryAppendEscape(StringBuilder builder)
    {
        var escapeStart = _position;
        _position++;
        if (_position >= _end || IsLineBreakStart(Current))
        {
            return false;
        }

        var escaped = Current;
        builder.Append(escaped switch
        {
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            '\\' => '\\',
            '"' => '"',
            _ => ReportInvalidEscape(escapeStart, escaped)
        });
        _position++;
        return true;
    }

    /// <summary>
    /// Tracks braces inside an interpolation hole. Returns true when <paramref name="brace"/> closed the hole
    /// and the string text that follows it has been scanned.
    /// </summary>
    private bool TryTrackInterpolationBrace(int start, char brace)
    {
        var depth = _interpolationHoles.Pop();
        if (brace == '{')
        {
            _interpolationHoles.Push(depth + 1);
            return false;
        }

        if (depth > 0)
        {
            _interpolationHoles.Push(depth - 1);
            return false;
        }

        _position++;
        ScanInterpolatedSegment(start, isFirst: false);
        return true;
    }

    /// <summary>
    /// Scans literal text of an interpolated string up to the next hole or the closing quote. The first segment
    /// becomes <see cref="TokenKind.InterpolatedStringStart"/> (or a plain string literal when there is no hole),
    /// later ones <see cref="TokenKind.InterpolatedStringMiddle"/> or <see cref="TokenKind.InterpolatedStringEnd"/>.
    /// </summary>
    private void ScanInterpolatedSegment(int start, bool isFirst)
    {
        var builder = _escapeBuilder ??= new StringBuilder();
        builder.Clear();
        while (_position < _end && !IsLineBreakStart(Current))
        {
            var character = Current;
            if (character == '"')
            {
                _position++;
                AddInterpolatedToken(isFirst ? TokenKind.StringLiteral : TokenKind.InterpolatedStringEnd, start, builder.ToString());
                return;
            }

            if (character is '{' or '}' && Peek(1) == character)
            {
                builder.Append(character);
                _position += 2;
                continue;
            }

            if (character == '{')
            {
                _position++;
                _interpolationHoles.Push(0);
                AddInterpolatedToken(isFirst ? TokenKind.InterpolatedStringStart : TokenKind.InterpolatedStringMiddle, start, builder.ToString());
                return;
            }

            if (character == '}')
            {
                _diagnostics.ReportError("L011", new TextSpan(_position, 1), "A single '}' in an interpolated string must be doubled.", "Write '}}' for a literal closing brace.");
                builder.Append('}');
                _position++;
                continue;
            }

            if (character == '\\')
            {
                if (!TryAppendEscape(builder))
                {
                    break;
                }

                continue;
            }

            builder.Append(character);
            _position++;
        }

        _diagnostics.ReportError(
            "L002",
            TextSpan.FromBounds(start, _position),
            "Unterminated interpolated string literal.",
            "Close the string with a double quote before the end of the line.");
        AddInterpolatedToken(isFirst ? TokenKind.StringLiteral : TokenKind.InterpolatedStringEnd, start, builder.ToString());
    }

    private void AddInterpolatedToken(TokenKind kind, int start, string value) =>
        _tokens.Add(new SyntaxToken(kind, TextSpan.FromBounds(start, _position), Slice(start), value));

    private char ReportInvalidEscape(int start, char escaped)
    {
        _diagnostics.ReportError(
            "L008",
            new TextSpan(start, 2),
            $"Invalid escape sequence '\\{escaped}'.",
            "Use \\n, \\r, \\t, \\\\, or \\\".");
        return escaped;
    }

    private void ScanPunctuation(int start)
    {
        var (kind, text) = Current switch
        {
            '+' when Peek(1) == '=' => (TokenKind.PlusEquals, "+="),
            '+' => (TokenKind.Plus, "+"),
            '-' when Peek(1) == '>' => (TokenKind.Arrow, "->"),
            '-' when Peek(1) == '=' => (TokenKind.MinusEquals, "-="),
            '-' => (TokenKind.Minus, "-"),
            '*' when Peek(1) == '=' => (TokenKind.StarEquals, "*="),
            '*' => (TokenKind.Star, "*"),
            '/' when Peek(1) == '=' => (TokenKind.SlashEquals, "/="),
            '/' => (TokenKind.Slash, "/"),
            '%' when Peek(1) == '=' => (TokenKind.PercentEquals, "%="),
            '%' => (TokenKind.Percent, "%"),
            '=' when Peek(1) == '=' => (TokenKind.EqualsEquals, "=="),
            '=' when Peek(1) == '>' => (TokenKind.FatArrow, "=>"),
            '=' => (TokenKind.Equals, "="),
            '!' when Peek(1) == '=' => (TokenKind.BangEquals, "!="),
            '!' => (TokenKind.Bang, "!"),
            '&' when Peek(1) == '&' => (TokenKind.AmpersandAmpersand, "&&"),
            '&' when Peek(1) == '=' => (TokenKind.AmpersandEquals, "&="),
            '&' => (TokenKind.Ampersand, "&"),
            '|' when Peek(1) == '|' => (TokenKind.PipePipe, "||"),
            '|' when Peek(1) == '=' => (TokenKind.PipeEquals, "|="),
            '|' => (TokenKind.Pipe, "|"),
            '^' when Peek(1) == '=' => (TokenKind.CaretEquals, "^="),
            '^' => (TokenKind.Caret, "^"),
            '~' => (TokenKind.Tilde, "~"),
            '<' when Peek(1) == '<' && Peek(2) == '=' => (TokenKind.LessLessEquals, "<<="),
            '<' when Peek(1) == '<' => (TokenKind.LessLess, "<<"),
            '<' when Peek(1) == '=' => (TokenKind.LessOrEqual, "<="),
            '<' => (TokenKind.Less, "<"),
            '>' when Peek(1) == '>' && Peek(2) == '=' => (TokenKind.GreaterGreaterEquals, ">>="),
            '>' when Peek(1) == '>' => (TokenKind.GreaterGreater, ">>"),
            '>' when Peek(1) == '=' => (TokenKind.GreaterOrEqual, ">="),
            '>' => (TokenKind.Greater, ">"),
            ':' => (TokenKind.Colon, ":"),
            ',' => (TokenKind.Comma, ","),
            ';' => (TokenKind.Semicolon, ";"),
            '.' when Peek(1) == '.' && Peek(2) == '=' => (TokenKind.DotDotEquals, "..="),
            '.' when Peek(1) == '.' => (TokenKind.DotDot, ".."),
            '.' => (TokenKind.Dot, "."),
            '?' => (TokenKind.Question, "?"),
            '@' => (TokenKind.At, "@"),
            '(' => (TokenKind.LeftParen, "("),
            ')' => (TokenKind.RightParen, ")"),
            '[' => (TokenKind.LeftBracket, "["),
            ']' => (TokenKind.RightBracket, "]"),
            '{' => (TokenKind.LeftBrace, "{"),
            '}' => (TokenKind.RightBrace, "}"),
            _ => (TokenKind.BadToken, null)
        };

        if (kind == TokenKind.BadToken)
        {
            // Keep a surrogate pair together so the diagnostic shows the real character.
            _position += char.IsHighSurrogate(Current) && char.IsLowSurrogate(Peek(1)) ? 2 : 1;
            text = Slice(start);
            _diagnostics.ReportError("L001", TextSpan.FromBounds(start, _position), $"Unexpected character '{text}'.");
        }
        else
        {
            _position += text!.Length;
        }

        _tokens.Add(new SyntaxToken(kind, TextSpan.FromBounds(start, _position), text));
    }

    private string Slice(int start) => _source.Text.Substring(start, _position - start);

    private bool StartsComment() => Current == '#'
        || (Current == '/' && Peek(1) is '/' or '*');

    private static bool IsLineBreakStart(char character) => character is '\r' or '\n';

    private static bool IsDigit(char character, Radix radix) => radix switch
    {
        Radix.Hexadecimal => char.IsAsciiHexDigit(character),
        Radix.Binary => character is '0' or '1',
        _ => char.IsAsciiDigit(character)
    };

    private enum Radix
    {
        Decimal,
        Hexadecimal,
        Binary
    }

    private static object BoxInteger(long value) => value is >= 0 and < SmallIntegerCacheSize
        ? SmallIntegers[value]
        : value;

    private static object[] CreateSmallIntegers()
    {
        var values = new object[SmallIntegerCacheSize];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = (long)index;
        }

        return values;
    }
}
