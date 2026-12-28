using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Writes a <c>Double</c> with few digits, such as a price or a percentage, from a whole number: 12.5 is 125 with one decimal.
/// .NET has a general algorithm that takes several times longer. The text is always the one that .NET writes.
/// </summary>
internal static class VelaRealText
{
    // Two decimal numbers with up to 15 digits never have the same Double, and each one is closer to its Double than half of
    // its last digit.
    private const double DigitsLimit = 1e15;

    // The sign, 15 digits, the point and the zero before it.
    private const int MaximumLength = 18;

    /// <summary>Gets the powers of ten that a <c>Double</c> stores without an error.</summary>
    internal static ReadOnlySpan<double> PowersOfTen =>
    [
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22
    ];

    /// <summary>Returns the shortest text that gives the same number.</summary>
    internal static string Shortest(double value)
    {
        // .NET uses an exponent below 0.0001 and from 10^15.
        var size = Math.Abs(value);
        if (size is (>= 1e-4 and < 1e13) or 0d)
        {
            var (scale, decimals) = size < 1e9 ? (1e6, 6) : (1e2, 2);
            var digits = double.ConvertToIntegerNative<long>((size * scale) + 0.5);

            // The digits are exact and so is the scale, so the division gives the Double of that decimal number. When it is
            // this one, no shorter text can give it, except the same digits without the last zeros.
            if (digits / scale == size)
            {
                return Write(digits, decimals, keepZeros: false, double.IsNegative(value));
            }
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns the text of a number that <see cref="Math.Round(double, int, MidpointRounding)"/> rounds away from zero, or null
    /// when it has too many digits.
    /// </summary>
    /// <param name="value">The number.</param>
    /// <param name="decimals">The quantity of decimals, from 0 to 15.</param>
    internal static string? TryFixed(double value, int decimals)
    {
        // Math.Round does the same operations and then divides by the power.
        var scaled = (Math.Abs(value) * PowersOfTen[decimals]) + 0.49999999999999994;
        if (!(scaled < DigitsLimit))
        {
            return null;
        }

        var digits = double.ConvertToIntegerNative<long>(scaled);
        return Write(digits, decimals, keepZeros: true, value < 0d && digits != 0);
    }

    [SkipLocalsInit]
    private static string Write(long number, int decimals, bool keepZeros, bool negative)
    {
        Span<char> buffer = stackalloc char[MaximumLength];
        var start = buffer.Length;
        var end = buffer.Length;
        var digits = (ulong)number;
        for (; decimals > 0; decimals--)
        {
            (digits, var digit) = Math.DivRem(digits, 10);
            buffer[--start] = (char)('0' + digit);
            if (!keepZeros && digit == 0 && start == end - 1)
            {
                end = start;
            }
        }

        if (start != end)
        {
            buffer[--start] = '.';
        }

        do
        {
            (digits, var digit) = Math.DivRem(digits, 10);
            buffer[--start] = (char)('0' + digit);
        }
        while (digits != 0);

        if (negative)
        {
            buffer[--start] = '-';
        }

        return new string(buffer[start..end]);
    }
}
