using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Supports integer <c>for</c> ranges emitted by the Vela compiler.</summary>
public static class VelaRange
{
    /// <summary>
    /// Returns how many values a range produces. Generated loops iterate a counter from zero to this count and
    /// derive each value as <c>start + index * step</c>, so no loop variable can overflow past the end, even for
    /// ranges that reach the type's maximum, and <c>continue</c> keeps its usual meaning.
    /// </summary>
    /// <param name="start">The first value.</param>
    /// <param name="end">The end value.</param>
    /// <param name="step">The non-zero distance between values; negative steps count down.</param>
    /// <param name="inclusive">Whether <paramref name="end"/> itself is produced when reached.</param>
    /// <param name="location">The originating Vela source location.</param>
    /// <returns>The number of values in the range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Count(long start, long end, long step, bool inclusive, string location)
    {
        if (step == 0)
        {
            ThrowZeroStep(location);
        }

        if (step > 0 ? (inclusive ? start > end : start >= end) : (inclusive ? start < end : start <= end))
        {
            return 0;
        }

        // The distance is exact in unsigned arithmetic because the range is non-empty in the step's direction.
        var distance = step > 0 ? unchecked((ulong)(end - start)) : unchecked((ulong)(start - end));
        var magnitude = step > 0 ? (ulong)step : unchecked(0UL - (ulong)step);
        return inclusive ? distance / magnitude + 1 : (distance - 1) / magnitude + 1;
    }

    /// <summary>
    /// Gets two values that, with the first one, tell which elements a loop visits, so that one call can do its work.
    /// Returns false when the range has 16 values or fewer, because then the call saves little or nothing.
    /// </summary>
    /// <param name="start">The first value.</param>
    /// <param name="end">The end of the range.</param>
    /// <param name="step">The distance between values. Negative steps count down, and zero has no bounds.</param>
    /// <param name="inclusive">Whether <paramref name="end"/> itself is a value when reached.</param>
    /// <param name="second">The value after the first one.</param>
    /// <param name="last">The last value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryBounds(int start, int end, int step, bool inclusive, out int second, out int last)
    {
        // With 64 bits, no operation here can overflow.
        var distance = (step > 0 ? (long)end - start : (long)start - end) - (inclusive ? 0 : 1);
        var size = Math.Abs((long)step);
        if (step == 0 || distance < 16 * size)
        {
            (second, last) = (0, 0);
            return false;
        }

        // The distance and the size are not negative and fit in 32 bits, which the processor divides faster.
        var steps = (uint)distance / (uint)size;
        (second, last) = (start + step, (int)(start + (steps * (long)step)));
        return true;
    }

    [DoesNotReturn]
    private static void ThrowZeroStep(string location) =>
        throw new VelaArithmeticException("range with a zero step", location);
}
