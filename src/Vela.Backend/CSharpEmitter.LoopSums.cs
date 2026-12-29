using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Proves that a sum such as <c>total += Long(price)</c> never overflows. A loop over a collection has at most 2³¹ - 1
/// iterations, so a variable that only changes there, and by small numbers, cannot leave its type.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // More iterations than this prove nothing, not even with changes of one, and their product would not fit in 128 bits.
    private static readonly Int128 MaximumIterations = (Int128)1 << 62;

    // So few iterations take less time than their result takes to reach the next iteration of the loop around them.
    private const int MaximumSharedIterations = 4;

    // The loops around the statement that is being written.
    private readonly Stack<LoopFlow> _loops = new();

    // The sums of the loops around the statement that is being written.
    private Dictionary<VariableSymbol, LoopSum>? _loopSums;

    // The operation of the sum that is being written.
    private (BinaryExpressionSyntax Node, VelaType Type, LoopSum Sum)? _loopSum;

    // The values that the lambda that is being written returns, or null before its first return.
    private ValueRange? _returned;

    /// <summary>A variable that one statement changes, by adding or subtracting.</summary>
    /// <param name="Start">The values of the variable before the loop.</param>
    /// <param name="Iterations">How many times the statement can run.</param>
    private sealed record LoopSum(ValueRange Start, Int128 Iterations)
    {
        /// <summary>Gets or sets the values that the variable can have after any number of iterations, when they are proven.</summary>
        public ValueRange? After { get; set; }

        /// <summary>Gets or sets whether the statement was written with its check, because the variable can have any value.</summary>
        public bool IsChecked { get; set; }

        /// <summary>Returns the same sum in a loop inside this one, or null when it runs too many times to prove anything.</summary>
        public LoopSum? Inside(Int128 iterations) =>
            iterations > 0 && iterations <= MaximumIterations / Iterations ? new LoopSum(Start, Iterations * iterations) : null;

        /// <summary>Returns the values that the variable can have when the statement runs.</summary>
        public ValueRange? Before(TokenKind operation, ValueRange change)
        {
            var (least, most) = operation == TokenKind.Plus ? ((Int128)change.Min, (Int128)change.Max) : (-(Int128)change.Max, -(Int128)change.Min);
            var min = Start.Min + ((Iterations - 1) * Int128.Min(least, 0));
            var max = Start.Max + ((Iterations - 1) * Int128.Max(most, 0));
            return min >= long.MinValue && max <= long.MaxValue ? new ValueRange((long)min, (long)max) : null;
        }
    }

    /// <summary>
    /// Starts a loop: discards what is known about the variables that it changes, and finds the sums that it makes. Returns
    /// the sums of the loops around it, which the caller restores when the loop ends.
    /// </summary>
    /// <param name="before">
    /// The scope of the loop itself. What the scope of its body knows, such as that the start comes before the end, is false after
    /// a loop without iterations.
    /// </param>
    /// <param name="body">The scope of the body.</param>
    /// <param name="iterations">The most iterations that the loop can have, or null when nothing limits them.</param>
    private Dictionary<VariableSymbol, LoopSum>? EnterLoop(StatementSyntax loop, Scope before, Scope body, Int128? iterations)
    {
        var outer = _loopSums;

        // A short loop is a part of the one around it.
        _loops.Push(iterations <= MaximumSharedIterations && _loops.TryPeek(out var around) ? around : new LoopFlow(loop, IsConversion));
        _loopSums = iterations is { } count ? SumsOf(loop, before, count) : null;
        ForgetAssigned(loop, body);
        return outer;
    }

    /// <summary>Ends a loop, after which the variables of its sums still are inside their limits.</summary>
    private void LeaveLoop(Dictionary<VariableSymbol, LoopSum>? outer, Scope scope)
    {
        foreach (var (variable, sum) in _loopSums ?? [])
        {
            if (outer is not null && outer.TryGetValue(variable, out var around))
            {
                (around.After, around.IsChecked) = (sum.After, around.IsChecked || sum.IsChecked);
            }
            else if (sum is { IsChecked: false, After: { } after })
            {
                scope.SetFact(variable, after);
            }
        }

        _loopSums = outer;
        _ = _loops.Pop();
    }

    private Dictionary<VariableSymbol, LoopSum>? SumsOf(StatementSyntax loop, Scope scope, Int128 iterations)
    {
        if (!_optimize || _hasClosures || (_loopSums is null && !scope.HasFacts))
        {
            return null;
        }

        Dictionary<VariableSymbol, LoopSum>? sums = null;
        HashSet<VariableSymbol>? changed = null;
        foreach (var node in OperationTree.Walk(loop))
        {
            if (node is not AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment
                || !scope.TryLookup(target.Identifier.Text, out var variable) || !HasRange(variable.Type))
            {
                continue;
            }

            if (!(changed ??= new(ReferenceEqualityComparer.Instance)).Add(variable))
            {
                // Two statements change it, and the limit of each one depends on the other.
                _ = sums?.Remove(variable);
                continue;
            }

            if (!(assignment.IsCompound ? assignment.BinaryOperatorKind is TokenKind.Plus or TokenKind.Minus : SumOf(assignment) is not null))
            {
                continue;
            }

            // Inside another loop, the variable starts where the outer one began and changes in every iteration of both.
            var sum = _loopSums is not null && _loopSums.TryGetValue(variable, out var known) ? known.Inside(iterations)
                : scope.TryGetFact(variable, out var start) ? new LoopSum(start, 1).Inside(iterations)
                : null;
            if (sum is not null)
            {
                (sums ??= new(ReferenceEqualityComparer.Instance))[variable] = sum;
            }
        }

        return sums;
    }

    /// <summary>Returns the most iterations of a loop over a value, or null when it does not have its elements in memory.</summary>
    private static Int128? IterationsOver(VelaType type) => IsBuiltInCollection(type) || type.IsSameAs(VelaType.Text) ? int.MaxValue : null;

    /// <summary>Returns the most iterations of a loop over numbers. Each one has a different number.</summary>
    private static Int128 IterationsOver(ValueRange numbers) => (Int128)numbers.Max - numbers.Min + 1;

    /// <summary>Returns the operation of <c>total = total + value</c>, or null when an assignment does something else.</summary>
    private static BinaryExpressionSyntax? SumOf(AssignmentExpressionSyntax assignment) =>
        assignment is { Target: NameExpressionSyntax target, Value: BinaryExpressionSyntax { Left: NameExpressionSyntax left, OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum }
            && left.Identifier.Text == target.Identifier.Text ? sum : null;

    /// <summary>Remembers the operation of an assignment that is the sum of a loop.</summary>
    private void BeginLoopSum(AssignmentExpressionSyntax assignment, Scope scope) =>
        _loopSum = _loopSums is not null && SumOf(assignment) is { Left: NameExpressionSyntax name } operation && scope.TryLookup(name.Identifier.Text, out var variable)
            && _loopSums.TryGetValue(variable, out var sum) ? (operation, variable.Type, sum) : null;

    /// <summary>Emits an arithmetic operation, and skips the check of a sum that cannot overflow.</summary>
    private ExpressionResult EmitSum(BinaryExpressionSyntax binary, VelaType type, ExpressionResult left, ExpressionResult right, Range leftNames, Range rightNames)
    {
        if (_loopSum is not { } current || !ReferenceEquals(current.Node, binary) || !current.Type.IsSameAs(type))
        {
            return EmitArithmetic(binary, type, left, right, leftNames, rightNames);
        }

        _loopSum = null;
        var operation = binary.OperatorToken.Kind;
        if (current.Sum.Before(operation, RangeOf(right)) is { } before && ValueRange.Apply(operation, before, RangeOf(right)) is { } after && after.IsInside(FullRange(type)))
        {
            current.Sum.After = after.Union(current.Sum.Start);
            return EmitArithmetic(binary, type, left with { Range = before }, right, leftNames, rightNames);
        }

        current.Sum.IsChecked = true;
        var result = EmitArithmetic(binary, type, left, right, leftNames, rightNames);
        if (right.SmallWhen is not { } condition || current.Sum.Before(operation, ValueRange.Int) is not { } small
            || ValueRange.Apply(operation, small, ValueRange.Int) is not { } exact || !exact.IsInside(FullRange(type)))
        {
            return result;
        }

        // .NET compiles a copy of the function for each function value, and keeps only one of the two.
        return new ExpressionResult(type, $"({condition} ? {left.Code} {binary.OperatorToken.Text} {right.Code} : {result.Code})");
    }

    /// <summary>Records one of the values that a lambda returns.</summary>
    private void RecordReturn(ExpressionResult value)
    {
        if (HasRange(value.Type))
        {
            var range = RangeOf(value);
            _returned = _returned?.Union(range) ?? range;
        }
        else
        {
            _returned = ValueRange.Long;
        }
    }
}
