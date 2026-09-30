using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>
/// Maps offsets between an older text and a newer one by treating everything between their common prefix and
/// common suffix as a single edited region. Positions outside that region map exactly; positions inside it have no
/// counterpart. This lets a semantic model of the last text that parsed keep serving the text being typed.
/// </summary>
internal readonly struct TextDelta
{
    private const int SuffixBlock = 64;

    private readonly int _prefix;
    private readonly int _oldSuffixStart;
    private readonly int _newSuffixStart;
    private readonly bool _prefixEndsWord;
    private readonly bool _suffixStartsWord;

    private TextDelta(int prefix, int oldSuffixStart, int newSuffixStart, bool prefixEndsWord, bool suffixStartsWord, bool isIdentity)
    {
        _prefix = prefix;
        _oldSuffixStart = oldSuffixStart;
        _newSuffixStart = newSuffixStart;
        _prefixEndsWord = prefixEndsWord;
        _suffixStartsWord = suffixStartsWord;
        IsIdentity = isIdentity;
    }

    /// <summary>Gets whether both texts are the same, so every offset maps to itself.</summary>
    public bool IsIdentity { get; }

    public static TextDelta Identity { get; } = new(0, 0, 0, prefixEndsWord: false, suffixStartsWord: false, isIdentity: true);

    public static TextDelta Between(string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        if (ReferenceEquals(oldText, newText))
        {
            return Identity;
        }

        var prefix = oldText.AsSpan().CommonPrefixLength(newText);
        if (prefix == oldText.Length && prefix == newText.Length)
        {
            return Identity;
        }

        // The suffix is measured after the prefix so the two never overlap.
        var suffix = CommonSuffixLength(oldText.AsSpan(prefix), newText.AsSpan(prefix));
        var oldSuffixStart = oldText.Length - suffix;
        var newSuffixStart = newText.Length - suffix;

        // A word may touch the edit only if the edit did not extend it: "a;" -> "a + b;" keeps "a", "a;" -> "ab;" does not.
        var prefixEndsWord = !ContinuesWord(oldText, prefix) && !ContinuesWord(newText, prefix);
        var suffixStartsWord = !ContinuesWord(oldText, oldSuffixStart - 1) && !ContinuesWord(newText, newSuffixStart - 1);
        return new TextDelta(prefix, oldSuffixStart, newSuffixStart, prefixEndsWord, suffixStartsWord, isIdentity: false);
    }

    /// <summary>Maps an offset of the new text to the old text; -1 when the character at it was edited.</summary>
    public int ToOld(int newOffset)
    {
        if (IsIdentity || newOffset < _prefix)
        {
            return newOffset;
        }

        return newOffset >= _newSuffixStart ? newOffset - _newSuffixStart + _oldSuffixStart : -1;
    }

    /// <summary>Maps an offset of the new text to the old text, snapping offsets inside the edit to its start.</summary>
    public int ToOldClamped(int newOffset)
    {
        var mapped = ToOld(newOffset);
        return mapped >= 0 ? mapped : _prefix;
    }

    /// <summary>
    /// Maps a span of the old text to the new text. It fails when the span overlaps the edit, or touches it and the
    /// edit changed the word, so a mapped identifier span still covers exactly one whole identifier.
    /// </summary>
    public bool TryToNew(TextSpan oldSpan, out TextSpan newSpan)
    {
        if (IsIdentity || oldSpan.End < _prefix || (oldSpan.End == _prefix && _prefixEndsWord))
        {
            newSpan = oldSpan;
            return true;
        }

        if (oldSpan.Start > _oldSuffixStart || (oldSpan.Start == _oldSuffixStart && _suffixStartsWord))
        {
            newSpan = new TextSpan(oldSpan.Start - _oldSuffixStart + _newSuffixStart, oldSpan.Length);
            return true;
        }

        newSpan = default;
        return false;
    }

    /// <summary>
    /// Maps a span of the old text that may enclose the edit, such as a function whose body was edited: ends inside the
    /// edit snap outward to the edited region, so the result still encloses everything the old span did.
    /// </summary>
    public TextSpan MapEnclosing(TextSpan oldSpan)
    {
        if (IsIdentity)
        {
            return oldSpan;
        }

        var start = oldSpan.Start < _prefix ? oldSpan.Start
            : oldSpan.Start >= _oldSuffixStart ? oldSpan.Start - _oldSuffixStart + _newSuffixStart
            : _prefix;
        var end = oldSpan.End <= _prefix ? oldSpan.End
            : oldSpan.End >= _oldSuffixStart ? oldSpan.End - _oldSuffixStart + _newSuffixStart
            : _newSuffixStart;
        return TextSpan.FromBounds(start, Math.Max(start, end));
    }

    /// <summary>Whether the character at <paramref name="index"/> would continue an adjacent identifier.</summary>
    private static bool ContinuesWord(string text, int index)
        => index >= 0 && index < text.Length && Identifiers.IsPart(text[index]);

    private static int CommonSuffixLength(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        var limit = Math.Min(left.Length, right.Length);
        var length = 0;

        // Whole blocks first so the comparison stays vectorized; then finish character by character.
        while (length + SuffixBlock <= limit
            && left.Slice(left.Length - length - SuffixBlock, SuffixBlock).SequenceEqual(right.Slice(right.Length - length - SuffixBlock, SuffixBlock)))
        {
            length += SuffixBlock;
        }

        while (length < limit && left[left.Length - length - 1] == right[right.Length - length - 1])
        {
            length++;
        }

        return length;
    }
}
