using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>An LSP position: zero-based line and zero-based UTF-16 code unit offset within that line.</summary>
internal readonly record struct LspPosition(int Line, int Character);

/// <summary>
/// Converts between LSP positions and source offsets. Source text is UTF-16 like the LSP default position
/// encoding, so a character offset is a code unit count: a surrogate pair counts as two and a multi-byte UTF-8
/// character as one.
/// </summary>
internal static class LspPositions
{
    /// <summary>Returns the source offset of <paramref name="line"/>/<paramref name="character"/>.</summary>
    /// <remarks>
    /// As the LSP specification requires, a character past the end of the line maps to the line end (before the
    /// line break) and a line past the end of the document maps to the end of the text.
    /// </remarks>
    public static int ToOffset(SourceText source, int line, int character)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (line < 0)
        {
            return 0;
        }

        if (line >= source.LineCount)
        {
            return source.Length;
        }

        var span = source.GetLineSpan(line);
        return span.Start + Math.Clamp(character, 0, span.Length);
    }

    /// <summary>Returns the LSP position of <paramref name="offset"/>, clamped to the text.</summary>
    public static LspPosition ToPosition(SourceText source, int offset)
    {
        ArgumentNullException.ThrowIfNull(source);
        offset = Math.Clamp(offset, 0, source.Length);
        var line = source.GetLineIndex(offset);
        var span = source.GetLineSpan(line);

        // An offset between '\r' and '\n' belongs to the line break, which LSP places at the line end.
        return new LspPosition(line, Math.Min(offset - span.Start, span.Length));
    }
}
