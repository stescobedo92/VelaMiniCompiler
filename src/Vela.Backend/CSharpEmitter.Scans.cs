using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the code that skips several elements at once before a loop that only moves an index over them, such as
/// <c>while a[i] &lt; pivot { i += 1; }</c>, for the second version of the loop around it.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // See GuessedPlace. Two scans that end after a few elements gain nothing under this number.
    private const int ScanCost = 20;

    // Sorting the same few numbers again and again is twice as fast with jumps, because the processor learns all of them.
    private const int LeastScanned = 256;

    /// <summary>A comparison of the element under an index with a value that does not change.</summary>
    /// <param name="Items">The elements.</param>
    /// <param name="Type">The C# type of an element.</param>
    /// <param name="Test">The name of the comparison in the runtime.</param>
    /// <param name="Value">The code of the value, which can run at any time.</param>
    private sealed record ScanTest(string Items, string Type, string Test, string Value);

    /// <summary>
    /// Returns the place of a loop in the one around it when it moves an index over elements, or null when it does something else.
    /// The normal loop stays after the new code, which only skips elements for which the condition is true.
    /// </summary>
    private GuessedPlace? ScanPlace(HirWhile loop, string condition, Scope scope)
    {
        if (_loopDepth == 0 || !CanHaveVersions()
            || loop.Body.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } step }]
            || StepOf(step) is not { } direction || direction is not (1 or -1)
            || !scope.TryLookup(target.Identifier.Text, out var index) || !index.Mutable || !index.Type.IsSameAs(VelaType.Int))
        {
            return null;
        }

        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            ScanTest? test = null;
            string? limit = null;
            foreach (var part in Operands(loop.Condition, TokenKind.AmpersandAmpersand))
            {
                if (limit is null && LimitOf(part, index, direction, scope) is { } bound)
                {
                    limit = bound;
                }
                else if (test is null && ScanTestOf(part, index, scope) is { } comparison)
                {
                    test = comparison;
                }
                else
                {
                    return null;
                }
            }

            if (test is null)
            {
                return null;
            }

            limit ??= direction > 0 ? "int.MaxValue" : "0";
            var normal = $"while ({condition})";
            var call = $"{index.CSharpCode} = VelaScan.{(direction > 0 ? "Up" : "Down")}<{test.Type}, VelaScan.{test.Test}>({test.Items}, {index.CSharpCode}, {limit}, {test.Value}, ref ";
            return new GuessedPlace(normal, ScanCost, LeastScanned, (forecast, place) => $"{call}{forecast}, {place.ToString(CultureInfo.InvariantCulture)});{Environment.NewLine}{normal}");
        }
        finally
        {
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Returns the number that an assignment adds to its variable, or null when it does something else.</summary>
    private static long? StepOf(AssignmentExpressionSyntax assignment)
    {
        var (operation, change) = assignment.IsCompound ? (assignment.BinaryOperatorKind, assignment.Value)
            : SumOf(assignment) is { } sum ? (sum.OperatorToken.Kind, sum.Right)
            : default;
        return change is not LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } ? null : operation switch
        {
            TokenKind.Plus => value,
            TokenKind.Minus => -value,
            _ => null
        };
    }

    /// <summary>Returns the operands of a chain of <c>&amp;&amp;</c> or <c>||</c>, in their order.</summary>
    private static IEnumerable<ExpressionSyntax> Operands(ExpressionSyntax chain, TokenKind operation)
    {
        var pending = new Stack<ExpressionSyntax>();
        pending.Push(chain);
        while (pending.TryPop(out var next))
        {
            next = Unwrap(next);
            if (next is BinaryExpressionSyntax both && both.OperatorToken.Kind == operation)
            {
                pending.Push(both.Right);
                pending.Push(both.Left);
            }
            else
            {
                yield return next;
            }
        }
    }

    /// <summary>
    /// Returns the index where a condition such as <c>i &lt; n</c> stops a loop that goes up, or the last index that one such as
    /// <c>i &gt;= 0</c> lets a loop that goes down reach. Returns null when the condition is something else.
    /// </summary>
    private string? LimitOf(ExpressionSyntax condition, VariableSymbol index, long direction, Scope scope)
    {
        if (condition is not BinaryExpressionSyntax comparison)
        {
            return null;
        }

        var isLeft = IsName(comparison.Left, index);
        if (!isLeft && !IsName(comparison.Right, index))
        {
            return null;
        }

        var operation = isLeft ? comparison.OperatorToken.Kind : Mirror(comparison.OperatorToken.Kind);
        var (outside, inside) = direction > 0 ? (TokenKind.Less, TokenKind.LessOrEqual) : (TokenKind.GreaterOrEqual, TokenKind.Greater);
        return (operation == outside || operation == inside) && FixedValue(isLeft ? comparison.Right : comparison.Left, index, VelaType.Int, scope) is { } limit
            ? operation == outside ? limit : $"VelaScan.After({limit})"
            : null;
    }

    /// <summary>Returns the comparison that a condition makes with the element under an index, or null when it makes another one.</summary>
    private ScanTest? ScanTestOf(ExpressionSyntax condition, VariableSymbol index, Scope scope)
    {
        var isNegated = false;
        while (condition is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } negation)
        {
            isNegated = !isNegated;
            condition = Unwrap(negation.Operand);
        }

        if (ElementUnder(condition, index, scope) is { } flag)
        {
            return flag.Element.IsSameAs(VelaType.Bool) ? new ScanTest($"VelaScan.Flags({flag.Items})", "byte", isNegated ? "Equal" : "Different", "0") : null;
        }

        if (isNegated || condition is not BinaryExpressionSyntax comparison)
        {
            return null;
        }

        var left = ElementUnder(Unwrap(comparison.Left), index, scope);
        if ((left ?? ElementUnder(Unwrap(comparison.Right), index, scope)) is not { } element || !element.Element.IsNumeric || element.Element.Name is "Double" or "Float"
            || FixedValue(left is null ? comparison.Left : comparison.Right, index, element.Element, scope) is not { } value)
        {
            return null;
        }

        var test = (left is null ? Mirror(comparison.OperatorToken.Kind) : comparison.OperatorToken.Kind) switch
        {
            TokenKind.Less => "Less",
            TokenKind.LessOrEqual => "LessOrEqual",
            TokenKind.Greater => "Greater",
            TokenKind.GreaterOrEqual => "GreaterOrEqual",
            TokenKind.EqualsEquals => "Equal",
            TokenKind.BangEquals => "Different",
            _ => null
        };
        return test is null ? null : new ScanTest(element.Items, CSharpType(element.Element), test, value);
    }

    /// <summary>Returns the elements of <c>items[index]</c>, or null when the expression is something else.</summary>
    private static (string Items, VelaType Element, bool IsArray)? ElementUnder(ExpressionSyntax expression, VariableSymbol index, Scope scope) =>
        expression is IndexExpressionSyntax read && IsName(read.Index, index) ? NumbersOf(read.Receiver, scope) : null;

    /// <summary>
    /// Returns the elements of an array or a list that a variable has, when they are numbers that one instruction compares, or
    /// Bool. Returns null for any other expression.
    /// </summary>
    private static (string Items, VelaType Element, bool IsArray)? NumbersOf(ExpressionSyntax collection, Scope scope)
    {
        if (collection is not NameExpressionSyntax name || !scope.TryLookup(name.Identifier.Text, out var variable)
            || variable is not { Value: null, View: null, Place: ListPlace.Own, IsSpan: false, Type.TypeArguments: [var element] }
            || !(element.IsSameAs(VelaType.Bool) || (element.IsNumeric && !element.IsSameAs(VelaType.Decimal))))
        {
            return null;
        }

        return variable.Type.Name switch
        {
            "Array" when variable.Items is { } items => (items, element, true),
            "List" => (variable.CSharpCode + ".Items", element, false),
            _ => null
        };
    }

    /// <summary>
    /// Returns the code of a value that has a type, or can become it exactly, and that is the same in every iteration of a loop
    /// that only changes an index. It can run at any time, because it does nothing else and cannot fail.
    /// </summary>
    private string? FixedValue(ExpressionSyntax expression, VariableSymbol index, VelaType type, Scope scope)
    {
        if (OperationTree.Walk(expression).Any(node => node is NameExpressionSyntax name && name.Identifier.Text == index.Name))
        {
            return null;
        }

        var value = EmitExpression(expression, scope);
        if (!value.Type.IsSameAs(type) && (!value.Type.IsNumeric || !NumericSemantics.Promote(_diagnostics, type, value.Type, expression.Span).IsSameAs(type)))
        {
            return null;
        }

        return FreeCode(ConvertNumeric(type, value, expression));
    }

    private static bool IsName(ExpressionSyntax expression, VariableSymbol variable) =>
        Unwrap(expression) is NameExpressionSyntax name && name.Identifier.Text == variable.Name;
}
