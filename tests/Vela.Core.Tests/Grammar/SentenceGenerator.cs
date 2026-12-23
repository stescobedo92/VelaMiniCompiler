using System.Text;

namespace Vela.Core.Tests.Grammar;

/// <summary>Writes random programs that follow the grammar. The same seed writes the same program.</summary>
internal sealed class SentenceGenerator(Productions grammar, int seed)
{
    // Names that are special somewhere are the ones that can confuse a parser.
    private static readonly string[] Names =
        ["a", "b", "value", "total", "Order", "Text", "List", "step", "with", "module", "private", "internal", "Fn", "Some", "None", "Ok", "self", "_"];

    private readonly Random _random = new(seed);
    private readonly StringBuilder _output = new();
    private int _budget;

    public string Next(string production, int budget)
    {
        _output.Clear();
        _budget = budget;
        Write(grammar.Rules[production]);
        return _output.ToString();
    }

    private void Write(Part part)
    {
        _budget--;
        switch (part)
        {
            case Word word:
                Append(word.Text);
                break;
            case TokenClass token:
                Append(token.Name switch
                {
                    "ID" => Names[_random.Next(Names.Length)],
                    "INTEGER" => _random.Next(3) switch { 0 => "0x1F", 1 => "1_000L", _ => "7" },
                    "REAL" => _random.Next(2) == 0 ? "1.5" : "2e3f",
                    "STRING" => "\"text\"",
                    "TEXT_START" => "$\"a{",
                    "TEXT_MIDDLE" => "} b {",
                    "TEXT_END" => "}c\"",
                    _ => "\n"
                });
                break;
            case Reference reference:
                Write(grammar.Rules[reference.Name]);
                break;
            case Sequence sequence:
                foreach (var next in sequence.Parts)
                {
                    Write(next);
                }

                break;
            case Choice choice:
                Write(Choose(choice));
                break;
            case Optional optional when _budget > 0 && _random.Next(2) == 0:
                Write(optional.Inner);
                break;
            case Repeat repeat:
                for (var count = _budget > 0 ? _random.Next(4) : 0; count > 0; count--)
                {
                    Write(repeat.Inner);
                }

                break;
        }
    }

    /// <summary>Without budget, the option that ends soonest, so every program ends.</summary>
    private Part Choose(Choice choice) => _budget > 0
        ? choice.Options[_random.Next(choice.Options.Count)]
        : choice.Options.MinBy(option => Size(option, 0))!;

    private readonly Dictionary<string, int> _sizes = new(StringComparer.Ordinal);

    private int Size(Part part, int depth) => depth > 60 ? 1000 : part switch
    {
        Reference reference => _sizes.TryGetValue(reference.Name, out var known) ? known : Remember(reference.Name, depth),
        Sequence sequence => Math.Min(1000, sequence.Parts.Sum(next => Size(next, depth + 1))),
        Choice choice => choice.Options.Min(option => Size(option, depth + 1)),
        Word or TokenClass => 1,
        _ => 0
    };

    private int Remember(string name, int depth)
    {
        // A production that is being measured is not the shortest way to end itself.
        _sizes[name] = 1000;
        return _sizes[name] = Size(grammar.Rules[name], depth + 1);
    }

    private void Append(string token)
    {
        if (token == "\n")
        {
            _output.Append('\n');
            return;
        }

        // '> >' and '>>' are the same after a list of types, and a line can end anywhere.
        var glued = token == ">" && _output.Length > 0 && _output[^1] == '>' && _random.Next(2) == 0;
        if (!glued && _output.Length > 0)
        {
            _output.Append(_random.Next(8) == 0 ? '\n' : ' ');
        }

        _output.Append(token);
    }
}
