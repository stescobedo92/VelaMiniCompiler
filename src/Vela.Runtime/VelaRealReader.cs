using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Reads the usual texts of a <c>Double</c>, such as -12.5 or 1.5e-7, as a whole number and a power of ten. .NET has a general
/// algorithm that takes several times longer, and it still reads the texts that are not usual. The results are always its own.
/// </summary>
internal static class VelaRealReader
{
    internal enum Reading
    {
        /// <summary>A number.</summary>
        Number,

        /// <summary>A text that is not a number.</summary>
        NotANumber,

        /// <summary>A text that .NET has to read, because it has many digits or a character that is not usual.</summary>
        Unusual
    }

    /// <summary>Reads a number that is not infinite or NaN, with or without spaces around it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Option<double> Read(ReadOnlySpan<char> value) => ReadUsual(value, out var number) switch
    {
        Reading.Number => Option.Some(number),
        Reading.Unusual when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number) => Option.Some(number),
        _ => Option.None<double>()
    };

    /// <summary>Reads a number with few digits, or returns why it did not.</summary>
    /// <remarks>
    /// When a <c>Double</c> stores the whole number and the power without an error, their product or their quotient rounds only
    /// once, so it is the closest <c>Double</c>, as in .NET.
    /// </remarks>
    internal static Reading ReadUsual(ReadOnlySpan<char> value, out double number)
    {
        // The point and 16 digits, because a Double cannot store most of the numbers with more without an error.
        const int MaximumLength = 17;
        const ulong MaximumWhole = 1UL << 53;

        number = 0d;
        var start = value is [< '0', ..] ? StartOf(value) : 0;
        var length = value.Length - start;

        // The last column of a file with the lines of Windows has one more character.
        if (length > MaximumLength && (length > MaximumLength + 1 || value[^1] > ' '))
        {
            return Reading.Unusual;
        }

        var whole = 0UL;
        var point = -1;
        var end = start;
        for (; end < value.Length; end++)
        {
            var digit = (uint)value[end] - '0';
            if (digit <= 9)
            {
                whole = (whole * 10) + digit;
            }
            else if (value[end] == '.' && point < 0)
            {
                point = end;
            }
            else
            {
                break;
            }
        }

        if (end - start == (point < 0 ? 0 : 1))
        {
            // There is no digit. The names of NaN and infinity end here too.
            return ReadEnd(value[end..]) == Reading.Unusual ? Reading.Unusual : Reading.NotANumber;
        }

        var power = point < 0 ? 0 : point + 1 - end;
        if (end < value.Length)
        {
            if (value[end] is 'e' or 'E')
            {
                if (!TryReadExponent(value[(end + 1)..], out var exponent, out var characters))
                {
                    return Reading.Unusual;
                }

                power += exponent;
                end += characters + 1;
            }

            var reading = ReadEnd(value[end..]);
            if (reading != Reading.Number)
            {
                return reading;
            }
        }

        var powers = VelaRealText.PowersOfTen;
        if (whole > MaximumWhole || Math.Abs(power) >= powers.Length)
        {
            return Reading.Unusual;
        }

        number = power < 0 ? (long)whole / powers[-power] : (long)whole * powers[power];
        number = start > 0 && value[start - 1] == '-' ? -number : number;
        return Reading.Number;
    }

    // Reads the number after the letter. .NET decides about a text without one, or with so many digits that they need a limit.
    private static bool TryReadExponent(ReadOnlySpan<char> value, out int exponent, out int characters)
    {
        const int MaximumDigits = 4;

        exponent = 0;
        characters = value is ['-' or '+', ..] ? 1 : 0;
        var start = characters;
        for (; characters < value.Length && char.IsAsciiDigit(value[characters]); characters++)
        {
            exponent = (exponent * 10) + value[characters] - '0';
        }

        exponent = value is ['-', ..] ? -exponent : exponent;
        return characters - start is > 0 and <= MaximumDigits;
    }

    // Returns the position after the spaces and the sign.
    private static int StartOf(ReadOnlySpan<char> value)
    {
        var start = 0;
        while (start < value.Length && IsSpace(value[start]))
        {
            start++;
        }

        return start < value.Length && value[start] is '-' or '+' ? start + 1 : start;
    }

    // Tells whether a number can have these characters after it. .NET also accepts the character zero, which is not the digit.
    private static Reading ReadEnd(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (!IsSpace(character))
            {
                return character == '\0' ? Reading.Unusual : Reading.NotANumber;
            }
        }

        return Reading.Number;
    }

    // The characters that .NET ignores around a number.
    private static bool IsSpace(char character) => character is ' ' or (>= '\t' and <= '\r');
}
