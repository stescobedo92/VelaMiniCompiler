using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Checks the indexes of a loop once, before it starts, when each iteration changes them by the same amount. A table in one
/// array has them in every loop over a row or a column, as <c>table[row * width + column]</c>, and so do the elements before
/// and after the current one, as <c>a[i - 1]</c>.
/// </summary>
/// <remarks>
/// <para>
/// The program computes the first and the last index with 64 bits, and tests that both have an element and that none of
/// their operations overflows. If so, no iteration can fail there, and a copy of the loop uses the elements directly. If
/// not, the normal loop runs, and fails in the same place as always. The tests change nothing, so nobody can tell which of
/// the two loops has run.
/// </para>
/// <para>
/// A condition such as <c>if i &gt; 0</c> limits the values of the variable where it is true, so only those count. The
/// variables of a <c>while</c> loop that only grow or only shrink have the limits of its condition.
/// </para>
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // Two indexes that are farther from each other than this do not share a base.
    private const long MaximumLinearOffset = 1 << 20;

    // Each index is compared with the bases that a loop has, so a very long body would take a long time.
    private const int MaximumBases = 64;

    // A loop with more other work for each element takes the same time without the tests. This is in parts of the syntax.
    private const int MaximumElementSize = 200;

    // Each condition can make the limits of a variable longer.
    private const int MaximumLimitCode = 200;

    // Two Ints are never this far from each other, and a limit that is can change without an overflow.
    private const long MaximumLimitDistance = 1L << 40;

    /// <summary>The values that a variable can have at one point of the body.</summary>
    /// <param name="Low">The first value, or null when nothing limits it.</param>
    /// <param name="High">The last value, or null when nothing limits it.</param>
    /// <param name="IsWhole">Whether the variable has all of them, or they come from the condition of the loop.</param>
    /// <param name="Changes">A number that identifies the last statement that has changed the variable.</param>
    private sealed record LoopInterval(LoopLimit? Low, LoopLimit? High, bool IsWhole, int Changes = 0)
    {
        /// <summary>Gets the values of an index that does not depend on any variable.</summary>
        public static LoopInterval Always { get; } = new(LoopLimit.Zero, LoopLimit.Zero, IsWhole: true);

        public bool HasLimits => Low is not null && High is not null;
    }

    /// <summary>The first or the last value that a variable can have: what some code gives, plus a number.</summary>
    /// <remarks>
    /// Where the program gets, no variable is outside its limits. A lower limit is never below the numbers of an Int, and an
    /// upper one is never above them, so where the program gets both fit in an Int.
    /// </remarks>
    /// <param name="Name">C# code with a Long that needs no parentheses, or null when the limit is only the number.</param>
    private sealed record LoopLimit(string? Name, long Distance)
    {
        public static LoopLimit Zero { get; } = new(null, 0);

        /// <summary>Gets the code of the limit, which needs no parentheses.</summary>
        public string Code => Name is null ? LinearIndex.Literal(Distance) : Distance == 0 ? Name : $"({Moved(Name, Distance)})";

        public LoopLimit After(long step) => this with { Distance = Distance + step };

        /// <summary>Returns the highest of two limits, or the first one when the code is too long.</summary>
        public static LoopLimit Highest(LoopLimit one, LoopLimit other) => Join("Max", one, other) ?? one;

        /// <summary>Returns the lowest of two limits, or the first one when the code is too long.</summary>
        public static LoopLimit Lowest(LoopLimit one, LoopLimit other) => Join("Min", one, other) ?? one;

        /// <summary>Returns the result of a method of <c>Math</c>, <c>Max</c> or <c>Min</c>, or null when its code is too long.</summary>
        public static LoopLimit? Join(string method, LoopLimit one, LoopLimit other) =>
            one.Name == other.Name ? method == "Max" == one.Distance > other.Distance ? one : other
            : OfCode($"global::System.Math.{method}({one.Code}, {other.Code})");

        public static LoopLimit? OfCode(string name) => name.Length > MaximumLimitCode ? null : new(name, 0);
    }

    /// <summary>The numbers of a <c>for</c> loop.</summary>
    /// <param name="Start">The C# variable with the first number.</param>
    /// <param name="End">The C# variable with the end, which the loop only reaches when <paramref name="IsInclusive"/> is true.</param>
    /// <param name="Last">The C# variable with the last number.</param>
    /// <param name="Step">The step, or null when only the program knows it.</param>
    /// <param name="StepCode">The C# variable with the step.</param>
    private sealed record LinearRange(string Start, string End, bool IsInclusive, string Last, long? Step, string StepCode, bool IsForward)
    {
        public string First => "(long)" + Start;
    }

    /// <summary>A variable of a <c>while</c> loop that only grows, or only shrinks, by numbers that the compiler knows.</summary>
    /// <param name="Form">The variable as an index.</param>
    /// <param name="Name">The C# variable that has its value as a Long.</param>
    /// <param name="Alias">The C# variable that has its value in one iteration.</param>
    /// <param name="Statements">How many statements change it.</param>
    private sealed record LinearCounter(VariableSymbol Symbol, LinearIndex Form, string Name, string Alias, bool Grows, int Statements);

    /// <summary>Indexes that only differ in a number.</summary>
    /// <param name="Form">One of the indexes.</param>
    /// <param name="Start">The C# variable with the value of <paramref name="Form"/> where the position is zero, or null when that value is a number.</param>
    /// <param name="Position">The code of what the iterations add to it, or null when it does not change.</param>
    private sealed record LinearBase(LinearIndex Form, string? Start, string? Position)
    {
        public long OffsetOf(LinearIndex index) => index.Fixed.Offset - Form.Fixed.Offset;

        /// <summary>Returns the code of one of the indexes, as a Long.</summary>
        public string CodeOf(long offset) => Start is null
            ? Position is null ? LinearIndex.Literal(Form.Fixed.Offset + offset) : Moved(Position, Form.Fixed.Offset + offset)
            : Moved(Position is null ? Start : $"{Start} + {Position}", offset);
    }

    /// <summary>The elements of an array whose indexes only differ in a number.</summary>
    /// <param name="Number">The place of these elements among the ones of the loop.</param>
    private sealed record LinearElements(string Items, LinearBase Base, int Number)
    {
        /// <summary>
        /// Gets or sets which of the indexes has the element of the first iteration to which the loop has a reference, or null
        /// when it uses the start of the array.
        /// </summary>
        public long? Anchor { get; set; }

        /// <summary>
        /// Gets how far the lowest and the highest index of each part of the body are from <see cref="Base"/>, and whether one
        /// of them can be negative.
        /// </summary>
        public Dictionary<LoopInterval, (long Low, long High, bool CanBeNegative)> Used { get; } = [];
    }

    /// <summary>What the compiler knows about the indexes of a loop.</summary>
    private sealed class LinearLoop(string prefix, LinearRange? range, SyntaxNode syntax)
    {
        private HashSet<ExpressionSyntax>? _targets;

        public SyntaxNode Syntax { get; } = syntax;

        /// <summary>Gets the variables and the elements that the loop changes.</summary>
        public HashSet<ExpressionSyntax> Targets => _targets ??= OperationTree.Walk(Syntax).OfType<AssignmentExpressionSyntax>()
            .Select(static assignment => assignment.Target).ToHashSet<ExpressionSyntax>(ReferenceEqualityComparer.Instance);

        public string Prefix { get; } = prefix;

        /// <summary>Gets the numbers of a <c>for</c> loop, or null for a <c>while</c> loop.</summary>
        public LinearRange? Range { get; } = range;

        public string Position => Prefix + "Position";

        /// <summary>Gets the names that the body sees with the index that each one has, or null when it has any other value.</summary>
        public Dictionary<string, LinearIndex?> Names { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, LinearCounter> Counters { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the statements that change a counter, and whether the tests before the loop show that it does not overflow.</summary>
        public Dictionary<AssignmentExpressionSyntax, (string Counter, long Distance, bool IsTested)> Changes { get; } = new(ReferenceEqualityComparer.Instance);

        public List<LinearBase> Bases { get; } = [];

        public List<LinearElements> Rows { get; } = [];

        /// <summary>Gets the rows of tables that are the same in all iterations.</summary>
        public List<LinearRow> FixedRows { get; } = [];

        /// <summary>Gets the row that each index reads, or null when it is not the same in all iterations.</summary>
        public Dictionary<IndexExpressionSyntax, LinearRow?> RowReads { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets or sets whether no iteration changes the rows of a table, or null when nobody has looked at it.</summary>
        public bool? KeepsRows { get; set; }

        public Dictionary<IndexExpressionSyntax, (LinearElements Row, long Offset)> Elements { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets the variables of the body that have an index, by the expression that gives them their value.</summary>
        public Dictionary<ExpressionSyntax, (LinearBase Base, long Offset)> Values { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets what the program tests before the loop.</summary>
        public List<string> Tests { get; } = [];

        /// <summary>Gets how many iterations take as long as the tests, more or less. Each element saves a comparison or two.</summary>
        public int MinimumIterations => 2 + (Tests.Sum(static test => 1 + CountOf(test, "global::System.Math.") + CountOf(test, " || ")) / (2 * Math.Max(1, Elements.Count)));

        /// <summary>Gets or sets whether the condition of the loop is what limits the variables.</summary>
        public bool IsCondition { get; set; }

        /// <summary>Gets the counters that have the index of an element.</summary>
        public IEnumerable<LinearCounter> UsedCounters => Bases.Select(static each => each.Form.Variable).OfType<string>().Distinct()
            .Where(Counters.ContainsKey).Select(name => Counters[name]);

        /// <summary>Returns the C# reference that the loop uses to find some elements. The ones of an array share the one to its start.</summary>
        public string ReferenceOf(LinearElements row) => Name("Element", row.Anchor is null ? Rows.Find(each => each.Items == row.Items && each.Anchor is null)!.Number : row.Number);

        public string Name(string kind, int number) => Prefix + kind + number.ToString(CultureInfo.InvariantCulture);

        public void Add(string test)
        {
            if (!Tests.Contains(test))
            {
                Tests.Add(test);
            }
        }

        private static int CountOf(string test, string part) => test.Split(part).Length - 1;
    }

    /// <summary>The values that each variable of a loop can have at one point of its body.</summary>
    private sealed class LoopState : Dictionary<string, LoopInterval>
    {
        public LoopState()
            : base(StringComparer.Ordinal)
        {
        }

        private LoopState(LoopState other)
            : base(other, StringComparer.Ordinal)
        {
        }

        public LoopState With(string name, LoopInterval interval) => new(this) { [name] = interval };
    }

    /// <summary>Finds the indexes of a <c>for</c> loop that the program can test before it, or returns null when it has none.</summary>
    /// <param name="start">The C# variable with the first value of the loop, or with the one of the iteration that makes the tests.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    /// <param name="stride">The values that the step can have, all of them on the same side of zero.</param>
    /// <param name="step">The step, when it is a number.</param>
    private LinearLoop? LinearForOf(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end, ValueRange stride, int? step)
    {
        var numbers = variable.Range ?? ValueRange.Int;
        if (!variable.Type.IsSameAs(VelaType.Int) || !MayHaveLinearIndexes(loop.Body))
        {
            return null;
        }

        var prefix = "__velaLinear" + identifier;
        var linearRange = new LinearRange(start, end, range.IsInclusive, prefix + "Last", step, "__velaRangeStep" + identifier, stride.Min > 0);
        var linear = new LinearLoop(prefix, linearRange, loop.Body);
        var name = loop.Syntax.Identifier.Text;
        HideAssigned(linear, loop.Body);
        linear.Names[name] = LinearIndex.OfVariable(name, numbers);
        var (first, last) = (linearRange.First, linearRange.Last);
        var state = new LoopState { [name] = linearRange.IsForward ? new LoopInterval(new(first, 0), new(last, 0), IsWhole: true) : new LoopInterval(new(last, 0), new(first, 0), IsWhole: true) };
        _ = WithoutTrace(() =>
        {
            _ = FindLinear(loop.Body, linear, state, scope);
            return null;
        });
        return OperationTree.Walk(loop.Body).Count() <= MaximumElementSize * linear.Elements.Count && TryAddTests(linear)
            && (numbers.Max - numbers.Min) / Math.Abs((long)(step ?? 1)) >= linear.MinimumIterations - 1 ? linear : null;
    }

    /// <summary>Whether an iteration can end a loop before its last number.</summary>
    private static bool CanEndEarly(HirFor loop) => OperationTree.Walk(loop.Body).Any(static node => node is BreakStatementSyntax or ReturnStatementSyntax);

    /// <summary>Whether a <c>while</c> loop is one that the compiler can write twice.</summary>
    private bool MayHaveLinearIndexes(HirWhile loop) =>
        // The variables of the loop are up to date only after it, which a failure must not reveal.
        !_hasClosures && !_hasHandlers && MayHaveLinearIndexes(loop.Condition) && MayHaveLinearIndexes(loop.Body);

    private static IEnumerable<string> NamesAssigned(SyntaxNode loop) =>
        OperationTree.Walk(loop).OfType<AssignmentExpressionSyntax>().Select(static assignment => assignment.Target).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text);

    /// <summary>Whether a loop is one that the compiler can write twice: it has no loop inside, and nothing else is written in parts.</summary>
    private bool MayHaveLinearIndexes(SyntaxNode body) =>
        _optimize && _semantic is null && !_isEmittingAsyncFunction && !_isInBatch && !_hasShortRows && _linearLoop is null && _keptLoop is null && _group is null
        && !_diagnostics.HasErrors && !OperationTree.Walk(body).Any(static node => node is ForStatementSyntax or WhileStatementSyntax);

    private static void HideAssigned(LinearLoop linear, SyntaxNode loop)
    {
        foreach (var name in NamesAssigned(loop))
        {
            linear.Names[name] = null;
        }
    }

    /// <summary>
    /// Finds the variables of a <c>while</c> loop that always change in the same direction, in statements that
    /// <see cref="FindLinear(BlockSyntax, LinearLoop, LoopState, Scope)"/> follows.
    /// </summary>
    private static void FindCounters(WhileStatementSyntax loop, LinearLoop linear, Scope scope)
    {
        var followed = AssignmentsOf(loop.Body).ToHashSet<AssignmentExpressionSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var changes in OperationTree.Walk(loop).OfType<AssignmentExpressionSyntax>()
            .Where(static assignment => assignment.Target is NameExpressionSyntax).GroupBy(static assignment => ((NameExpressionSyntax)assignment.Target).Identifier.Text))
        {
            var steps = changes.Select(StepOf).ToArray();
            if (!changes.All(followed.Contains) || steps.Contains(null) || (Array.Exists(steps, static step => step > 0) && Array.Exists(steps, static step => step < 0))
                || !scope.TryLookup(changes.Key, out var variable) || variable is not { Kind: BindingKind.Local }
                || !variable.Type.IsSameAs(VelaType.Int) || !IsCSharpName(variable.CSharpCode))
            {
                continue;
            }

            var number = linear.Counters.Count;
            var form = LinearIndex.OfVariable(changes.Key, RangeOf(variable, scope));
            linear.Counters[changes.Key] = new LinearCounter(variable, form, linear.Name("Position", number), linear.Name("Value", number), steps[0] > 0, steps.Length);
            linear.Names[changes.Key] = form;
        }
    }

    /// <summary>Returns the assignments that are statements of a block or of the conditions in it.</summary>
    private static IEnumerable<AssignmentExpressionSyntax> AssignmentsOf(BlockSyntax block) => block.Statements.SelectMany(static statement => statement switch
    {
        ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } => [assignment],
        IfStatementSyntax conditional => AssignmentsOf(conditional.ThenBlock).Concat(conditional.ElseClause is { } otherwise ? AssignmentsOf(otherwise.Block) : []),
        _ => Enumerable.Empty<AssignmentExpressionSyntax>()
    });

    /// <summary>Returns the number that an assignment adds to its variable, or null when it does something else.</summary>
    private static long? StepOf(AssignmentExpressionSyntax assignment)
    {
        var (operation, change) = assignment.IsCompound ? (assignment.BinaryOperatorKind, assignment.Value)
            : SumOf(assignment) is { } sum ? (sum.OperatorToken.Kind, sum.Right)
            : (TokenKind.Equals, assignment.Value);
        return change is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long and > 0 and <= MaximumLinearOffset and var value } }
            ? operation switch
            {
                TokenKind.Plus => value,
                TokenKind.Minus => -value,
                _ => null
            }
            : null;
    }

    /// <summary>Follows the statements of a block, and returns the state at its end, or null when no iteration reaches it.</summary>
    private LoopState? FindLinear(BlockSyntax block, LinearLoop linear, LoopState? state, Scope scope)
    {
        var around = linear.Names;
        var changes = linear.Changes.Count;
        linear.Names = new(around, StringComparer.Ordinal);
        foreach (var statement in block.Statements)
        {
            if (state is null)
            {
                break;
            }

            switch (statement)
            {
                case LetStatementSyntax let:
                    FindLinear(let.Initializer, linear, state, scope);
                    var form = let.Type is null || TextOf(let.Type) == "Int" ? LinearIndexOf(let.Initializer, linear, scope) : null;
                    if (form is not null && Unwrap(let.Initializer) is BinaryExpressionSyntax && IntervalOf(form, linear, state) is { } interval
                        && BaseOf(form, linear) is { } known)
                    {
                        linear.Values[let.Initializer] = (known, known.OffsetOf(form));
                        AddTests(linear, interval, form, static (index, value, tests) => index.AddNumberTests(value, tests));
                    }

                    linear.Names[let.Identifier.Text] = form;
                    break;
                case VarStatementSyntax changing:
                    FindLinear(changing.Initializer, linear, state, scope);
                    linear.Names[changing.Identifier.Text] = null;
                    break;
                case TupleDestructuringStatementSyntax tuple:
                    FindLinear(tuple.Initializer, linear, state, scope);
                    Hide(tuple.Bindings);
                    break;
                case RecordDestructuringStatementSyntax record:
                    FindLinear(record.Initializer, linear, state, scope);
                    Hide(record.Fields);
                    break;
                case ConstStatementSyntax constant:
                    linear.Names[constant.Identifier.Text] = null;
                    break;
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax name } change }
                    when linear.Counters.TryGetValue(name.Identifier.Text, out var counter) && linear.Names[name.Identifier.Text] == counter.Form:
                    state = Changed(change, name.Identifier.Text, linear, state);
                    break;
                case ExpressionStatementSyntax evaluated:
                    FindLinear(evaluated.Expression, linear, state, scope);
                    break;
                case ReturnStatementSyntax result:
                    if (result.Expression is { } returned)
                    {
                        FindLinear(returned, linear, state, scope);
                    }

                    state = null;
                    break;
                case BreakStatementSyntax or ContinueStatementSyntax:
                    state = null;
                    break;
                case IfStatementSyntax conditional:
                    state = FindLinear(conditional, linear, state, scope);
                    break;

                // The other statements keep their tests.
            }
        }

        linear.Names = around;
        foreach (var name in linear.Changes.Values.Skip(changes).Select(static change => change.Counter).Distinct())
        {
            HideOldValues(linear, name);
        }

        return state;

        void Hide(IEnumerable<SyntaxToken> names)
        {
            foreach (var name in names)
            {
                linear.Names[name.Text] = null;
            }
        }
    }

    /// <summary>Forgets the names that have an index with the value that a variable had before it changed.</summary>
    private static void HideOldValues(LinearLoop linear, string counter)
    {
        foreach (var name in linear.Names.Where(each => each.Key != counter && each.Value?.Variable == counter).Select(static each => each.Key).ToArray())
        {
            linear.Names[name] = null;
        }
    }

    /// <summary>Returns the state after a counter changes.</summary>
    private static LoopState Changed(AssignmentExpressionSyntax change, string name, LinearLoop linear, LoopState state)
    {
        var step = StepOf(change)!.Value;
        var interval = state[name];
        var limit = step > 0 ? interval.High : interval.Low;
        if (limit is not null)
        {
            // Within the other limit, the variable only moves away from an overflow.
            AddTests(linear, interval, [$"VelaLoops.IsInt({limit.After(step).Code})"]);
        }

        HideOldValues(linear, name);
        linear.Changes[change] = (name, step, limit is not null);
        return state.With(name, interval with { Low = interval.Low?.After(step), High = interval.High?.After(step), Changes = linear.Changes.Count });
    }

    private LoopState? FindLinear(IfStatementSyntax conditional, LinearLoop linear, LoopState state, Scope scope)
    {
        var (then, otherwise) = FindLinearOfCondition(conditional.Condition, linear, state, scope);
        var afterThen = FindLinear(conditional.ThenBlock, linear, then, scope);
        var afterElse = conditional.ElseClause is { } last ? FindLinear(last.Block, linear, otherwise, scope) : otherwise;
        if (afterThen is null || afterElse is null)
        {
            return afterThen ?? afterElse;
        }

        // Both paths continue here. A variable that neither has changed still has the values from before the condition.
        var joined = state;
        foreach (var (name, before) in state)
        {
            var (one, other) = (afterThen[name], afterElse[name]);
            if (one.Changes != before.Changes || other.Changes != before.Changes)
            {
                joined = joined.With(name, new LoopInterval(
                    one.Low is null || other.Low is null ? null : LoopLimit.Join("Min", one.Low, other.Low),
                    one.High is null || other.High is null ? null : LoopLimit.Join("Max", one.High, other.High),
                    before.IsWhole,
                    linear.Changes.Count));
            }
        }

        return joined;
    }

    /// <summary>Finds the elements that an expression uses.</summary>
    private void FindLinear(SyntaxNode node, LinearLoop linear, LoopState state, Scope scope)
    {
        switch (node)
        {
            case IndexExpressionSyntax index when TryAddElement(index, linear, state, scope):
                return;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe }:
                _ = FindLinearOfCondition((ExpressionSyntax)node, linear, state, scope);
                return;
            case IfExpressionSyntax choice:
                var (then, otherwise) = FindLinearOfCondition(choice.Condition, linear, state, scope);
                FindLinear(choice.WhenTrue, linear, then, scope);
                FindLinear(choice.WhenFalse, linear, otherwise, scope);
                return;
            case LambdaExpressionSyntax or MatchExpressionSyntax:
                // Its names can hide the ones of the loop, and a function value cannot have a reference to an element.
                return;
            default:
                foreach (var child in OperationTree.Children(node))
                {
                    if (child is not null)
                    {
                        FindLinear(child, linear, state, scope);
                    }
                }

                return;
        }
    }

    /// <summary>Finds the elements that a condition uses, and returns what it says about the variables when it is true and when it is false.</summary>
    private (LoopState Then, LoopState Otherwise) FindLinearOfCondition(ExpressionSyntax condition, LinearLoop linear, LoopState state, Scope scope)
    {
        switch (Unwrap(condition))
        {
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } denial:
                var (denied, allowed) = FindLinearOfCondition(denial.Operand, linear, state, scope);
                return (allowed, denied);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand } both:
                return (FindLinearOfCondition(both.Right, linear, FindLinearOfCondition(both.Left, linear, state, scope).Then, scope).Then, state);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.PipePipe } either:
                return (state, FindLinearOfCondition(either.Right, linear, FindLinearOfCondition(either.Left, linear, state, scope).Otherwise, scope).Otherwise);
            case BinaryExpressionSyntax
            {
                OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual or TokenKind.EqualsEquals or TokenKind.BangEquals
            } comparison:
                FindLinear(comparison.Left, linear, state, scope);
                FindLinear(comparison.Right, linear, state, scope);
                if (LinearIndexOf(comparison.Left, linear, scope) is not { } left || LinearIndexOf(comparison.Right, linear, scope) is not { } right)
                {
                    return (state, state);
                }

                var operation = comparison.OperatorToken.Kind;
                if (left.Variable == right.Variable)
                {
                    return (state, state);
                }

                // Each variable has the limits that the condition gives it whatever the value of the other one is.
                var (then, otherwise) = Limited(linear, state, left, operation, right);
                (then, _) = Limited(linear, then, right, Mirror(operation), left);
                (_, otherwise) = Limited(linear, otherwise, right, Mirror(operation), left);
                return (then, otherwise);
            case var other:
                FindLinear(other, linear, state, scope);
                return (state, state);
        }
    }

    /// <summary>Returns what a comparison of an index with a number says about the variable of the index when it is true and when it is false.</summary>
    private static (LoopState Then, LoopState Otherwise) Limited(LinearLoop linear, LoopState state, LinearIndex index, TokenKind operation, LinearIndex other)
    {
        if (index is not { Variable: { } name, Slope.Constant: 1 or -1 } || other is not { Slope.Constant: 0 or 1 or -1 })
        {
            return (state, state);
        }

        // The index is the variable, or its opposite, plus a number that goes to the other side.
        var isOpposite = index.Slope.Constant == -1;
        var limit = isOpposite ? IndexTerms.Add(index.Fixed, other.Fixed, -1) : IndexTerms.Add(other.Fixed, index.Fixed, -1);
        if (limit is null)
        {
            return (state, state);
        }

        // The lowest and the highest value of the other side. A variable with the opposite sign has them the other way around.
        var isFixed = other.Slope.IsZero;
        var isAdded = isFixed || other.Slope.Constant == (isOpposite ? -1 : 1);
        var values = isFixed || other.Variable is not { } second ? LoopInterval.Always : state[second];
        var (lowest, highest) = isAdded ? (values.Low, values.High) : (values.High, values.Low);
        var before = state[name];
        return (isOpposite ? Mirror(operation) : operation) switch
        {
            TokenKind.Less => (To(-1), From(0)),
            TokenKind.LessOrEqual => (To(0), From(1)),
            TokenKind.Greater => (From(1), To(0)),
            TokenKind.GreaterOrEqual => (From(0), To(-1)),
            TokenKind.EqualsEquals when isFixed => (Only(), Except()),
            TokenKind.BangEquals when isFixed => (Except(), Only()),
            _ => (state, state)
        };

        LoopState From(long distance) => Low(distance) is { } found ? With(Higher(found), before.High) : state;

        LoopState To(long distance) => High(distance) is { } found ? With(before.Low, Lower(found)) : state;

        LoopState Only() => Low(0) is { } low && High(0) is { } high ? With(Higher(low), Lower(high)) : state;

        // Without the first or the last value, the next one takes its place.
        LoopState Except() => With(
            before.Low is { } first ? LoopLimit.OfCode($"VelaLoops.FirstAfter({first.Code}, {limit.Code})") ?? first : null,
            before.High is { } final ? LoopLimit.OfCode($"VelaLoops.LastBefore({final.Code}, {limit.Code})") ?? final : null);

        LoopState With(LoopLimit? low, LoopLimit? high) => state.With(name, before with { Low = low, High = high, IsWhole = linear.IsCondition });

        LoopLimit Higher(LoopLimit found) => before.Low is { } known ? LoopLimit.Highest(known, found) : found;

        LoopLimit Lower(LoopLimit found) => before.High is { } known ? LoopLimit.Lowest(known, found) : found;

        LoopLimit? Low(long distance) => lowest is not null && LimitOf(limit, distance, lowest, isAdded, isUpper: false) is { } found
            && (found.Name is not null || found.Distance > index.VariableRange.Min) ? found : null;

        LoopLimit? High(long distance) => highest is not null && LimitOf(limit, distance, highest, isAdded, isUpper: true) is { } found
            && (found.Name is not null || found.Distance < index.VariableRange.Max) ? found : null;
    }

    /// <summary>
    /// Returns a sum that limits a variable, or null when its code is too long. A lower limit under the numbers of an Int, or an
    /// upper one over them, says nothing more than the first or the last Int, so that one takes its place.
    /// </summary>
    /// <param name="other">A limit that the sum also has, or subtracts when <paramref name="isAdded"/> is false.</param>
    private static LoopLimit? LimitOf(IndexTerms sum, long distance, LoopLimit other, bool isAdded, bool isUpper)
    {
        var number = (Int128)sum.Offset + distance + (isAdded ? other.Distance : -(Int128)other.Distance);
        if (Int128.Abs(number) > MaximumLimitDistance)
        {
            return null;
        }

        var names = sum.Constant is null ? sum.NamesCode : null;
        if (names is null && other.Name is null)
        {
            return new LoopLimit(null, (long)number);
        }

        // An Int that goes away from the numbers on the other side needs no comparison.
        var isInt = (isUpper ? number <= 0 : number >= 0) && (names is null ? isAdded : other.Name is null && sum.IsName);
        var name = names is null ? isAdded ? other.Name! : $"(-{other.Name})"
            : other.Name is null ? sum.IsName ? names : $"({names})"
            : $"({names} {(isAdded ? '+' : '-')} {other.Name})";
        var limit = new LoopLimit(name, (long)number);
        return name.Length > MaximumLimitCode ? null
            : isInt ? limit
            : LoopLimit.OfCode($"global::System.Math.{(isUpper ? "Min" : "Max")}({limit.Code}, {LinearIndex.Literal(isUpper ? int.MaxValue : int.MinValue)})");
    }

    /// <summary>Returns the index that an expression is, or null when each iteration does not change it by the same amount.</summary>
    private LinearIndex? LinearIndexOf(ExpressionSyntax expression, LinearLoop linear, Scope scope)
    {
        expression = Unwrap(expression);
        switch (expression)
        {
            case NameExpressionSyntax name when linear.Names.TryGetValue(name.Identifier.Text, out var known):
                return known;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } operation:
                return LinearIndexOf(operation.Left, linear, scope) is { } left && LinearIndexOf(operation.Right, linear, scope) is { } right
                    ? LinearIndex.Combine(operation.OperatorToken.Kind, left, right)
                    : null;
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation:
                return LinearIndexOf(negation.Operand, linear, scope) is { } operand ? LinearIndex.Combine(TokenKind.Minus, LinearIndex.OfNumber(0), operand) : null;
            case MemberAccessExpressionSyntax { Member.Text: "length", Receiver: IndexExpressionSyntax index } when LinearRowOf(index, linear, scope) is { IsPlain: true } row:
                return LinearIndex.OfName(row.Name + ".Length", ValueRange.Count);
        }

        // The rest has to be the same in all the iterations. A function value could change a variable that it shares.
        if (!IsPlainArithmetic(expression) || OperationTree.Walk(expression).OfType<NameExpressionSyntax>().Any(name => linear.Names.ContainsKey(name.Identifier.Text)
                || (_hasClosures && scope.TryLookup(name.Identifier.Text, out var shared) && shared.Mutable)))
        {
            return null;
        }

        var value = EmitExpression(expression, scope);
        return !value.Type.IsSameAs(VelaType.Int) ? null
            : value.IntConstant is int number ? LinearIndex.OfNumber(number)
            : PureOf(value) is { MayBeMissing: false, Checks: 0, Steps.Count: 0, Kept.Count: 0, Reads.Count: 0 } pure ? LinearIndex.OfName(pure.Code, RangeOf(value))
            : null;
    }

    /// <summary>Returns the values of the variable of an index, or null when nothing limits them.</summary>
    private static LoopInterval? IntervalOf(LinearIndex index, LinearLoop linear, LoopState state) => index.Variable is { } name
        ? state[name] is { HasLimits: true } interval ? interval : null
        : linear.Range is null ? LoopInterval.Always : state.Values.Single();

    private bool TryAddElement(IndexExpressionSyntax index, LinearLoop linear, LoopState state, Scope scope)
    {
        if (LinearRowOf(index, linear, scope) is not null)
        {
            return true;
        }

        if (LinearArrayOf(index.Receiver, linear, scope) is not { Items: var items, Element: var element }
            // Making the new row takes much more time than testing where it goes.
            || (element.Name == "Array" && linear.Targets.Contains(index))
            || LinearIndexOf(index.Index, linear, scope) is not { } form || !CanBeIndex(form)
            || IntervalOf(form, linear, state) is not { } interval || BaseOf(form, linear) is not { } known)
        {
            return false;
        }

        var row = linear.Rows.Find(row => row.Items == items && row.Base == known);
        if (row is null)
        {
            row = new LinearElements(items, known, linear.Rows.Count);
            linear.Rows.Add(row);
        }

        var offset = known.OffsetOf(form);
        var (low, high, canBeNegative) = row.Used.GetValueOrDefault(interval, (offset, offset, false));
        row.Used[interval] = (Math.Min(low, offset), Math.Max(high, offset), canBeNegative || form.Range.Min < 0);
        if (linear.Range is not null && interval.IsWhole && (row.Anchor is null || offset == 0))
        {
            row.Anchor = offset;
        }

        linear.Elements[index] = (row, offset);
        AddTests(linear, interval, form, static (index, value, tests) => index.AddElementTests(value, tests));
        return true;
    }

    /// <summary>Returns the indexes that only differ from one in a number that is not very large, or null when the loop has too many.</summary>
    private static LinearBase? BaseOf(LinearIndex form, LinearLoop linear)
    {
        var known = linear.Bases.Find(each => each.Form.Variable == form.Variable && each.Form.Slope.IsSame(form.Slope) && each.Form.Fixed.IsNear(form.Fixed)
            && Int128.Abs((Int128)form.Fixed.Offset - each.Form.Fixed.Offset) <= MaximumLinearOffset);
        if (known is not null || linear.Bases.Count == MaximumBases)
        {
            return known;
        }

        var number = linear.Bases.Count;
        var position = form.Variable is not { } name ? null
            : linear.Range is null ? form.Slope.Constant == 1 ? linear.Counters[name].Name : $"({linear.Counters[name].Name} * {linear.Name("Slope", number)})"
            : form.Slope.Constant == 1 ? linear.Position
            : linear.Bases.Find(each => each.Form.Slope.IsSame(form.Slope))?.Position ?? linear.Name("Position", number);
        known = new LinearBase(form, linear.Range is null && form.Fixed.Constant is not null ? null : linear.Name("Base", number), position);
        linear.Bases.Add(known);
        return known;
    }

    /// <summary>Adds what the program tests about an index with the first and with the last value of its variable.</summary>
    private static void AddTests(LinearLoop linear, LoopInterval interval, LinearIndex index, Action<LinearIndex, string, List<string>> add)
    {
        var tests = new List<string>();
        add(index, interval.Low!.Code, tests);
        if (index.Variable is not null)
        {
            add(index, interval.High!.Code, tests);
        }

        AddTests(linear, interval, tests);
    }

    private static void AddTests(LinearLoop linear, LoopInterval interval, List<string> tests)
    {
        if (tests.Count == 0)
        {
            return;
        }

        if (!interval.IsWhole && interval is { Low: { } low, High: { } high })
        {
            // No iteration gets there when there is no value between the limits.
            linear.Add($"({low.Code} > {high.Code} || ({string.Join(" && ", tests)}))");
            return;
        }

        tests.ForEach(linear.Add);
    }

    /// <summary>Adds the tests that show that the elements of a loop exist, or returns false when none of them changes with it.</summary>
    private static bool TryAddTests(LinearLoop linear)
    {
        if (!linear.Rows.Exists(static row => row.Base.Position is not null))
        {
            return false;
        }

        foreach (var row in linear.Rows)
        {
            foreach (var (interval, (low, high, canBeNegative)) in row.Used)
            {
                AddTests(linear, interval, ElementTests(row, interval, canBeNegative ? low : null, high));
            }
        }

        return true;
    }

    /// <summary>Returns the tests that show that the elements of a row exist for all the values of its variable.</summary>
    /// <param name="low">The lowest of the indexes, or null when none can be negative.</param>
    /// <param name="high">The highest of the indexes.</param>
    private static List<string> ElementTests(LinearElements row, LoopInterval interval, long? low, long high)
    {
        var tests = new List<string>();
        var form = row.Base.Form;
        var (first, last) = (interval.Low!, interval.High!);
        switch (form.Slope.Constant)
        {
            case >= 0:
                AddLow(first);
                AddHigh(last);
                break;
            case < 0:
                AddLow(last);
                AddHigh(first);
                break;
            default:
                // Nobody knows in which direction the index goes.
                AddLow(first);
                AddLow(last);
                AddHigh(first);
                AddHigh(last);
                break;
        }

        return tests;

        void AddLow(LoopLimit limit)
        {
            if (low is { } distance && !IsPositive(limit, distance))
            {
                tests.Add($"{Moved(form.Code(limit.Code), distance)} >= 0");
            }
        }

        // The compiler knows some of the indexes, as the last one of a loop that goes down to zero.
        bool IsPositive(LoopLimit limit, long distance) => limit.Name is null && form.Slope.Constant is { } slope && form.Fixed.Constant is { } start
            && ((Int128)slope * limit.Distance) + start + distance >= 0;

        void AddHigh(LoopLimit limit) => tests.Add($"{Moved(form.Code(limit.Code), high)} < (long){row.Items}.Length");
    }

    /// <summary>Returns the code of a number that is some units after another one.</summary>
    private static string Moved(string code, long distance) => distance switch
    {
        0 => code,
        > 0 => $"{code} + {distance.ToString(CultureInfo.InvariantCulture)}",
        // The opposite of this number is not a Long.
        long.MinValue => $"{code} + {LinearIndex.Literal(distance)}",
        _ => $"{code} - {(-distance).ToString(CultureInfo.InvariantCulture)}"
    };
}
