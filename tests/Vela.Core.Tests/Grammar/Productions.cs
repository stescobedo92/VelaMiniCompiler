using System.Text.RegularExpressions;

namespace Vela.Core.Tests.Grammar;

/// <summary>A part of a production, in the notation of docs/language/grammar.md.</summary>
internal abstract record Part;

internal sealed record Word(string Text) : Part;

internal sealed record TokenClass(string Name) : Part;

internal sealed record Reference(string Name) : Part;

internal sealed record Sequence(IReadOnlyList<Part> Parts) : Part;

internal sealed record Choice(IReadOnlyList<Part> Options) : Part;

internal sealed record Optional(Part Inner) : Part;

internal sealed record Repeat(Part Inner) : Part;

internal sealed record NotNext(Part Inner) : Part;

/// <summary>Reads the productions of the grammar page.</summary>
internal sealed partial class Productions
{
    private readonly List<string> _tokens;
    private int _position;

    private Productions(string text)
    {
        _tokens = Lexemes().Matches(text).Select(static match => match.Value).ToList();
        while (_position < _tokens.Count)
        {
            var name = _tokens[_position++];
            Expect("=");
            Rules.Add(name, ReadChoice());
            Expect(";");
        }

        foreach (var reference in Rules.Values.SelectMany(References))
        {
            if (!Rules.ContainsKey(reference))
            {
                throw new InvalidDataException($"The grammar uses '{reference}' and does not define it.");
            }
        }
    }

    public Dictionary<string, Part> Rules { get; } = new(StringComparer.Ordinal);

    /// <summary>Reads the block between '~~~ebnf' and '~~~' of a page.</summary>
    public static string Extract(string page)
    {
        const string Opening = "~~~ebnf";
        var start = page.IndexOf(Opening, StringComparison.Ordinal) + Opening.Length;
        return page[start..page.IndexOf("~~~", start, StringComparison.Ordinal)].ReplaceLineEndings("\n").Trim();
    }

    public static Productions Parse(string text) => new(text);

    private static IEnumerable<string> References(Part part) => part switch
    {
        Reference reference => [reference.Name],
        Sequence sequence => sequence.Parts.SelectMany(References),
        Choice choice => choice.Options.SelectMany(References),
        Optional optional => References(optional.Inner),
        Repeat repeat => References(repeat.Inner),
        NotNext notNext => References(notNext.Inner),
        _ => []
    };

    private Part ReadChoice()
    {
        var options = new List<Part> { ReadSequence() };
        while (_tokens[_position] == "|")
        {
            _position++;
            options.Add(ReadSequence());
        }

        return options.Count == 1 ? options[0] : new Choice(options);
    }

    private Part ReadSequence()
    {
        var parts = new List<Part>();
        while (_tokens[_position] is not ("|" or ";" or ")" or "]" or "}"))
        {
            parts.Add(ReadPart());
        }

        return parts.Count == 1 ? parts[0] : new Sequence(parts);
    }

    private Part ReadPart()
    {
        var token = _tokens[_position++];
        switch (token)
        {
            case "(":
                return Close(ReadChoice(), ")");
            case "[":
                return new Optional(Close(ReadChoice(), "]"));
            case "{":
                return new Repeat(Close(ReadChoice(), "}"));
            case "!":
                return new NotNext(ReadPart());
            default:
                return token[0] == '"' ? new Word(token[1..^1])
                    : char.IsUpper(token[0]) ? new TokenClass(token)
                    : new Reference(token);
        }
    }

    private Part Close(Part part, string closing)
    {
        Expect(closing);
        return part;
    }

    private void Expect(string token)
    {
        if (_tokens[_position] != token)
        {
            throw new InvalidDataException($"The grammar has '{_tokens[_position]}' in place of '{token}' after '{string.Join(' ', _tokens.Take(_position).TakeLast(6))}'.");
        }

        _position++;
    }

    [GeneratedRegex("""
        "[^"]+"|[A-Za-z_]+|[=|;()\[\]{}!]
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Lexemes();
}
