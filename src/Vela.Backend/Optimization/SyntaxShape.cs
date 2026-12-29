using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>Recognizes the expressions that the optimizations of conditions and values look for.</summary>
internal static class SyntaxShape
{
    /// <summary>
    /// Returns the number whose parity a condition tests, as <c>n % 2 == 0</c> and <c>(n &amp; 1) == 1</c> do, and whether the
    /// condition is true for the odd ones.
    /// </summary>
    internal static (ExpressionSyntax Number, bool IsOdd)? ParityOf(ExpressionSyntax condition)
    {
        if (Unwrap(condition) is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.EqualsEquals or TokenKind.BangEquals } test
            || Unwrap(test.Left) is not BinaryExpressionSyntax part)
        {
            return null;
        }

        // The remainder of a negative odd number is -1, so only its comparison with zero tests the parity.
        var isEqual = test.OperatorToken.Kind == TokenKind.EqualsEquals;
        return part.OperatorToken.Kind switch
        {
            TokenKind.Percent when IsLiteral(part.Right, 2) && IsLiteral(test.Right, 0) => (part.Left, !isEqual),
            TokenKind.Ampersand when IsLiteral(part.Right, 1) && IsLiteral(test.Right, 0) => (part.Left, !isEqual),
            TokenKind.Ampersand when IsLiteral(part.Right, 1) && IsLiteral(test.Right, 1) => (part.Left, isEqual),
            _ => null
        };
    }

    /// <summary>Whether a condition only compares variables, literals and lengths, so it can run when a program would skip it.</summary>
    internal static bool CanAlwaysRun(ExpressionSyntax condition) => OperationTree.Walk(condition).All(static node => node switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or ParenthesizedExpressionSyntax => true,
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax, Member.Text: "count" or "length" } => true,
        UnaryExpressionSyntax unary => unary.OperatorToken.Kind == TokenKind.Bang,
        BinaryExpressionSyntax binary => IsComparison(binary.OperatorToken.Kind) || binary.OperatorToken.Kind is TokenKind.AmpersandAmpersand or TokenKind.PipePipe,
        _ => false
    });

    internal static bool IsComparison(TokenKind operation) => operation is TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual
        or TokenKind.EqualsEquals or TokenKind.BangEquals;

    internal static bool IsLiteral(ExpressionSyntax expression, long number) =>
        Unwrap(expression) is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } && value == number;

    internal static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax group)
        {
            expression = group.Expression;
        }

        return expression;
    }

    /// <summary>
    /// Whether a condition compares two elements at a short fixed distance, as <c>items[child + 1] &gt; items[child]</c> does.
    /// That is how a program chooses between two neighbours, and both are in memory at the same time.
    /// </summary>
    internal static bool ComparesNeighbours(ExpressionSyntax condition) =>
        Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual } comparison
        && Unwrap(comparison.Left) is IndexExpressionSyntax left && Unwrap(comparison.Right) is IndexExpressionSyntax right
        && KeptElements.IsSame(left.Receiver, right.Receiver) && KeptElements.IsSame(BaseOf(left.Index), BaseOf(right.Index));

    /// <summary>Returns an index without the literal that it adds or subtracts.</summary>
    private static ExpressionSyntax BaseOf(ExpressionSyntax index) =>
        Unwrap(index) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum
        && Unwrap(sum.Right) is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long and <= KeptElements.MaximumOffset } } ? sum.Left : index;
}
