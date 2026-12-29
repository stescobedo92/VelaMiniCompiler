using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a short branch that depends on the data without a jump. <c>if x &gt; limit { count += 1; }</c> adds the result of the
/// condition, and <c>if n % 2 == 0 { n = n / 2; } else { n = n - 1; }</c> computes both values and keeps one. The checks do
/// not change: a sum that does not run adds zero, which never overflows, and an operation that can fail and does not run has
/// zeros as operands.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // The most sums in the two sides of a branch. The processor computes all of them in every iteration.
    private const int MaximumFlatSums = 2;

    // The most operations of the values of a branch, together.
    private const int MaximumFlatOperations = 4;

    // The most comparisons that run together. A program with jumps stops at the first one that decides.
    private const int MaximumFlatComparisons = 4;

    // The most loops around a branch. Each one takes the time of reading all that it has inside to know what depends on what.
    private const int MaximumFlatDepth = 8;

    /// <summary>A statement such as <c>x += value</c>, or <c>x = value</c> when it has no operator.</summary>
    private sealed record BranchAssignment(AssignmentExpressionSyntax Syntax, NameExpressionSyntax Target, SyntaxToken? Operator, ExpressionSyntax Value);

    /// <summary>A number that a branch uses.</summary>
    /// <param name="Code">The code, which cannot fail when the branch does not run.</param>
    /// <param name="IsZeroOutside">Whether the code gives zero when the branch does not run.</param>
    private sealed record BranchValue(VelaType Type, string Code, ValueRange Range, bool IsZeroOutside = false);

    /// <summary>The code of the numbers that a condition becomes.</summary>
    /// <param name="One">1 or 0, as an Int.</param>
    /// <param name="All">-1 or 0, as a Long.</param>
    private readonly record struct BranchCondition(string One, string All);

    /// <summary>What the condition of a branch says about the values that the branch computes.</summary>
    /// <param name="Reads">The elements and fields that the condition reads whenever it runs, so reading them again cannot fail.</param>
    /// <param name="Even">The variable that is even when the branch runs, whose half is exact.</param>
    private readonly record struct BranchFacts(List<ExpressionSyntax> Reads, string? Even);

    private bool TryEmitFlatBranch(HirBranch conditional, Scope scope)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _loopDepth == 0 || conditional.Chained || _loops.Count > MaximumFlatDepth || !_loops.TryPeek(out var flow)
            || AssignmentsOf(conditional.Then, scope) is not { } whenTrue
            || (conditional.Otherwise is { } otherwise ? AssignmentsOf(otherwise, scope) : []) is not { } whenFalse
            || whenTrue.Count + whenFalse.Count > MaximumFlatSums
            || OperationTree.Walk(conditional.Condition).Any(static node => node is AssignmentExpressionSyntax or AwaitExpressionSyntax or LambdaExpressionSyntax))
        {
            return false;
        }

        // The normal statement reports what is wrong in a condition, which the code without a jump would not see.
        var test = Examine(() => EmitExpression(conditional.Condition, scope));
        if (test?.Type.IsSameAs(VelaType.Bool) != true)
        {
            return false;
        }

        // Two variables that take values are not a choice, and one value alone would have to read the variable that it replaces.
        // In a choice, 'x += value' computes 'x + value'.
        List<BranchAssignment> assignments = [.. whenTrue, .. whenFalse];
        var isChoice = assignments.Exists(static assignment => assignment.Operator is null);
        if ((isChoice && !(whenTrue is [var one] && whenFalse is [var other] && one.Target.Identifier.Text == other.Target.Identifier.Text))
            || assignments.Sum(assignment => OperationsOf(assignment.Value) + (isChoice && assignment.Operator is not null ? 1 : 0)) > MaximumFlatOperations
            || SplitCondition(conditional, test.Sign is not null, flow, scope) is not var (guard, condition)
            || flow.IsUnknown || flow.IsSteady(condition))
        {
            return false;
        }

        // A loop that has tested its indexes before moves its counters on its own, where it finds their assignments.
        if (_linearLoop is { } linear && assignments.Exists(assignment => linear.Changes.ContainsKey(assignment.Syntax)))
        {
            return false;
        }

        // A later iteration waits for the values to test its own condition. That only pays off when nobody can guess the
        // condition and the values are quick to compute. A variable that the loop only moves by steps goes towards the largest
        // of its neighbours, and it goes the same way for a long time.
        var isWaiting = flow.DependsOn(condition, [.. assignments.Select(static assignment => assignment.Target.Identifier.Text)], IsObject);
        var isWalk = !isChoice && assignments.TrueForAll(assignment => flow.IsFixed(assignment.Target));
        if (isWaiting && ((SyntaxShape.ParityOf(condition) is null && (isWalk || !SyntaxShape.ComparesNeighbours(condition))) || assignments.Exists(static assignment => HasProduct(assignment.Value))))
        {
            return false;
        }

        var facts = new BranchFacts(ReadsOf(guard, condition), null);
        var guarded = new Scope(scope);
        if (guard is not null)
        {
            Assume(guard, true, guarded);
        }

        // A function has jumps of its own, unless its code takes the place of the call.
        if (OperationTree.Walk(condition).Any(node => node is CallExpressionSyntax call && !IsConversion(call)
            && Examine(() => EmitExpression(call, guarded)) is not ({ IsExpanded: true } or { Pure: not null })))
        {
            return false;
        }

        // The processor skips the values with the jump, so an object that nobody has read yet would have to come from memory.
        if (!assignments.TrueForAll(assignment => IsNear(assignment.Value, facts.Reads, flow, guarded)))
        {
            return false;
        }

        // The values come first, because a branch with one that can fail keeps its jump.
        var mask = "__velaMask" + _valueIdentifier++.ToString(CultureInfo.InvariantCulture);
        if (Examine(() => isChoice
            ? ChosenValuesOf(condition, whenTrue[0], whenFalse[0], mask, facts, guarded)
            : ValuesOf(condition, assignments, whenTrue.Count, facts, guarded)) is not { } values
            || (isWaiting && values.Exists(static value => value.IsZeroOutside)))
        {
            return false;
        }

        Decision(conditional.Syntax, true, "Replaced a jump that depends on the data with arithmetic");
        if (guard is not null)
        {
            var before = EmitExpression(guard, scope);
            EnsureAssignable(VelaType.Bool, before.Type, guard.Span);
            _writer.WriteLine($"if ({before.Code})");
        }

        // The braces are also for an 'else' before the statement.
        _writer.WriteLine("{");
        _writer.Indent();
        var number = EmitFlatCondition(condition, guarded);
        if (isChoice || values.Count > 1)
        {
            _writer.WriteLine($"long {mask} = {number.All};");
        }

        if (isChoice)
        {
            WriteChoice(whenTrue[0], values, mask, scope);
        }
        else
        {
            for (var index = 0; index < values.Count; index++)
            {
                var isTrue = index < whenTrue.Count;
                var factor = values.Count == 1 ? number
                    : isTrue ? new BranchCondition($"(int)(-{mask})", mask)
                    : new BranchCondition($"(int)({mask} + 1)", $"~{mask}");
                WriteFlatSum(isTrue ? whenTrue[index] : whenFalse[index - whenTrue.Count], values[index], factor, condition, isTrue, guarded, scope);
            }
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        return true;

        bool IsObject(string name) => name == "self"
            || (scope.TryLookup(name, out var variable) && !(variable.Type.IsNumeric || variable.Type.Name is "Bool" or "Text" || IsValueRecord(variable.Type)));
    }

    /// <summary>
    /// Returns the condition that becomes a number, and the ones before it that keep their jump, because they decide whether
    /// the last one can run or because the processor guesses them. Returns null when a condition cannot be a number.
    /// </summary>
    /// <param name="canAllRun">Whether all the conditions can run, because none of them can fail.</param>
    private (ExpressionSyntax? Guard, ExpressionSyntax Condition)? SplitCondition(HirBranch conditional, bool canAllRun, LoopFlow flow, Scope scope)
    {
        var condition = Unwrap(conditional.Condition);
        if (condition is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } both)
        {
            return (null, condition);
        }

        var isSplit = both.OperatorToken.Kind == TokenKind.AmpersandAmpersand && conditional.Otherwise is null;
        if (canAllRun && !(isSplit && flow.IsSteady(both.Left))
            && OperationTree.Walk(condition).Count(static node => node is BinaryExpressionSyntax binary && SyntaxShape.IsComparison(binary.OperatorToken.Kind)) <= MaximumFlatComparisons
            && ReadsNear(condition, [], flow, scope))
        {
            return (null, condition);
        }

        var last = Unwrap(both.Right);
        return isSplit && last is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } ? (both.Left, last) : null;
    }

    /// <summary>Looks at the code of some expressions without writing it. Returns null when they are wrong, which the normal statement reports.</summary>
    private T? Examine<T>(Func<T?> look)
        where T : class
    {
        var start = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var result = look();
            return _diagnostics.Items.Count == diagnostics ? result : null;
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
            _writer.Truncate(start);
            _diagnostics.Truncate(diagnostics);
        }
    }

    /// <summary>Returns the statements of a block that only assigns to variables of whole numbers, or null for any other block.</summary>
    private static List<BranchAssignment>? AssignmentsOf(BlockSyntax block, Scope scope)
    {
        if (block.Statements.Count is 0 or > MaximumFlatSums)
        {
            return null;
        }

        var assignments = new List<BranchAssignment>();
        foreach (var statement in block.Statements)
        {
            if (statement is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment }
                || !scope.TryLookup(target.Identifier.Text, out var variable) || variable is not { Mutable: true, Kind: BindingKind.Local } || !HasRange(variable.Type))
            {
                return null;
            }

            if (assignment.IsCompound)
            {
                if (assignment.BinaryOperatorKind is not (TokenKind.Plus or TokenKind.Minus))
                {
                    return null;
                }

                assignments.Add(new BranchAssignment(
                    assignment, target, new SyntaxToken(assignment.BinaryOperatorKind, assignment.EqualsToken.Span, assignment.EqualsToken.Text[..^1]), assignment.Value));
            }
            else
            {
                var sum = SumOf(assignment);
                assignments.Add(new BranchAssignment(assignment, target, sum?.OperatorToken, sum?.Right ?? assignment.Value));
            }
        }

        return assignments;
    }

    /// <summary>
    /// Returns the elements and fields that the conditions have read when the last one ends, so that reading them again cannot
    /// fail. A call could remove elements from a list, so conditions that call have none.
    /// </summary>
    private static List<ExpressionSyntax> ReadsOf(ExpressionSyntax? guard, ExpressionSyntax condition)
    {
        var reads = new List<ExpressionSyntax>();
        for (; guard is not null; guard = Unwrap(guard) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand } both ? both.Left : null)
        {
            // All the conditions of a guard run before what it protects.
            if (!AddReads(Unwrap(guard) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand } pair ? pair.Right : guard, reads))
            {
                return [];
            }
        }

        return AddReads(condition, reads) ? reads : [];
    }

    /// <summary>Adds what an expression always reads. Returns false when it could change something.</summary>
    private static bool AddReads(ExpressionSyntax expression, List<ExpressionSyntax> reads)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax or NameExpressionSyntax:
                return true;
            case ParenthesizedExpressionSyntax group:
                return AddReads(group.Expression, reads);
            case UnaryExpressionSyntax unary:
                return AddReads(unary.Operand, reads);
            case MemberAccessExpressionSyntax member:
                reads.Add(member);
                return AddReads(member.Receiver, reads);
            case IndexExpressionSyntax index:
                reads.Add(index);
                return AddReads(index.Receiver, reads) && AddReads(index.Index, reads);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } both:
                // The second operand does not always run.
                return AddReads(both.Left, reads) && AddReads(both.Right, []);
            case BinaryExpressionSyntax binary:
                return AddReads(binary.Left, reads) && AddReads(binary.Right, reads);
            case CallExpressionSyntax call when IsConversion(call):
                return AddReads(call.Arguments[0].Expression, reads);
            default:
                return false;
        }
    }

    /// <summary>Whether each condition only needs what is near when the ones before it have run, so running all of them costs little.</summary>
    private bool ReadsNear(ExpressionSyntax condition, List<ExpressionSyntax> reads, LoopFlow flow, Scope scope)
    {
        condition = Unwrap(condition);
        return condition is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } both
            ? ReadsNear(both.Left, reads, flow, scope) && IsNear(both.Right, reads, flow, scope) && ReadsNear(both.Right, reads, flow, scope)
            : AddReads(condition, reads);
    }

    /// <summary>
    /// Whether an expression only reads variables, elements that the condition has already read, and fields of its objects or of
    /// objects that the loop does not change. Any other object can be far away in memory, and waiting for it costs more than a
    /// wrong guess of the processor.
    /// </summary>
    private bool IsNear(ExpressionSyntax expression, List<ExpressionSyntax> reads, LoopFlow flow, Scope scope)
    {
        return expression switch
        {
            LiteralExpressionSyntax or NameExpressionSyntax => true,
            ParenthesizedExpressionSyntax group => IsNear(group.Expression, reads, flow, scope),
            UnaryExpressionSyntax unary => IsNear(unary.Operand, reads, flow, scope),
            BinaryExpressionSyntax binary => IsNear(binary.Left, reads, flow, scope) && IsNear(binary.Right, reads, flow, scope),
            MemberAccessExpressionSyntax member => IsNear(member.Receiver, reads, flow, scope)
                && (IsKnownObject(member.Receiver) || (Examine(() => EmitExpression(member.Receiver, scope)) is { } record && IsValueRecord(record.Type))),
            IndexExpressionSyntax index => reads.Exists(read => KeptElements.IsSame(read, index)),
            CallExpressionSyntax call => (IsConversion(call) || call.Callee is NameExpressionSyntax)
                && call.Arguments.All(argument => IsNear(argument.Expression, reads, flow, scope) && Examine(() => EmitExpression(argument.Expression, scope))?.Type.IsNumeric == true),
            _ => false
        };

        bool IsKnownObject(ExpressionSyntax target) => flow.IsFixed(target)
            || reads.Exists(read => KeptElements.IsSame(target, read is IndexExpressionSyntax element ? element.Receiver : ((MemberAccessExpressionSyntax)read).Receiver));
    }

    private static bool IsConversion(CallExpressionSyntax call) =>
        call is { Callee: NameExpressionSyntax name, TypeArguments.Count: 0, Arguments: [{ IsNamed: false }] } && TryGetNumericType(name.Identifier.Text, out _);

    /// <summary>Returns what each statement adds, or null when computing one of them could fail or do something else.</summary>
    /// <param name="whenTrue">How many of the assignments run when the condition is true. The others run when it is false.</param>
    private List<BranchValue>? ValuesOf(ExpressionSyntax condition, List<BranchAssignment> assignments, int whenTrue, BranchFacts facts, Scope scope)
    {
        if (assignments.Count > 1 && assignments.Exists(assignment => ReadsAny(assignment.Value, assignments)))
        {
            return null;
        }

        var values = new List<BranchValue>();
        foreach (var assignment in assignments)
        {
            _ = scope.TryLookup(assignment.Target.Identifier.Text, out var variable);
            var (branch, known) = FactsOf(condition, values.Count < whenTrue, facts, scope);
            if (FlatValueOf(assignment.Value, variable.Type, known, scope, branch) is not { } value || !value.Type.IsSameAs(variable.Type))
            {
                return null;
            }

            values.Add(value);
        }

        return values;
    }

    /// <summary>Whether a value uses a variable that one of the assignments changes.</summary>
    private static bool ReadsAny(ExpressionSyntax value, List<BranchAssignment> assignments) => OperationTree.Walk(value).Any(node =>
        node is NameExpressionSyntax name && assignments.Exists(assignment => assignment.Target.Identifier.Text == name.Identifier.Text));

    /// <summary>
    /// Counts the operations of a value. A division by a number that is not a power of two takes a product and two shifts, and
    /// a division by a variable costs more than the jump that it would replace.
    /// </summary>
    private static int OperationsOf(ExpressionSyntax value) => OperationTree.Walk(value).Sum(static node => node switch
    {
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Slash or TokenKind.Percent } division => Unwrap(division.Right) switch
        {
            LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long number } } => long.IsPow2(number) ? 1 : 3,
            _ => MaximumFlatOperations + 1
        },
        BinaryExpressionSyntax or UnaryExpressionSyntax or CallExpressionSyntax or IndexExpressionSyntax => 1,
        _ => 0
    });

    private static bool HasProduct(ExpressionSyntax value) => OperationTree.Walk(value).Any(static node => node is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Star });

    /// <summary>Returns the two values of a choice, or null when one of them has to keep its jump.</summary>
    private List<BranchValue>? ChosenValuesOf(ExpressionSyntax condition, BranchAssignment whenTrue, BranchAssignment whenFalse, string mask, BranchFacts facts, Scope scope)
    {
        var values = new List<BranchValue>();
        foreach (var (assignment, isTrue) in new[] { (whenTrue, true), (whenFalse, false) })
        {
            _ = scope.TryLookup(assignment.Target.Identifier.Text, out var variable);
            var expression = assignment.Operator is { } sign ? new BinaryExpressionSyntax(assignment.Target, sign, assignment.Value) : assignment.Value;
            var (branch, known) = FactsOf(condition, isTrue, facts, scope);
            if ((FlatValueOf(expression, variable.Type, known, scope, branch) ?? Masked(expression, variable.Type, isTrue ? mask : "~" + mask, known, scope, branch)) is not { } value
                || !value.Type.IsSameAs(variable.Type))
            {
                return null;
            }

            values.Add(value);
        }

        return values;
    }

    /// <summary>Returns what is known in the branch that runs when the condition is <paramref name="isTrue"/>.</summary>
    private (Scope Branch, BranchFacts Facts) FactsOf(ExpressionSyntax condition, bool isTrue, BranchFacts facts, Scope scope)
    {
        var branch = new Scope(scope);
        Assume(condition, isTrue, branch);
        if (SyntaxShape.ParityOf(condition) is not (NameExpressionSyntax number, var isOdd)
            || !branch.TryLookup(number.Identifier.Text, out var variable) || !HasRange(variable.Type) || variable.Kind != BindingKind.Local)
        {
            return (branch, facts);
        }

        if (isOdd != isTrue)
        {
            return (branch, facts with { Even = number.Identifier.Text });
        }

        // The limits of an odd number are odd.
        var range = RangeOf(variable, branch);
        var odd = new ValueRange(range.Min | 1, (range.Max & 1) == 0 && range.Max > long.MinValue ? range.Max - 1 : range.Max);
        if (odd.Min <= odd.Max)
        {
            branch.SetFact(variable, odd);
        }

        return (branch, facts);
    }

    /// <summary>Returns a value whose code can run when the branch does not, or null when it could fail or do something else.</summary>
    /// <param name="expected">The type of the variable that receives it, or null for a part of a value, which keeps its own type.</param>
    /// <param name="always">What is known whether the branch runs or not.</param>
    /// <param name="branch">What is known when the branch runs.</param>
    private BranchValue? FlatValueOf(ExpressionSyntax expression, VelaType? expected, BranchFacts facts, Scope always, Scope branch)
    {
        // A sum that fits when the branch runs does not need a check, and nobody uses its result when the branch does not run.
        // Any other operation, such as a division, must be proved without the condition.
        var isSum = OperationTree.Walk(expression).All(static node => node is LiteralExpressionSyntax or NameExpressionSyntax or ParenthesizedExpressionSyntax
            or BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star });
        var names = new Scope(isSum ? branch : always);
        var result = EmitExpression(WithFacts(expression, facts, names), names, expected);
        if (expected is not null)
        {
            result = Widened(result, expected, expression);
        }

        if (!HasRange(result.Type) || PureOf(result) is not { Checks: 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false } pure)
        {
            return null;
        }

        var range = RangeOf(result);
        return new BranchValue(result.Type, pure.Code, RangeOf(expression, branch) is { } known ? range.Intersect(known) : range);
    }

    /// <summary>Returns an Int as the Long that receives it. Its operations have already run as Int, where they can overflow.</summary>
    private ExpressionResult Widened(ExpressionResult value, VelaType expected, ExpressionSyntax source) =>
        value.Type.IsSameAs(VelaType.Int) && expected.IsSameAs(VelaType.Long) ? ConvertNumeric(expected, value, source) : value;

    /// <summary>Replaces what the condition makes safe or exact with names: the elements that it has read and the half of an even number.</summary>
    private ExpressionSyntax WithFacts(ExpressionSyntax expression, BranchFacts facts, Scope names)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return group with { Expression = WithFacts(group.Expression, facts, names) };
            case UnaryExpressionSyntax unary:
                return unary with { Operand = WithFacts(unary.Operand, facts, names) };
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Slash, Left: NameExpressionSyntax number, Right: LiteralExpressionSyntax } half
                when SyntaxShape.IsLiteral(half.Right, 2) && number.Identifier.Text == facts.Even && names.TryLookup(facts.Even, out var variable) && HasRange(variable.Type):
                // The literal can make the division of an Int a Long.
                var type = EmitExpression(half, names).Type;
                var range = RangeOf(variable, names);
                var code = $"({EmitExpression(number, names).Code} >> 1)";
                return NameValue(new BranchValue(type, type.IsSameAs(variable.Type) ? code : $"((long){code})", new ValueRange(range.Min >> 1, range.Max >> 1)), half, names);
            case BinaryExpressionSyntax binary:
                return binary with { Left = WithFacts(binary.Left, facts, names), Right = WithFacts(binary.Right, facts, names) };
            case CallExpressionSyntax call when IsConversion(call):
                return call with { Arguments = [call.Arguments[0] with { Expression = WithFacts(call.Arguments[0].Expression, facts, names) }] };
            case IndexExpressionSyntax index when facts.Reads.Exists(read => KeptElements.IsSame(read, index)) && EmitExpression(index.Receiver, names).Type.Name is "Array" or "List":
                var element = EmitExpression(index, names);
                return HasRange(element.Type) ? NameValue(new BranchValue(element.Type, element.Code, RangeOf(element)), index, names) : index;
            default:
                return expression;
        }
    }

    /// <summary>
    /// Returns a value made of sums and products whose operands are zero when the branch does not run, so none of them fails,
    /// or null for any other value.
    /// </summary>
    private BranchValue? Masked(ExpressionSyntax expression, VelaType expected, string mask, BranchFacts facts, Scope always, Scope branch)
    {
        var names = new Scope(branch);
        if (Visit(expression) is not { } masked)
        {
            return null;
        }

        // Every part of the value is zero when the branch does not run, and so is the Long that an Int becomes.
        var result = Widened(EmitExpression(masked, names), expected, expression);
        return HasRange(result.Type) ? new BranchValue(result.Type, result.Code, RangeOf(result).Union(ValueRange.Of(0)), IsZeroOutside: true) : null;

        ExpressionSyntax? Factor(ExpressionSyntax operand) =>
            FlatValueOf(operand, null, facts, always, branch) is { } value ? NameValue(value, operand, names) : Visit(operand);

        ExpressionSyntax? Visit(ExpressionSyntax operand)
        {
            operand = Unwrap(operand);
            if (FlatValueOf(operand, null, facts, always, branch) is { } value)
            {
                return NameValue(new BranchValue(value.Type, WithMask(value, mask), value.Range.Union(ValueRange.Of(0))), operand, names);
            }

            if (operand is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } binary)
            {
                return null;
            }

            // Zero times any number is zero. A product by a constant is faster, so a literal factor stays as it is.
            var isProduct = binary.OperatorToken.Kind == TokenKind.Star;
            var isLeftFree = isProduct && Unwrap(binary.Left) is LiteralExpressionSyntax;
            return (isLeftFree ? binary.Left : Visit(binary.Left)) is { } left && (isProduct && !isLeftFree ? Factor(binary.Right) : Visit(binary.Right)) is { } right
                ? binary with { Left = left, Right = right }
                : null;
        }
    }

    private static string WithMask(BranchValue value, string mask) => value.Type.IsSameAs(VelaType.Int) ? $"({value.Code} & (int){mask})" : $"({value.Code} & {mask})";

    /// <summary>Gives a name to a value, for the expressions that use it.</summary>
    private NameExpressionSyntax NameValue(BranchValue value, ExpressionSyntax source, Scope scope)
    {
        var name = NextValueName();
        _ = scope.TryAdd(name, new VariableSymbol(value.Type, false, name)
        {
            Name = name,
            Kind = BindingKind.Synthetic,
            Value = new ExpressionResult(value.Type, value.Code) { Range = value.Range, Pure = new PureValue(value.Code) }
        });
        return new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, source.Span, name));
    }

    private BranchCondition EmitFlatCondition(ExpressionSyntax condition, Scope scope)
    {
        if (SyntaxShape.ParityOf(condition) is var (number, isOdd))
        {
            var value = EmitExpression(number, scope);
            if (HasRange(value.Type))
            {
                // The last bit is also right for the negative numbers.
                var bit = $"({value.Code} & 1)";
                return isOdd ? new BranchCondition($"(int){bit}", $"-(long){bit}") : new BranchCondition($"((int){bit} ^ 1)", $"((long){bit} - 1)");
            }
        }

        var result = EmitExpression(condition, scope);
        EnsureAssignable(VelaType.Bool, result.Type, condition.Span);
        if (result.Sign is null && Unwrap(condition) is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } not)
        {
            // The opposite of a Bool would be another comparison, whose result waits for the previous iteration.
            var one = $"VelaBranchless.One({EmitExpression(not.Operand, scope).Code})";
            return new BranchCondition($"({one} ^ 1)", $"((long){one} - 1)");
        }

        var code = result.Sign?.Invoke() ?? result.Code;

        // The processor tests whether an element is equal to a number while it reads it, which takes less than operations with its bits.
        var readsElement = Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.EqualsEquals or TokenKind.BangEquals } test
            && (Unwrap(test.Left) is IndexExpressionSyntax || Unwrap(test.Right) is IndexExpressionSyntax);
        return new BranchCondition($"VelaBranchless.One({(readsElement ? result.Code : code)})", $"VelaBranchless.All({code})");
    }

    /// <summary>Writes a sum that adds zero when the branch does not run.</summary>
    private void WriteFlatSum(BranchAssignment assignment, BranchValue value, BranchCondition condition, ExpressionSyntax test, bool isTrue, Scope guarded, Scope scope)
    {
        _ = scope.TryLookup(assignment.Target.Identifier.Text, out var variable);
        var before = RangeOf(variable, scope);
        var branch = new Scope(guarded);
        Assume(test, isTrue, branch);

        // The condition goes first, because it can fail or change what the value reads.
        var isOne = value.Range == ValueRange.Of(1);
        var added = value with
        {
            Code = isOne ? condition.One : value.Type.IsSameAs(VelaType.Int) ? $"((int){condition.All} & {value.Code})" : $"({condition.All} & {value.Code})",
            Range = value.Range.Union(ValueRange.Of(0))
        };
        WriteLineDirective(assignment.Syntax);
        var sum = new BinaryExpressionSyntax(assignment.Target, assignment.Operator!, NameValue(added, assignment.Value, branch));
        WriteFlatAssignment(assignment, sum, branch);
        SetRangeAfter(variable, before, branch, scope);
    }

    /// <summary>Writes the assignment of one of two values.</summary>
    private void WriteChoice(BranchAssignment assignment, List<BranchValue> values, string mask, Scope scope)
    {
        _ = scope.TryLookup(assignment.Target.Identifier.Text, out var variable);
        var (first, second) = (values[0], values[1]);
        var isInt = variable.Type.IsSameAs(VelaType.Int);
        var code = first.IsZeroOutside || second.IsZeroOutside
            ? $"({(first.IsZeroOutside ? first.Code : WithMask(first, mask))} | {(second.IsZeroOutside ? second.Code : WithMask(second, "~" + mask))})"
            : $"({second.Code} ^ (({first.Code} ^ {second.Code}) & {(isInt ? "(int)" : string.Empty)}{mask}))";
        var names = new Scope(scope);
        WriteFlatAssignment(assignment, NameValue(new BranchValue(variable.Type, code, first.Range.Union(second.Range)), assignment.Value, names), names);
        SetRangeAfter(variable, null, names, scope);
    }

    private void WriteFlatAssignment(BranchAssignment assignment, ExpressionSyntax value, Scope scope)
    {
        var equals = new SyntaxToken(TokenKind.Equals, assignment.Syntax.EqualsToken.Span, "=");
        WriteAssignment(EmitAssignment(new AssignmentExpressionSyntax(assignment.Target, equals, value), scope), assignment.Syntax, scope);
        FlushGroup();
    }

    /// <summary>Records what is known about a variable after a branch that may not have changed it.</summary>
    private static void SetRangeAfter(VariableSymbol variable, ValueRange? before, Scope branch, Scope scope)
    {
        var after = RangeOf(variable, branch);
        var range = before?.Union(after) ?? after;
        if (range != FullRange(variable.Type))
        {
            scope.SetFact(variable, range);
        }
    }

    /// <summary>Returns how to write the order of two numbers of the same type as the sign of a Long. A Decimal has no such way.</summary>
    private static Func<string>? SignOf(TokenKind operation, ExpressionResult left, ExpressionResult right)
    {
        var size = IsReal(left.Type) || HasExactDifference(left, right) ? string.Empty : HasRange(left.Type) ? "Any" : null;
        return size is null ? null : () => $"VelaBranchless.{size}{ComparisonName(operation)}({left.Code}, {right.Code})";
    }

    /// <summary>Whether the difference of two whole numbers, and one less, fits in a Long.</summary>
    private static bool HasExactDifference(ExpressionResult left, ExpressionResult right) =>
        left.Type.IsSameAs(VelaType.UInt)
        || (HasRange(left.Type) && ValueRange.Apply(TokenKind.Minus, RangeOf(left), RangeOf(right)) is { Min: > long.MinValue + 1, Max: < long.MaxValue });
}
