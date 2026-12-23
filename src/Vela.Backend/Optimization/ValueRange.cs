using Vela.Core.Lexing;

namespace Vela.Backend.Optimization;

/// <summary>The values that an <c>Int</c> or a <c>Long</c> can have at one point of a program, both ends included.</summary>
/// <remarks>
/// An operation whose exact result always fits in its type needs no overflow check. The ranges come from literals,
/// lengths, the bounds of a <c>for</c> loop and the conditions that lead to a statement.
/// </remarks>
internal readonly record struct ValueRange(long Min, long Max)
{
    internal static ValueRange Int { get; } = new(int.MinValue, int.MaxValue);

    internal static ValueRange Long { get; } = new(long.MinValue, long.MaxValue);

    /// <summary>The number of elements of a collection.</summary>
    internal static ValueRange Count { get; } = new(0, int.MaxValue);

    internal static ValueRange Of(long value) => new(value, value);

    internal bool Contains(long value) => Min <= value && value <= Max;

    internal bool IsInside(ValueRange other) => other.Min <= Min && Max <= other.Max;

    /// <summary>The values in both ranges. Ranges without a common value describe code that never runs.</summary>
    internal ValueRange Intersect(ValueRange other)
    {
        var min = Math.Max(Min, other.Min);
        var max = Math.Min(Max, other.Max);
        return min <= max ? new ValueRange(min, max) : this;
    }

    internal ValueRange Union(ValueRange other) => new(Math.Min(Min, other.Min), Math.Max(Max, other.Max));

    /// <summary>
    /// Returns the exact results of an operation, before any overflow, or null when they do not fit in 64 bits or the
    /// operation can fail for another reason, such as a division by zero.
    /// </summary>
    internal static ValueRange? Apply(TokenKind operation, ValueRange left, ValueRange right)
    {
        switch (operation)
        {
            case TokenKind.Plus:
                return Exact((Int128)left.Min + right.Min, (Int128)left.Max + right.Max);
            case TokenKind.Minus:
                return Exact((Int128)left.Min - right.Max, (Int128)left.Max - right.Min);
            case TokenKind.Star:
                {
                    var a = (Int128)left.Min * right.Min;
                    var b = (Int128)left.Min * right.Max;
                    var c = (Int128)left.Max * right.Min;
                    var d = (Int128)left.Max * right.Max;
                    return Exact(Int128.Min(Int128.Min(a, b), Int128.Min(c, d)), Int128.Max(Int128.Max(a, b), Int128.Max(c, d)));
                }

            case TokenKind.Slash when !right.Contains(0):
                {
                    // Truncated division is monotonic in each operand on each side of zero, and the divisor stays on one side.
                    var a = (Int128)left.Min / right.Min;
                    var b = (Int128)left.Min / right.Max;
                    var c = (Int128)left.Max / right.Min;
                    var d = (Int128)left.Max / right.Max;
                    return Exact(Int128.Min(Int128.Min(a, b), Int128.Min(c, d)), Int128.Max(Int128.Max(a, b), Int128.Max(c, d)));
                }

            // The smallest number of a type modulo -1 is zero, but the processor reports an overflow.
            case TokenKind.Percent when !right.Contains(0) && !(right.Contains(-1) && (left.Contains(long.MinValue) || left.Contains(int.MinValue))):
                {
                    // The remainder has the sign of the left operand and is smaller than the divisor.
                    var limit = Int128.Max(Int128.Abs(right.Min), Int128.Abs(right.Max)) - 1;
                    var min = left.Min >= 0 ? 0 : Int128.Max(-limit, left.Min);
                    var max = left.Max <= 0 ? 0 : Int128.Min(limit, left.Max);
                    return Exact(min, max);
                }

            default:
                return null;
        }
    }

    private static ValueRange? Exact(Int128 min, Int128 max) => min >= long.MinValue && max <= long.MaxValue
        ? new ValueRange((long)min, (long)max)
        : null;
}
