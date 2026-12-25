using System.Globalization;
using Vela.Core.Lexing;

namespace Vela.Backend.Optimization;

/// <summary>
/// An Int computed with 64 bits, where one operation on two values of 32 bits is always exact. The results that may not
/// fit in an Int keep a name, and one test at the end covers all of them. A wrong intermediate result can make the later
/// ones wrong too, but it is in the same test, which therefore fails.
/// </summary>
/// <param name="Code">C# code without tests that computes a <c>long</c>.</param>
/// <param name="Range">The exact values that the code can have if no earlier result is outside an Int.</param>
internal sealed record WholeValue(string Code, ValueRange Range)
{
    /// <summary>Gets how many tests the checked operations make.</summary>
    internal int Checks { get; init; }

    /// <summary>Gets the results that have a name, in the order in which they are computed.</summary>
    private IReadOnlyList<Step> Steps { get; init; } = [];

    /// <summary>Gets the code of the results that are not negative and not larger than this one.</summary>
    private IReadOnlyList<string> Covered { get; init; } = [];

    /// <summary>Gets whether the value itself may be outside an Int.</summary>
    private bool IsPending => !Range.IsInside(ValueRange.Int);

    /// <summary>Gets whether one test costs less than the separate ones. A test of values with any sign needs one more addition for each.</summary>
    internal bool IsWorthwhile => Checks >= (Steps.Any(static step => step.CanBeNegative) || (IsPending && Range.Min < 0) ? 3 : 2);

    /// <summary>Creates the value of an operand that cannot fail.</summary>
    internal static WholeValue Of(string code, ValueRange range) => new(
        range.Min == range.Max ? range.Min.ToString(CultureInfo.InvariantCulture) + "L" : range.Min >= 0 ? $"(long)(uint){code}" : $"(long){code}",
        range);

    /// <summary>Combines two operands, or returns null when the operation has to test something else.</summary>
    /// <param name="nextName">Creates the names of the results that a test needs.</param>
    internal static WholeValue? Combine(TokenKind operation, string symbol, WholeValue left, WholeValue right, Func<string> nextName)
    {
        // The sum of two numbers that are not negative is outside an Int if one of them is, so only the sum needs the test.
        var coversOperands = operation == TokenKind.Plus && left.Range.Min >= 0 && right.Range.Min >= 0
            && ValueRange.Apply(operation, left.Range, right.Range) is not null;
        if (!coversOperands)
        {
            left = left.Settle(nextName);
            right = right.Settle(nextName);
        }

        if (ValueRange.Apply(operation, left.Range, right.Range) is not { } range)
        {
            return null;
        }

        string code;
        if (operation is TokenKind.Slash or TokenKind.Percent)
        {
            // A wrong divisor could be zero, which stops the program before the test.
            if (right.Range.Min < 1 || right.Checks > 0)
            {
                return null;
            }

            // The processor divides 32 bits much faster than 64.
            var type = left.Range.Min >= 0 ? "uint" : "int";
            code = $"(long)(({type})({left.Code}) {symbol} ({type})({right.Code}))";
        }
        else if (operation is TokenKind.Plus or TokenKind.Minus or TokenKind.Star)
        {
            code = $"({left.Code} {symbol} {right.Code})";
        }
        else
        {
            return null;
        }

        return new WholeValue(code, range)
        {
            Checks = left.Checks + right.Checks + (range.IsInside(ValueRange.Int) ? 0 : 1),
            Covered = coversOperands ? [left.Code, .. left.Covered, right.Code, .. right.Covered] : [],
            Steps = left.Steps.Count == 0 ? right.Steps : right.Steps.Count == 0 ? left.Steps : [.. left.Steps, .. right.Steps]
        };
    }

    /// <summary>Creates the code of an Int that tests every result at once.</summary>
    /// <param name="failure">The code that reports the first operation that failed.</param>
    internal string Verified(string failure, Func<string> nextName)
    {
        var value = Settle(nextName);
        var steps = string.Concat(value.Steps.Select(static step => $"{step.Code} is var {step.Name} && "));
        var tested = value.Steps.Where(value.IsTested).ToArray();
        var test = tested.Any(static step => step.CanBeNegative)
            ? $"(ulong)({string.Join(" | ", tested.Select(static step => $"({step.Name} + 2147483648L)"))}) <= uint.MaxValue"
            : $"(ulong)({string.Join(" | ", tested.Select(static step => step.Name))}) <= int.MaxValue";
        return $"({steps}{test} ? (int){value.Code} : throw {failure})";
    }

    /// <summary>
    /// Returns the code of the value without tests, and the results that it uses, in order, with whether each one has to be
    /// tested and whether it can be negative.
    /// </summary>
    internal (string Code, IReadOnlyList<(string Name, string Code, bool IsTested, bool CanBeNegative)> Steps) Split(Func<string> nextName)
    {
        var value = Settle(nextName);
        return (value.Code, [.. value.Steps.Select(step => (step.Name, step.Code, value.IsTested(step), step.CanBeNegative))]);
    }

    private bool IsTested(Step step) => !Steps.Any(other => other.Covered.Contains(step.Code));

    /// <summary>Gives a name to a result that may be outside an Int, so that the test includes it.</summary>
    /// <remarks>
    /// Only a result that uses no other one covers its operands. It is exact, so it is too large when one of them is. A
    /// result computed from a wrong one can go around the 64 bits and look right.
    /// </remarks>
    private WholeValue Settle(Func<string> nextName)
    {
        if (!IsPending)
        {
            return this;
        }

        var name = nextName();
        var step = new Step(name, Code, Range.Min < 0, Steps.Count == 0 ? Covered : []);
        return this with { Code = name, Range = Range.Intersect(ValueRange.Int), Steps = [.. Steps, step], Covered = [] };
    }

    private sealed record Step(string Name, string Code, bool CanBeNegative, IReadOnlyList<string> Covered);
}
