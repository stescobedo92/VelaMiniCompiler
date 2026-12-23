using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Vela.Packages;

/// <summary>Lexical rules of the <c>vela.toml</c> subset, shared by the compiler, the package client and the registry.</summary>
public static class VelaManifestText
{
    /// <summary>Removes a trailing <c>#</c> comment, ignoring <c>#</c> inside a quoted string.</summary>
    public static string StripComment(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var inQuote = false;
        for (var index = 0; index < line.Length; index++)
        {
            if (inQuote && line[index] == '\\')
            {
                index++;
            }
            else if (line[index] == '"')
            {
                inQuote = !inQuote;
            }
            else if (line[index] == '#' && !inQuote)
            {
                return line[..index];
            }
        }

        return line;
    }

    /// <summary>Reads one complete TOML basic string, quotes included, decoding its escapes.</summary>
    public static bool TryReadString(ReadOnlySpan<char> text, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return false;
        }

        var body = text[1..^1];
        if (!body.ContainsAny('\\', '"'))
        {
            value = body.ToString();
            return true;
        }

        var builder = new StringBuilder(body.Length);
        for (var index = 0; index < body.Length; index++)
        {
            if (body[index] == '"')
            {
                return false;
            }

            if (body[index] != '\\')
            {
                builder.Append(body[index]);
                continue;
            }

            if (++index == body.Length)
            {
                return false;
            }

            switch (body[index])
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u' when index + 4 < body.Length
                    && ushort.TryParse(body.Slice(index + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit)
                    && !char.IsSurrogate((char)unit):
                    builder.Append((char)unit);
                    index += 4;
                    break;
                default:
                    return false;
            }
        }

        value = builder.ToString();
        return true;
    }
}
