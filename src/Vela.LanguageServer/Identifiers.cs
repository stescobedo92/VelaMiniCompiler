using System.Collections.Frozen;

namespace Vela.LanguageServer;

/// <summary>Vela identifier rules and reserved words, matching the lexer.</summary>
internal static class Identifiers
{
    /// <summary>Keywords offered by completion, including contextual ones such as <c>step</c>.</summary>
    public static readonly string[] CompletionKeywords =
    [
        "let", "var", "const", "fn", "if", "else", "for", "in", "while", "match", "case", "default", "return", "break",
        "continue", "true", "false", "nil", "struct", "class", "record", "enum", "interface", "async", "await", "defer",
        "try", "catch", "finally", "include", "public", "ffi", "assert", "switch", "step",
    ];

    /// <summary>Words the lexer reserves, plus <c>self</c>; none of them can name a symbol.</summary>
    private static readonly FrozenSet<string> ReservedWords = FrozenSet.Create(
        StringComparer.Ordinal,
        "let", "var", "const", "async", "await", "fn", "record", "enum", "include", "public", "ffi", "class", "struct",
        "interface", "implements", "as", "return", "assert", "defer", "try", "catch", "finally", "if", "else", "for",
        "in", "while", "break", "continue", "switch", "match", "case", "default", "true", "false", "nil", "null", "self");

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> ReservedWordsBySpan =
        ReservedWords.GetAlternateLookup<ReadOnlySpan<char>>();

    public static bool IsStart(char character) => char.IsLetter(character) || character == '_';

    public static bool IsPart(char character) => char.IsLetterOrDigit(character) || character == '_';

    public static bool IsReserved(ReadOnlySpan<char> word) => ReservedWordsBySpan.Contains(word);

    /// <summary>Whether <paramref name="name"/> lexes as one identifier that is not a reserved word.</summary>
    public static bool IsValidName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !IsStart(name[0]))
        {
            return false;
        }

        foreach (var character in name[1..])
        {
            if (!IsPart(character))
            {
                return false;
            }
        }

        return !IsReserved(name);
    }

    /// <summary>Returns the identifier span around <paramref name="offset"/> (touching it on either side).</summary>
    public static bool TryGetWordAt(string text, int offset, out int start, out int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        offset = Math.Clamp(offset, 0, text.Length);
        start = offset;
        while (start > 0 && IsPart(text[start - 1]))
        {
            start--;
        }

        end = offset;
        while (end < text.Length && IsPart(text[end]))
        {
            end++;
        }

        // Skip leading digits so "1abc" is not treated as an identifier starting at '1'.
        while (start < end && !IsStart(text[start]))
        {
            start++;
        }

        return start < end;
    }
}
