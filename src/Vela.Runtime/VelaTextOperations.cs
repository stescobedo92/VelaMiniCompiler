using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Vela.Runtime;

/// <summary>Provides the operations that search, divide, join and format text.</summary>
public static partial class VelaTextOperations
{
    // The longest string that .NET can create.
    private const int MaximumLength = 1_073_741_791;

    // Decimal keeps 28 decimals and Double about 15, so no format needs more.
    private static readonly string[] FixedFormats =
    [
        "F0", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "F13", "F14",
        "F15", "F16", "F17", "F18", "F19", "F20", "F21", "F22", "F23", "F24", "F25", "F26", "F27", "F28"
    ];

    /// <summary>Returns the position of the first occurrence.</summary>
    public static Option<int> IndexOf(string value, string search) => Position(value.IndexOf(search, StringComparison.Ordinal));

    /// <summary>Returns the position of the last occurrence.</summary>
    public static Option<int> LastIndexOf(string value, string search) => Position(value.LastIndexOf(search, StringComparison.Ordinal));

    /// <summary>Returns the UTF-16 unit at an index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CodeAt(string value, int index, string sourceLocation)
    {
        if ((uint)index >= (uint)value.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, value.Length, sourceLocation);
        }

        return value[index];
    }

    /// <summary>Returns the parts between the separators, including the empty ones.</summary>
    public static VelaVector<string> Split(string value, string separator, string sourceLocation)
    {
        RequireSearch(separator, "separator", sourceLocation);

        // The parts are a new array with the exact size, which the list keeps. One character has a faster search.
        var parts = separator.Length == 1 ? value.Split(separator[0]) : value.Split(separator);
        return new VelaVector<string>(parts, parts.Length);
    }

    /// <summary>Returns the lines, which end with <c>\n</c>, <c>\r\n</c> or <c>\r</c>. The end of the last line adds no other one.</summary>
    public static VelaVector<string> Lines(string value)
    {
        // The list grows only for a text that uses \r alone.
        var rest = value.AsSpan();
        var lines = new VelaVector<string>(rest.Count('\n') + (rest is [] or [.., '\n'] ? 0 : 1));
        while (!rest.IsEmpty)
        {
            var end = rest.IndexOfAny('\r', '\n');
            if (end < 0)
            {
                lines.Append(rest.Length == value.Length ? value : rest.ToString());
                break;
            }

            lines.Append(rest[..end].ToString());
            rest = rest[(rest[end..] is ['\r', '\n', ..] ? end + 2 : end + 1)..];
        }

        return lines;
    }

    /// <summary>Joins the values with a separator between them.</summary>
    public static string Join(VelaVector<string> values, string separator, string sourceLocation)
    {
        try
        {
            return string.Join(separator, (ReadOnlySpan<string?>)values.Items);
        }
        catch (OutOfMemoryException error)
        {
            throw TooLong(sourceLocation, error);
        }
    }

    /// <summary>Replaces every occurrence.</summary>
    public static string Replace(string value, string search, string replacement, string sourceLocation)
    {
        RequireSearch(search, "text to replace", sourceLocation);
        try
        {
            return value.Replace(search, replacement, StringComparison.Ordinal);
        }
        catch (OutOfMemoryException error)
        {
            throw TooLong(sourceLocation, error);
        }
    }

    /// <summary>Repeats a text.</summary>
    public static string Repeat(string value, int count, string sourceLocation)
    {
        if (count < 0)
        {
            throw new VelaFormatException($"A text cannot be repeated {Invariant(count)} times.", sourceLocation);
        }

        var length = (long)value.Length * count;
        return length switch
        {
            > MaximumLength => throw TooLong(sourceLocation),
            0 => string.Empty,
            _ when count == 1 => value,
            _ when value.Length == 1 => new string(value[0], count),
            _ => string.Create((int)length, value, static (target, part) =>
            {
                // Each step copies everything that is already there.
                part.CopyTo(target);
                for (var filled = part.Length; filled < target.Length; filled *= 2)
                {
                    target[..Math.Min(filled, target.Length - filled)].CopyTo(target[filled..]);
                }
            })
        };
    }

    /// <summary>Adds characters at the start until the text has a width.</summary>
    public static string PadLeft(string value, int width, string fill, string sourceLocation) =>
        value.PadLeft(Width(width, sourceLocation), Fill(fill, sourceLocation));

    /// <summary>Adds characters at the end until the text has a width.</summary>
    public static string PadRight(string value, int width, string fill, string sourceLocation) =>
        value.PadRight(Width(width, sourceLocation), Fill(fill, sourceLocation));

    /// <summary>Removes the white space at the start.</summary>
    public static string TrimStart(string value) => value.TrimStart();

    /// <summary>Removes the white space at the end.</summary>
    public static string TrimEnd(string value) => value.TrimEnd();

    /// <summary>Reads a decimal number.</summary>
    public static Option<decimal> TryParseDecimal(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<decimal>();

    /// <summary>Writes a decimal number with all its decimals.</summary>
    public static string FromDecimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes a number with a fixed quantity of decimals, and halves away from zero.</summary>
    public static string FormatDecimal(decimal value, int decimals, string sourceLocation) =>
        value.ToString(FixedFormats[VelaMath.Decimals(decimals, VelaMath.DecimalDigits, sourceLocation)], CultureInfo.InvariantCulture);

    /// <summary>Writes the result of <see cref="VelaMath.Round(double, int, string)"/> with a fixed quantity of decimals.</summary>
    public static string FormatDouble(double value, int decimals, string sourceLocation)
    {
        if ((uint)decimals <= VelaMath.DoubleDigits && VelaRealText.TryFixed(value, decimals) is { } text)
        {
            return text;
        }

        // The format of .NET rounds halves to even. The zero removes the sign of a negative number that rounds to zero.
        var rounded = VelaMath.Round(value, decimals, sourceLocation) + 0d;
        return rounded.ToString(FixedFormats[decimals], CultureInfo.InvariantCulture);
    }

    private static Option<int> Position(int index) => index < 0 ? Option.None<int>() : Option.Some(index);

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static void RequireSearch(string search, string role, string sourceLocation)
    {
        if (search.Length == 0)
        {
            throw new VelaFormatException($"The {role} cannot be empty.", sourceLocation);
        }
    }

    private static int Width(int width, string sourceLocation) => width switch
    {
        < 0 => throw new VelaFormatException($"The width of a text cannot be {Invariant(width)}.", sourceLocation),
        > MaximumLength => throw TooLong(sourceLocation),
        _ => width
    };

    private static char Fill(string fill, string sourceLocation) => fill.Length == 1
        ? fill[0]
        : throw new VelaFormatException($"The text that fills must be one character, but it has {Invariant(fill.Length)}.", sourceLocation);

    private static VelaFormatException TooLong(string sourceLocation, Exception? error = null) =>
        new($"The result does not fit in a text, which has at most {Invariant(MaximumLength)} characters.", sourceLocation, error);
}

