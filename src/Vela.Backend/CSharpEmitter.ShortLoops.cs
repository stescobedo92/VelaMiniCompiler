using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the limits of a loop such as <c>for dx in -1..=1</c> in its header. .NET then writes its body as many times as the
/// loop repeats it, without the loop, but only when the first jump of the body is not the one of a check. Otherwise it takes the
/// check for the end of the loop, and the result is slower than a loop whose limits are variables.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Loops with more iterations did not gain, and the ones with many were slower.
    private const int MaximumShortIterations = 4;

    // How many parts the syntax of all the iterations can have together. .NET does not repeat a longer body, and then the loop
    // is up to a quarter slower with its limits in the header.
    private const int MaximumShortSize = 200;

    // What jumps in the middle of a line.
    private static readonly string[] Jumps = [" && ", " || ", " ? ", " switch { "];

    /// <summary>
    /// Returns the header of a loop with constant limits and few iterations, or null for any other one. It is only for a loop
    /// that nothing else makes faster: one that tests its indexes once, for example, saves more.
    /// </summary>
    /// <param name="cursor">The C# variable that counts.</param>
    /// <param name="bodyStart">Where the code of the body starts.</param>
    private string? ShortLoopHeader(HirFor loop, RangeExpressionSyntax range, ExpressionResult start, ExpressionResult end, string cursor, int bodyStart)
    {
        if (range.Step is not null || start.IntConstant is not { } first || end.IntConstant is not { } last)
        {
            return null;
        }

        // The end that the header names is outside the range, so an inclusive one cannot be the largest Int.
        var after = range.IsInclusive ? last + 1L : last;
        var iterations = after - first;
        return iterations is < 1 or > MaximumShortIterations || after > int.MaxValue
            || OperationTree.Walk(loop.Body).Take(MaximumShortSize + 1).Sum(static node => node is ForStatementSyntax or WhileStatementSyntax ? MaximumShortSize + 1 : 1) * iterations > MaximumShortSize
            || StartsWithCheck(_writer.Since(bodyStart), loop.Syntax)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"for (int {cursor} = {first}; {cursor} < {after}; {cursor}++)");
    }

    /// <summary>
    /// Whether the first jump of some code is the one of a check. A wrong answer only makes the loop slower, because both headers
    /// repeat the same body.
    /// </summary>
    private bool StartsWithCheck(string code, SyntaxNode source)
    {
        // Only the checks receive the place of the source that they report, and only they name a value to test it before they
        // use it. The element of a missing index is a NaN, which fails later.
        string[] checks = [", " + QuoteString(_getLocation(source.Span).FilePath + ":").TrimEnd('"'), " is var ", "VelaElements.Read("];
        foreach (var line in code.AsSpan().EnumerateLines())
        {
            var check = FirstOf(checks, line);
            var jump = FirstOf(Jumps, line);
            if (check < jump)
            {
                return true;
            }

            // The jump of a statement comes after its condition.
            if (jump < line.Length || line.TrimStart().StartsWith("if (", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return false;

        static int FirstOf(string[] texts, ReadOnlySpan<char> line)
        {
            var first = line.Length;
            foreach (var text in texts)
            {
                var index = line.IndexOf(text, StringComparison.Ordinal);
                first = index >= 0 ? Math.Min(first, index) : first;
            }

            return first;
        }
    }
}
