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
    private int _position;

    public VelaLexer(SourceText source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _nameLookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();

        // Source averages well over four characters per token; sizing up front avoids repeated list growth.
        _tokens = new List<SyntaxToken>(Math.Max(16, source.Length / 4));
    }

    public LexResult Lex()
    {
        var text = _source.Text;
        while (_position < text.Length)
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

            ScanPunctuation(start);
        }

        _tokens.Add(new SyntaxToken(TokenKind.EndOfFile, new TextSpan(_position, 0), string.Empty));
        return new LexResult(_tokens, _diagnostics.Items, _trivia);
    }

    private char Current => _source[_position];

    private char Peek(int offset) => _position + offset < _source.Length ? _source[_position + offset] : '\0';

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
        while (_position < _source.Length && depth > 0)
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
        var remaining = _source.Text.AsSpan(_position);
        var lineBreak = remaining.IndexOfAny('\r', '\n');
        _position = lineBreak < 0 ? _source.Length : _position + lineBreak;
    }

    private void ScanIdentifierOrKeyword(int start)
    {
        _position++;
        while (_position < _source.Length && (char.IsLetterOrDigit(Current) || Current == '_'))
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

    private void ScanNumber(int start)
    {
        while (_position < _source.Length && char.IsAsciiDigit(Current))
        {
            _position++;
        }

        var isFloat = _position < _source.Length && Current == '.' && char.IsAsciiDigit(Peek(1));
        if (isFloat)
        {
            _position++;
            while (_position < _source.Length && char.IsAsciiDigit(Current))
            {
                _position++;
            }
        }

        var spelling = _source.Text.AsSpan(start, _position - start);
        var span = TextSpan.FromBounds(start, _position);
        if (isFloat)
        {
            if (!double.TryParse(spelling, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var floatingValue))
            {
                _diagnostics.ReportError("L006", span, "Floating-point literal is outside the supported range.");
            }

            _tokens.Add(new SyntaxToken(TokenKind.FloatLiteral, span, spelling.ToString(), floatingValue));
            return;
        }

        if (!long.TryParse(spelling, NumberStyles.None, CultureInfo.InvariantCulture, out var integerValue))
        {
            _diagnostics.ReportError("L007", span, "Integer literal is outside the supported range.");
        }

        _tokens.Add(new SyntaxToken(TokenKind.IntegerLiteral, span, spelling.ToString(), BoxInteger(integerValue)));
    }

    private void ScanString(int start)
    {
        _position++;
        var contentStart = _position;

        // Fast path: most literals have no escapes, so the value is one slice of the source.
        var terminator = _source.Text.AsSpan(contentStart).IndexOfAny(StringTerminators);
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

        while (_position < _source.Length && !IsLineBreakStart(Current))
        {
            if (Current == '"')
            {
                _position++;
                terminated = true;
                break;
            }

            if (Current == '\\')
            {
                var escapeStart = _position;
                _position++;
                if (_position >= _source.Length || IsLineBreakStart(Current))
                {
                    break;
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
            '=' => (TokenKind.Equals, "="),
            '!' when Peek(1) == '=' => (TokenKind.BangEquals, "!="),
            '!' => (TokenKind.Bang, "!"),
            '&' when Peek(1) == '&' => (TokenKind.AmpersandAmpersand, "&&"),
            '|' when Peek(1) == '|' => (TokenKind.PipePipe, "||"),
            '<' when Peek(1) == '=' => (TokenKind.LessOrEqual, "<="),
            '<' => (TokenKind.Less, "<"),
            '>' when Peek(1) == '=' => (TokenKind.GreaterOrEqual, ">="),
            '>' => (TokenKind.Greater, ">"),
            ':' => (TokenKind.Colon, ":"),
            ',' => (TokenKind.Comma, ","),
            ';' => (TokenKind.Semicolon, ";"),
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
            var help = text switch
            {
                "&" => "Vela has no bitwise operators; use '&&' for a logical and.",
                "|" => "Vela has no bitwise operators; use '||' for a logical or.",
                _ => null
            };
            _diagnostics.ReportError("L001", TextSpan.FromBounds(start, _position), $"Unexpected character '{text}'.", help);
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
