using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the two comparisons of a range, such as <c>x &gt;= 0 &amp;&amp; x &lt; width</c>, as one: a number below the range
/// is a very large one without sign. The end must not come before the start, so a variable end has to be known, such as the
/// length of an array.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>A comparison of two whole numbers of the same type.</summary>
    private sealed record WholeComparison(ExpressionSyntax Left, TokenKind Operation, ExpressionSyntax Right, ExpressionResult First, ExpressionResult Second)
    {
        /// <summary>Returns the comparison with its operands in the other order.</summary>
        public WholeComparison Mirrored() => new(Right, Mirror(Operation), Left, Second, First);
    }

    /// <summary>Two conditions that <c>&amp;&amp;</c> or <c>||</c> joins. The last one can be the start of a range that the next one ends.</summary>
    private sealed record JoinedConditions(TokenKind Operation, ExpressionResult First, ExpressionResult Last, ExpressionSyntax LastSyntax);

    /// <summary>Emits <c>&amp;&amp;</c> or <c>||</c>.</summary>
    private ExpressionResult JoinConditions(BinaryExpressionSyntax binary, ExpressionResult left, ExpressionResult right)
    {
        var operation = binary.OperatorToken.Kind;
        if (_optimize && RangeTest(operation, left, right) is { } range)
        {
            return range;
        }

        // The conditions of a chain are on the left: ((ready && x >= 0) && x < width).
        if (_optimize && left.Joined is { } before && before.Operation == operation && RangeTest(operation, before.Last, right) is { } last)
        {
            return Join(before.First, last, binary, SyntaxShape.CanAlwaysRun(before.LastSyntax) && SyntaxShape.CanAlwaysRun(binary.Right));
        }

        return Join(left, right, binary, SyntaxShape.CanAlwaysRun(binary.Right));
    }

    /// <summary>Joins two conditions, which C# evaluates in the same order as Vela: the second one only runs when the first one does not decide.</summary>
    /// <param name="canAlwaysRun">Whether the second condition cannot fail when the program would skip it.</param>
    private static ExpressionResult Join(ExpressionResult left, ExpressionResult right, BinaryExpressionSyntax binary, bool canAlwaysRun)
    {
        var operation = binary.OperatorToken.Kind;
        return new ExpressionResult(VelaType.Bool, $"({left.Code} {binary.OperatorToken.Text} {right.Code})", IsConstant: left.IsConstant && right.IsConstant)
        {
            Joined = new JoinedConditions(operation, left, right, binary.Right),
            Sign = left.Sign is { } first && right.Sign is { } second && canAlwaysRun
                ? () => $"({first()} {(operation == TokenKind.AmpersandAmpersand ? "&" : "|")} {second()})"
                : null
        };
    }

    /// <summary>
    /// Returns the only comparison that two conditions need when they test that a number is inside a range, or outside it when
    /// <paramref name="operation"/> is <c>||</c>. Returns null for any other pair.
    /// </summary>
    private static ExpressionResult? RangeTest(TokenKind operation, ExpressionResult left, ExpressionResult right)
    {
        if (left.Comparison is not { } first || right.Comparison is not { } second || !first.First.Type.IsSameAs(second.First.Type))
        {
            return null;
        }

        // The number goes on the left of both.
        if (!KeptElements.IsSame(first.Left, second.Left))
        {
            (first, second) = KeptElements.IsSame(first.Left, second.Right) ? (first, second.Mirrored())
                : KeptElements.IsSame(first.Right, second.Left) ? (first.Mirrored(), second)
                : (first.Mirrored(), second.Mirrored());
            if (!KeptElements.IsSame(first.Left, second.Left))
            {
                return null;
            }
        }

        var isInside = operation == TokenKind.AmpersandAmpersand;
        var (firstOperation, secondOperation) = isInside ? (first.Operation, second.Operation) : (Opposite(first.Operation), Opposite(second.Operation));
        var startsFirst = firstOperation is TokenKind.Greater or TokenKind.GreaterOrEqual;
        var (start, startOperation, end, endOperation) = startsFirst
            ? (first.Second, firstOperation, second, secondOperation)
            : (second.Second, secondOperation, first, firstOperation);
        if (startOperation is not (TokenKind.Greater or TokenKind.GreaterOrEqual) || endOperation is not (TokenKind.Less or TokenKind.LessOrEqual)
            || first.First.IsConstant || first.First.IntConstant is not null
            || !IsAlwaysReady((startsFirst ? first : second).Right, start) || !IsAlwaysReady(end.Right, end.Second)

            // What is known about the second limit supposes the first comparison, which says something about the number.
            || OperationTree.Walk(end.Right).Any(node => node is ExpressionSyntax part && KeptElements.IsSame(part, first.Left)))
        {
            return null;
        }

        // A fixed end is the last number of the range, and a variable one can be the number after it.
        var (known, to) = (RangeOf(start), RangeOf(end.Second));
        var isFixed = to.Min == to.Max;
        var isInclusive = endOperation == TokenKind.LessOrEqual;
        var from = (Int128)known.Min + (startOperation == TokenKind.Greater ? 1 : 0);
        if (known.Min != known.Max || from == long.MinValue || to.Min < from + (isFixed && !isInclusive ? 1 : 0))
        {
            return null;
        }

        var isInt = start.Type.IsSameAs(VelaType.Int);
        var (unsigned, suffix) = isInt ? ("uint", "u") : ("ulong", "UL");
        var shift = (from < 0 ? "+ " : "- ") + Int128.Abs(from).ToString(CultureInfo.InvariantCulture) + (isInt ? string.Empty : "L");
        var number = Distance(first.First.Code);
        var limit = isFixed ? (to.Min - from - (isInclusive ? 0 : 1)).ToString(CultureInfo.InvariantCulture) + suffix : Distance(end.Second.Code);
        var (symbol, name) = (isInside, isInclusive || isFixed) switch
        {
            (true, true) => ("<=", "LessOrEqual"),
            (true, false) => ("<", "Less"),
            (false, true) => (">", "Greater"),
            (false, false) => (">=", "GreaterOrEqual")
        };
        return new ExpressionResult(VelaType.Bool, $"{number} {symbol} {limit}")
        {
            Sign = isInt ? () => $"VelaBranchless.{name}({number}, {limit})"
                : left.Sign is { } one && right.Sign is { } other && SyntaxShape.CanAlwaysRun(second.Left) ? () => $"({one()} {(isInside ? "&" : "|")} {other()})"
                : null
        };

        // The subtraction can overflow, which gives the right distance without sign.
        string Distance(string code) => from == 0 ? $"({unsigned}){code}" : $"({unsigned})({code} {shift})";
    }

    /// <summary>Whether a limit is a literal, a variable, a field or a length, which can be read in any order and cannot fail.</summary>
    private static bool IsAlwaysReady(ExpressionSyntax syntax, ExpressionResult value) => IsPlain(syntax)
        && PureOf(value) is { Checks: 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false };

    private static bool IsPlain(ExpressionSyntax syntax) => syntax switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax => true,
        ParenthesizedExpressionSyntax group => IsPlain(group.Expression),
        UnaryExpressionSyntax unary => IsPlain(unary.Operand),
        MemberAccessExpressionSyntax member => IsPlain(member.Receiver),
        _ => false
    };
}
