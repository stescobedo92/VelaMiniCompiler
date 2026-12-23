using Vela.Core.Lexing;

namespace Vela.Core.Tests.Grammar;

/// <summary>
/// Tells whether the tokens of a file fit the grammar. It knows nothing about the parser of the compiler: it tries every
/// option and keeps every position where a production can end, so the order of the options does not matter.
/// </summary>
internal sealed class Recognizer(Productions grammar)
{
    private readonly Dictionary<(string Name, int Position), int[]> _ends = [];
    private readonly List<Lexeme> _tokens = [];
    private bool _wholeOperators;

    /// <summary>The furthest token that fitted, to say where a file leaves the grammar.</summary>
    public int Furthest { get; private set; }

    public bool Accepts(IReadOnlyList<SyntaxToken> tokens)
    {
        _ends.Clear();
        _tokens.Clear();
        Furthest = 0;
        var startsLine = false;
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.NewLine)
            {
                startsLine = true;
                continue;
            }

            // A '>' that closes a list of types may be the first character of a longer token.
            if (token.Kind is TokenKind.GreaterGreater or TokenKind.GreaterOrEqual or TokenKind.GreaterGreaterEquals)
            {
                for (var index = 0; index < token.Text.Length; index++)
                {
                    _tokens.Add(new Lexeme(token.Kind, token.Text[index].ToString(), startsLine && index == 0, index == 0 ? token.Text : null));
                }
            }
            else
            {
                _tokens.Add(new Lexeme(token.Kind, token.Text, startsLine, token.Text));
            }

            startsLine = false;
        }

        return Ends("unit", 0).Contains(_tokens.Count - 1);
    }

    private int[] Ends(string name, int position)
    {
        if (_ends.TryGetValue((name, position), out var known))
        {
            return known;
        }

        var outer = _wholeOperators;
        _wholeOperators = name is "operator" or "assign";
        var ends = Ends(grammar.Rules[name], position).Distinct().ToArray();
        _wholeOperators = outer;
        _ends[(name, position)] = ends;
        return ends;
    }

    private IReadOnlyList<int> Ends(Part part, int position)
    {
        switch (part)
        {
            case Word word:
                return MatchWord(word.Text, position);
            case TokenClass token:
                return MatchClass(token.Name, position);
            case Reference reference:
                return Ends(reference.Name, position);
            case NotNext notNext:
                return Ends(notNext.Inner, position).Count == 0 ? [position] : [];
            case Optional optional:
                return Merge([position], Ends(optional.Inner, position));
            case Choice choice:
                return choice.Options.Aggregate((IReadOnlyList<int>)[], (all, option) => Merge(all, Ends(option, position)));
            case Sequence sequence:
                IReadOnlyList<int> current = [position];
                foreach (var next in sequence.Parts)
                {
                    current = current.Count == 1
                        ? Ends(next, current[0])
                        : current.Aggregate((IReadOnlyList<int>)[], (all, start) => Merge(all, Ends(next, start)));
                    if (current.Count == 0)
                    {
                        break;
                    }
                }

                return current;
            case Repeat repeat:
                var reached = new List<int> { position };
                for (var index = 0; index < reached.Count; index++)
                {
                    foreach (var end in Ends(repeat.Inner, reached[index]))
                    {
                        if (!reached.Contains(end))
                        {
                            reached.Add(end);
                        }
                    }
                }

                return reached;
            default:
                throw new InvalidOperationException(part.ToString());
        }
    }

    private static IReadOnlyList<int> Merge(IReadOnlyList<int> first, IReadOnlyList<int> second) =>
        first.Count == 0 ? second : second.Count == 0 ? first : [.. first.Union(second)];

    private int[] MatchWord(string text, int position)
    {
        var token = _tokens[position];
        if (token.Kind is TokenKind.EndOfFile or TokenKind.StringLiteral)
        {
            return [];
        }

        if (_wholeOperators)
        {
            return token.Whole == text ? Accept(position + (text[0] == '>' ? text.Length : 1)) : [];
        }

        return token.Text == text ? Accept(position + 1) : [];
    }

    private int[] MatchClass(string name, int position)
    {
        var token = _tokens[position];
        if (name == "NEWLINE")
        {
            return token.StartsLine ? [position] : [];
        }

        var kind = name switch
        {
            "ID" => TokenKind.Identifier,
            "INTEGER" => TokenKind.IntegerLiteral,
            "REAL" => TokenKind.FloatLiteral,
            "STRING" => TokenKind.StringLiteral,
            "TEXT_START" => TokenKind.InterpolatedStringStart,
            "TEXT_MIDDLE" => TokenKind.InterpolatedStringMiddle,
            "TEXT_END" => TokenKind.InterpolatedStringEnd,
            _ => throw new InvalidDataException($"The grammar uses the unknown token '{name}'.")
        };
        return token.Kind == kind ? Accept(position + 1) : [];
    }

    private int[] Accept(int end)
    {
        Furthest = Math.Max(Furthest, end);
        return [end];
    }

    /// <summary>A token. <c>Whole</c> is the text of the source token, or null for the rest of a divided one.</summary>
    private readonly record struct Lexeme(TokenKind Kind, string Text, bool StartsLine, string? Whole);
}
