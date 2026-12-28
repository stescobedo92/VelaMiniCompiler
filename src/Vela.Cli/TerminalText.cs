using System.Text;

/// <summary>
/// Writes the text of a source file, a manifest, a registry or a tool so that a terminal shows all of it and obeys none of it.
/// </summary>
internal static class TerminalText
{
    // The code pages of the Windows console have pictures in the place of the control characters: '←' is the byte of ESC.
    private static readonly Encoding? CodePage = Console.OutputEncoding.CodePage is 65001 or 1200 or 1201 ? null : Console.OutputEncoding;

    /// <summary>
    /// Returns a text of the same length whose control characters, line ends and marks of direction are visible characters.
    /// The tab stays.
    /// </summary>
    internal static string Plain(string text) => Plain(text, CodePage);

    /// <param name="text">The text to show.</param>
    /// <param name="codePage">The encoding of the terminal, or null when it is one of Unicode.</param>
    internal static string Plain(string text, Encoding? codePage)
    {
        char[]? changed = null;
        for (var i = 0; i < text.Length; i++)
        {
            var visible = Visible(text[i], codePage);
            if (visible != text[i])
            {
                changed ??= text.ToCharArray();
                changed[i] = visible;
            }
        }

        return changed is null ? text : new string(changed);
    }

    private static char Visible(char character, Encoding? codePage) => character switch
    {
        '\t' => character,
        < ' ' => Encodable((char)('\u2400' + character), codePage), // The picture of each one, such as ␛ for ESC.
        < '\u007F' => character,
        '\u007F' => Encodable('\u2421', codePage),
        <= '\u009F' or '\u061C' or '\u200E' or '\u200F' or '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') => '\uFFFD',
        _ => Encodable(character, codePage)
    };

    private static char Encodable(char character, Encoding? codePage)
    {
        if (codePage is null)
        {
            return character;
        }

        var bytes = codePage.GetBytes([character]);
        return bytes is [< 0x20 or 0x7F] ? '\uFFFD' : character;
    }
}