/// <summary>
/// Provides the operations of <c>TextBuilder</c>, which is a <see cref="StringBuilder"/>. Its length has the limit of a
/// text, so the operation that passes it fails, and not the one that creates the text.
/// </summary>
public static class VelaTextBuilder
{
    // The longest string that .NET can create.
    private const int MaximumLength = 1_073_741_791;

    /// <summary>Adds a text at the end.</summary>
    public static void AddText(this StringBuilder builder, string value, string sourceLocation)
    {
        RequireRoom(builder, value.Length, sourceLocation);
        _ = builder.Append(value);
    }

    /// <summary>Adds a part of a text.</summary>
    public static void AddText(this StringBuilder builder, ReadOnlySpan<char> value, string sourceLocation)
    {
        RequireRoom(builder, value.Length, sourceLocation);
        _ = builder.Append(value);
    }

    /// <summary>Adds a text and <c>\n</c>, on every system.</summary>
    public static void AddLine(this StringBuilder builder, string value, string sourceLocation)
    {
        RequireRoom(builder, value.Length + 1, sourceLocation);
        _ = builder.Append(value).Append('\n');
    }

    /// <summary>Adds a part of a text and <c>\n</c>.</summary>
    public static void AddLine(this StringBuilder builder, ReadOnlySpan<char> value, string sourceLocation)
    {
        RequireRoom(builder, value.Length + 1, sourceLocation);
        _ = builder.Append(value).Append('\n');
    }

    /// <summary>Adds a whole number without creating a text for it.</summary>
    public static void AddInt(this StringBuilder builder, int value, string sourceLocation)
    {
        // The longest one is -2147483648. An interpolated text would box the number until the JIT optimizes the method.
        Span<char> digits = stackalloc char[11];
        _ = value.TryFormat(digits, out var length, default, CultureInfo.InvariantCulture);
        RequireRoom(builder, length, sourceLocation);
        _ = builder.Append(digits[..length]);
    }

    /// <summary>Adds a UTF-16 unit, or the two units of a code point above 65535.</summary>
    public static void AddChar(this StringBuilder builder, int code, string sourceLocation)
    {
        RequireRoom(builder, 2, sourceLocation);
        if ((uint)code <= char.MaxValue)
        {
            _ = builder.Append((char)code);
        }
        else
        {
            AddPair(builder, code, sourceLocation);
        }
    }

    private static void AddPair(StringBuilder builder, int code, string sourceLocation)
    {
        if (!Rune.TryCreate(code, out var rune))
        {
            throw new VelaFormatException("Unicode code point is outside the valid range.", sourceLocation);
        }

        Span<char> units = stackalloc char[2];
        _ = builder.Append(units[..rune.EncodeToUtf16(units)]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RequireRoom(StringBuilder builder, int count, string sourceLocation)
    {
        if (builder.Length > MaximumLength - count)
        {
            ThrowTooLong(sourceLocation);
        }
    }

    [DoesNotReturn]
    private static void ThrowTooLong(string sourceLocation) =>
        throw new VelaFormatException("The text builder has no room for more characters.", sourceLocation);
}
