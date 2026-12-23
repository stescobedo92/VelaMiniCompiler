using Vela.Core.Source;

namespace Vela.Core.Diagnostics;

/// <summary>The part of a source line that a message shows, and where the reported code is in it.</summary>
/// <param name="Text">The line, or the part of a long line around the reported code.</param>
/// <param name="Column">The number of characters of <paramref name="Text"/> before the reported code.</param>
/// <param name="Length">The number of characters to mark, which never leave the line. At least one.</param>
public readonly record struct SourceExcerpt(string Text, int Column, int Length)
{
    /// <summary>The longest line shown whole. Generated code can have lines of thousands of characters.</summary>
    public const int MaxLength = 160;

    private const int Before = 60;

    public static SourceExcerpt Create(SourceText source, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(source);

        var location = source.GetLocation(span);
        var line = source.GetLineText(location.Line - 1);
        var column = Math.Min(location.Column - 1, line.Length);
        if (line.Length <= MaxLength)
        {
            return new SourceExcerpt(line, column, Math.Clamp(span.Length, 1, Math.Max(1, line.Length - column)));
        }

        var start = Math.Clamp(column - Before, 0, line.Length - MaxLength);
        var end = start + MaxLength;
        var prefix = start > 0 ? "..." : string.Empty;
        var suffix = end < line.Length ? "..." : string.Empty;
        return new SourceExcerpt(
            string.Concat(prefix, line.AsSpan(start, MaxLength), suffix),
            column - start + prefix.Length,
            Math.Clamp(span.Length, 1, Math.Max(1, end - column)));
    }
}
