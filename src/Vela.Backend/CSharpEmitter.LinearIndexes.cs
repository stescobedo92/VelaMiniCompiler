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
    // With fewer iterations, the tests before the loop cost as much as the ones that they save.
    private const int MinimumLinearIterations = 2;

    // Two indexes that are farther from each other than this do not share a reference.
    private const long MaximumLinearOffset = 1 << 20;

    // The body is written twice, so a very long one is not worth it.
    private const int MaximumLinearCode = 40_000;

    private const string ElementAt = "global::System.Runtime.CompilerServices.Unsafe.Add";

    // The loop that is being written without the tests of its indexes.
    private LinearLoop? _linearLoop;

    /// <summary>The values that a variable can have at one point of the body.</summary>
    /// <param name="Low">The code of the first value, as a Long, or null when nothing limits it.</param>
    /// <param name="High">The code of the last value, as a Long, or null when nothing limits it.</param>
    /// <param name="IsWhole">Whether the variable has all of them, or they come from the condition of the loop.</param>
    /// <param name="Changes">A number that identifies the last statement that has changed the variable.</param>
    private sealed record LoopInterval(string? Low, string? High, bool IsWhole, int Changes = 0)
    {
        /// <summary>Gets the values of an index that does not depend on any variable.</summary>
        public static LoopInterval Always { get; } = new("0L", "0L", IsWhole: true);

        public bool HasLimits => Low is not null && High is not null;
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
    /// <param name="Name">The C# variable that has its value with 64 bits.</param>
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

    /// <summary>What is known about a variable at one point of the function, or null when it is nothing.</summary>
    private sealed record KnownRange(VariableSymbol Variable, ValueRange? Range);

    /// <summary>What the compiler knows about the indexes of a loop.</summary>
    private sealed class LinearLoop(string prefix, LinearRange? range)
    {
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

        public Dictionary<IndexExpressionSyntax, (LinearElements Row, long Offset)> Elements { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets the variables of the body that have an index, by the expression that gives them their value.</summary>
        public Dictionary<ExpressionSyntax, (LinearBase Base, long Offset)> Values { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets what the program tests before the loop.</summary>
        public List<string> Tests { get; } = [];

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
    /// <param name="start">The C# variable with the first value of the loop.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    /// <param name="stride">The values that the step can have, all of them on the same side of zero.</param>
    /// <param name="step">The step, when it is a number.</param>
    private LinearLoop? LinearForOf(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end, ValueRange stride, int? step)
    {
        var numbers = variable.Range ?? ValueRange.Int;
        if (!variable.Type.IsSameAs(VelaType.Int) || (numbers.Max - numbers.Min) / Math.Abs((long)(step ?? 1)) < MinimumLinearIterations - 1 || !MayHaveLinearIndexes(loop.Body))
        {
            return null;
        }

        var prefix = "__velaLinear" + identifier;
        var linearRange = new LinearRange(start, end, range.IsInclusive, prefix + "Last", step, "__velaRangeStep" + identifier, stride.Min > 0);
        var linear = new LinearLoop(prefix, linearRange);
        var name = loop.Syntax.Identifier.Text;
        HideAssigned(linear, loop.Body);
        linear.Names[name] = LinearIndex.OfVariable(name, numbers);
        var (first, last) = (linearRange.First, linearRange.Last);
        var state = new LoopState { [name] = linearRange.IsForward ? new LoopInterval(first, last, IsWhole: true) : new LoopInterval(last, first, IsWhole: true) };
        _ = WithoutTrace(() =>
        {
            _ = FindLinear(loop.Body, linear, state, scope);
            return null;
        });
        return TryAddTests(linear) ? linear : null;
    }

    /// <summary>Returns the copy of a <c>for</c> loop that does not test its indexes, or null when it is not worth it.</summary>
    private string? LinearForText(HirFor loop, RangeExpressionSyntax range, LinearLoop linear, Scope scope, VariableSymbol variable, VelaType returnType) =>
        WithoutTrace(() =>
        {
            _writer.WriteLine(LastNumber(linear.Range!));
            _writer.WriteLine($"if ({LinearCondition(linear)})");
            WriteLinearLoop(
                linear,
                LinearHeader(linear),
                [LinearBinding(linear, variable)],
                loop.Body,
                range is { Step: null, IsInclusive: false } ? loop.Syntax.Identifier.Text : null,
                scope,
                returnType);
            return string.Empty;
        });

    /// <summary>
    /// Returns the copy of a <c>while</c> loop that does not test its indexes, or null when it has none that the program can
    /// test before it.
    /// </summary>
    /// <param name="before">What was known about the variables of the loop before the normal one was written.</param>
    private string? LinearWhileText(HirWhile loop, Scope scope, VelaType returnType, IReadOnlyList<KnownRange> before)
    {
        if (_diagnostics.HasErrors)
        {
            return null;
        }

        var after = RangesOfAssigned(loop.Syntax, scope);
        RestoreRanges(before, scope);
        var outerSums = EnterLoop(loop.Syntax, scope, scope, iterations: null);
        try
        {
            var linear = new LinearLoop("__velaLinear" + _rangeIdentifier.ToString(CultureInfo.InvariantCulture), null);
            HideAssigned(linear, loop.Syntax);
            FindCounters(loop.Syntax, linear, scope);
            if (linear.Counters.Count == 0 || LinearWhileText(loop, linear, scope, returnType) is not { } text)
            {
                return null;
            }

            _rangeIdentifier++;
            return text;
        }
        finally
        {
            LeaveLoop(outerSums, scope);
            RestoreRanges(after, scope);
        }
    }

    private string? LinearWhileText(HirWhile loop, LinearLoop linear, Scope scope, VelaType returnType) =>
        WithoutTrace(() =>
        {
            var state = new LoopState();
            foreach (var (name, counter) in linear.Counters)
            {
                var value = "(long)" + counter.Symbol.CSharpCode;
                state[name] = counter.Grows ? new LoopInterval(value, null, IsWhole: true) : new LoopInterval(null, value, IsWhole: true);
            }

            linear.IsCondition = true;
            var body = FindLinearOfCondition(loop.Condition, linear, state, scope).Then;
            linear.IsCondition = false;
            _ = FindLinear(loop.Body, linear, body, scope);
            var used = linear.UsedCounters.ToArray();
            if (Array.Exists(used, counter => linear.Changes.Values.Count(change => linear.Counters[change.Counter] == counter) != counter.Statements) || !TryAddTests(linear))
            {
                return null;
            }

            // These tests go first, because they fail in a loop that has few iterations or none.
            linear.Tests.InsertRange(0, used.Select(counter => body[counter.Form.Variable!]).Where(static interval => interval.HasLimits)
                .Select(static interval => $"{interval.High} - {interval.Low} >= {(MinimumLinearIterations - 1).ToString(CultureInfo.InvariantCulture)}"));

            var names = used.Select(static counter => counter.Symbol.CSharpCode).ToArray();
            _writer.WriteLine($"if ({LinearCondition(linear)})");
            try
            {
                foreach (var counter in used)
                {
                    counter.Symbol.CSharpCode = "(int)" + counter.Name;
                }

                _linearLoop = linear;
                var condition = EmitExpression(loop.Condition, scope).Code;
                foreach (var counter in used)
                {
                    counter.Symbol.CSharpCode = counter.Alias;
                }

                var bodyScope = new Scope(scope);
                Assume(loop.Condition, true, bodyScope);
                WriteLinearLoop(
                    linear,
                    $"while ({condition})",
                    [.. used.Select(static counter => $"int {counter.Alias} = (int){counter.Name};")],
                    loop.Body,
                    cursor: null,
                    bodyScope,
                    returnType,
                    [.. used.Zip(names, static (counter, name) => $"nint {counter.Name} = {name};")],
                    [.. used.Zip(names, static (counter, name) => $"{name} = (int){counter.Name};")]);
            }
            finally
            {
                foreach (var (counter, name) in used.Zip(names))
                {
                    counter.Symbol.CSharpCode = name;
                }
            }

            return string.Empty;
        });

    /// <summary>Whether a <c>while</c> loop is one that the compiler can write twice.</summary>
    private bool MayHaveLinearIndexes(HirWhile loop) =>
        // The variables of the loop are up to date only after it, which a failure must not reveal.
        !_hasClosures && !_hasHandlers && MayHaveLinearIndexes(loop.Condition) && MayHaveLinearIndexes(loop.Body);

    /// <summary>Returns what is known here about the variables that a loop assigns.</summary>
    private static IReadOnlyList<KnownRange> RangesOfAssigned(SyntaxNode loop, Scope scope) =>
        [.. NamesAssigned(loop).Distinct(StringComparer.Ordinal).Select(name => scope.TryLookup(name, out var variable) ? variable : null).OfType<VariableSymbol>()
            .Select(variable => new KnownRange(variable, scope.TryGetFact(variable, out var range) ? range : null))];

    private static void RestoreRanges(IReadOnlyList<KnownRange> known, Scope scope)
    {
        foreach (var (variable, range) in known)
        {
            scope.Forget(variable);
            if (range is { } values)
            {
                scope.SetFact(variable, values);
            }
        }
    }

    private static IEnumerable<string> NamesAssigned(SyntaxNode loop) =>
        OperationTree.Walk(loop).OfType<AssignmentExpressionSyntax>().Select(static assignment => assignment.Target).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text);

    /// <summary>Whether a loop is one that the compiler can write twice: it has no loop inside, and nothing else is written in parts.</summary>
    private bool MayHaveLinearIndexes(SyntaxNode body) =>
        _optimize && _semantic is null && !_isEmittingAsyncFunction && !_isInBatch && !_hasShortRows && !_localStorage && _linearLoop is null && _keptLoop is null && _group is null
        && !_diagnostics.HasErrors && !OperationTree.Walk(body).Any(static node => node is ForStatementSyntax or WhileStatementSyntax);

    /// <summary>
    /// Runs an action that emits code only to look at it or to write the body again. Its lines are the result, unless the
    /// action returns null, and nothing else remains of it.
    /// </summary>
    private string? WithoutTrace(Func<string?> action)
    {
        var start = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            return action() is null || _diagnostics.HasErrors || _writer.Length - start > MaximumLinearCode ? null : _writer.Since(start);
        }
        finally
        {
            _linearLoop = null;
            _writer.Truncate(start);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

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
                || !scope.TryLookup(changes.Key, out var variable) || variable is not { Kind: BindingKind.Local, Mutable: true, Shared: null }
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
                    if (form is not null && Unwrap(let.Initializer) is BinaryExpressionSyntax && IntervalOf(form, linear, state) is { } interval && BaseOf(form, linear) is { } known)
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
        foreach (var name in linear.Names.Where(each => each.Value?.Variable == counter && each.Value != linear.Counters[counter].Form).Select(static each => each.Key).ToArray())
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
            AddTests(linear, interval, [$"VelaLoops.IsInt({Moved(limit, step)})"]);
        }

        HideOldValues(linear, name);
        linear.Changes[change] = (name, step, limit is not null);
        return state.With(name, interval with { Low = After(interval.Low), High = After(interval.High), Changes = linear.Changes.Count });

        string? After(string? value) => value is null ? null : $"({Moved(value, step)})";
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
                    one.Low is null || other.Low is null ? null : one.Low == other.Low ? one.Low : $"global::System.Math.Min({one.Low}, {other.Low})",
                    one.High is null || other.High is null ? null : one.High == other.High ? one.High : $"global::System.Math.Max({one.High}, {other.High})",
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

        // The lowest and the highest value of the other side.
        var (lowest, highest) = (string.Empty, string.Empty);
        var isFixed = other.Slope.IsZero;
        if (!isFixed && other.Variable is { } second)
        {
            var values = state[second];
            var grows = other.Slope.Constant == (isOpposite ? -1 : 1);
            var sign = grows ? " + " : " - ";
            lowest = (grows ? values.Low : values.High) is { } low ? sign + low : null;
            highest = (grows ? values.High : values.Low) is { } high ? sign + high : null;
        }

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

        LoopState From(long distance) => lowest is null || (lowest.Length == 0 && limit.Constant is { } least && (Int128)least + distance <= index.VariableRange.Min) ? state
            : state.With(name, before with { Low = Highest(before.Low, Moved(limit.Code, distance) + lowest), IsWhole = linear.IsCondition });

        LoopState To(long distance) => highest is null || (highest.Length == 0 && limit.Constant is { } most && (Int128)most + distance >= index.VariableRange.Max) ? state
            : state.With(name, before with { High = Lowest(before.High, Moved(limit.Code, distance) + highest), IsWhole = linear.IsCondition });

        LoopState Only() => state.With(name, before with { Low = Highest(before.Low, limit.Code), High = Lowest(before.High, limit.Code), IsWhole = linear.IsCondition });

        // Without the first or the last value, the next one takes its place.
        LoopState Except() => state.With(name, before with
        {
            Low = before.Low is { } first ? $"VelaLoops.FirstAfter({first}, {limit.Code})" : null,
            High = before.High is { } final ? $"VelaLoops.LastBefore({final}, {limit.Code})" : null,
            IsWhole = linear.IsCondition
        });

        static string Highest(string? known, string found) => known is null ? $"({found})" : $"global::System.Math.Max({known}, {found})";

        static string Lowest(string? known, string found) => known is null ? $"({found})" : $"global::System.Math.Min({known}, {found})";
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
        if (index.Receiver is not NameExpressionSyntax { Identifier.Text: var array } || linear.Names.ContainsKey(array)
            || !scope.TryLookup(array, out var variable) || variable.Items is not { } items
            || LinearIndexOf(index.Index, linear, scope) is not { } form || form.Range.Max < 0 || form.Range.Min >= Array.MaxLength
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

    /// <summary>Returns the indexes that only differ from one in a number, or null when the number is too large.</summary>
    private static LinearBase? BaseOf(LinearIndex form, LinearLoop linear)
    {
        var known = linear.Bases.Find(each => each.Form.Variable == form.Variable && each.Form.Slope.IsSame(form.Slope) && each.Form.Fixed.IsNear(form.Fixed));
        if (known is not null)
        {
            return Int128.Abs((Int128)form.Fixed.Offset - known.Form.Fixed.Offset) <= MaximumLinearOffset ? known : null;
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
        add(index, interval.Low!, tests);
        if (index.Variable is not null)
        {
            add(index, interval.High!, tests);
        }

        AddTests(linear, interval, tests);
    }

    private static void AddTests(LinearLoop linear, LoopInterval interval, List<string> tests)
    {
        if (tests.Count == 0)
        {
            return;
        }

        if (!interval.IsWhole && interval.HasLimits)
        {
            // No iteration gets there when there is no value between the limits.
            linear.Add($"({interval.Low} > {interval.High} || ({string.Join(" && ", tests)}))");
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
        var (first, last) = (form.Code(interval.Low!), form.Code(interval.High!));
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

        void AddLow(string index)
        {
            if (low is { } distance)
            {
                tests.Add($"{Moved(index, distance)} >= 0");
            }
        }

        void AddHigh(string index) => tests.Add($"{Moved(index, high)} < {row.Items}.Length");
    }

    /// <summary>Returns the code of a number that is some units after another one.</summary>
    private static string Moved(string code, long distance) => distance switch
    {
        0 => code,
        > 0 => $"{code} + {distance.ToString(CultureInfo.InvariantCulture)}",
        _ => $"{code} - {(-(Int128)distance).ToString(CultureInfo.InvariantCulture)}"
    };

    /// <summary>Writes a loop that uses the elements directly, in the block of the condition that has the tests.</summary>
    /// <param name="bindings">The lines that declare the variables of the loop.</param>
    /// <param name="cursor">The variable of a loop over consecutive numbers, or null.</param>
    /// <param name="before">The lines that declare what the loop needs.</param>
    /// <param name="after">The lines that give the variables of the program their last value.</param>
    private void WriteLinearLoop(
        LinearLoop linear, string header, string[] bindings, BlockSyntax body, string? cursor, Scope scope, VelaType returnType, string[]? before = null, string[]? after = null)
    {
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var line in (before ?? []).Concat(LinearDeclarations(linear)))
        {
            _writer.WriteLine(line);
        }

        _writer.WriteLine(header);
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var binding in bindings)
        {
            _writer.WriteLine(binding);
        }

        WriteListsAhead(body, cursor, scope);
        _linearLoop = linear;
        _loopDepth++;
        _ = EmitBlock(body, scope, returnType, isTailBlock: false);
        _loopDepth--;
        _writer.Unindent();
        _writer.WriteLine("}");
        foreach (var line in after ?? [])
        {
            _writer.WriteLine(line);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>Returns the declaration of the last value of a loop. If only the program knows the step, it can be a little after it.</summary>
    private static string LastNumber(LinearRange range)
    {
        var last = $"(long){range.End}{(range.IsInclusive ? string.Empty : range.IsForward ? " - 1" : " + 1")}";
        return range.Step is { } step and not (1 or -1)
            ? $"long {range.Last} = {range.First} + (({last} - {range.First}) / {LinearIndex.Literal(step)} * {LinearIndex.Literal(step)});"
            : $"long {range.Last} = {last};";
    }

    /// <summary>Returns the condition that shows that the elements of a loop exist, which computes with 64 bits.</summary>
    private static string LinearCondition(LinearLoop linear) =>
        $"unchecked({string.Join(" && ", linear.Range is { } range ? linear.Tests.Prepend(EnoughNumbers(range)) : linear.Tests)})";

    /// <summary>Returns the test that a loop has enough iterations.</summary>
    private static string EnoughNumbers(LinearRange range)
    {
        var distance = range.IsForward ? $"{range.Last} - {range.First}" : $"{range.First} - {range.Last}";
        return range.Step is { } step
            ? $"{distance} >= {(Math.Abs(step) * (MinimumLinearIterations - 1)).ToString(CultureInfo.InvariantCulture)}"
            : $"{distance} >= {(range.IsForward ? MinimumLinearIterations - 1 : 1 - MinimumLinearIterations).ToString(CultureInfo.InvariantCulture)}L * {range.StepCode}";
    }

    /// <summary>Returns the lines before the loop. The references are to elements that the tests have found.</summary>
    private static IEnumerable<string> LinearDeclarations(LinearLoop linear)
    {
        foreach (var (each, number) in linear.Bases.Select(static (each, number) => (each, number)))
        {
            if (each.Start is { } start)
            {
                yield return $"long {start} = unchecked({(linear.Range is { } range ? each.Form.Code(range.First) : each.Form.Fixed.Code)});";
            }

            if (linear.Range is null && each.Form is { Variable: not null, Slope.Constant: not 1 })
            {
                yield return $"nint {linear.Name("Slope", number)} = unchecked((nint)({each.Form.Slope.Code}));";
            }
        }

        foreach (var row in linear.Rows.DistinctBy(linear.ReferenceOf))
        {
            yield return $"ref var {linear.ReferenceOf(row)} = ref VelaLoops.Element({row.Items}, {(row.Anchor is { } anchor ? Moved(row.Base.Start!, anchor) : "0")});";
        }

        foreach (var each in Moving(linear))
        {
            yield return $"nint {each.Position}Step = unchecked((nint)(({each.Form.Slope.Code}) * {(linear.Range!.Step is { } step ? LinearIndex.Literal(step) : linear.Range.StepCode)}));";
        }
    }

    /// <summary>Returns one index of a <c>for</c> loop for each amount other than its step by which an iteration changes some of them.</summary>
    private static IEnumerable<LinearBase> Moving(LinearLoop linear) => linear.Range is null ? []
        : linear.Bases.Where(each => each.Position is { } position && position != linear.Position).DistinctBy(static each => each.Position);

    /// <summary>Returns the line that starts a <c>for</c> loop, which counts from zero.</summary>
    private static string LinearHeader(LinearLoop linear)
    {
        var range = linear.Range!;
        var moving = Moving(linear).ToArray();
        var (position, end) = (linear.Position, linear.Position + "End");
        var declared = string.Concat(moving.Select(static each => $", {each.Position} = 0"));

        // The last one can be after the end of the array, or anywhere when no iteration uses its elements.
        var advanced = string.Concat(moving.Select(static each => $", {each.Position} = unchecked({each.Position} + {each.Position}Step)"));
        var advance = range.Step switch
        {
            1 => position + "++",
            { } step => $"{position} += {step.ToString(CultureInfo.InvariantCulture)}",
            _ => $"{position} += (nint){range.StepCode}"
        };
        return $"for (nint {position} = 0, {end} = (nint)({range.Last} - {range.First}){(range.IsForward ? " + 1" : " - 1")}{declared}; {position} {(range.IsForward ? "<" : ">")} {end}; {advance}{advanced})";
    }

    /// <summary>Returns the line that declares the variable of a <c>for</c> loop.</summary>
    private static string LinearBinding(LinearLoop linear, VariableSymbol variable) => $"int {variable.CSharpCode} = (int)({linear.Range!.Start} + {linear.Position});";

    /// <summary>Returns the code of an element that the tests before the loop have found, or null for any other one.</summary>
    private string? LinearElement(SyntaxNode source)
    {
        if (_linearLoop is not { } linear || source is not IndexExpressionSyntax index || !linear.Elements.TryGetValue(index, out var element))
        {
            return null;
        }

        var (row, offset) = element;
        var distance = row.Anchor is not { } anchor ? $"(nint)({row.Base.CodeOf(offset)})"
            : row.Base.Position is { } position ? Moved(position, offset - anchor)
            : (offset - anchor).ToString(CultureInfo.InvariantCulture);
        return $"{ElementAt}(ref {linear.ReferenceOf(row)}, {distance})";
    }

    /// <summary>Returns the reading of an element that exists, which can keep the code that repeats it after a failure.</summary>
    private static ExpressionResult LinearRead(ExpressionResult read, string element, VelaType collection)
    {
        if (IsReal(read.Type) && read.Pure is { MayBeMissing: false })
        {
            // An assignment that waits for a test has the value of this element.
            return read;
        }

        return read with
        {
            Code = element,
            CheckedCode = read.CheckedCode,
            Pure = IsReal(read.Type) ? new PureValue(element) { Reads = read.Pure?.Reads ?? [collection + "[]"] } : null
        };
    }

    /// <summary>Returns the value of a variable of the body that is an index, when the tests before the loop have shown that it fits.</summary>
    private ExpressionResult LinearValue(ExpressionSyntax initializer, ExpressionResult value)
    {
        if (_linearLoop is not { } linear || !linear.Values.TryGetValue(initializer, out var known))
        {
            return value;
        }

        var code = $"(int)({known.Base.CodeOf(known.Offset)})";
        return value with { Code = code, CheckedCode = value.CheckedCode, Pure = new PureValue(code), Wide = null, Whole = null };
    }

    /// <summary>Writes a statement that changes a counter of the loop, or returns false for any other one.</summary>
    private bool TryWriteCounter(ExpressionResult assignment, SyntaxNode source)
    {
        if (_linearLoop is not { } linear || source is not AssignmentExpressionSyntax change || !linear.Changes.TryGetValue(change, out var known))
        {
            return false;
        }

        var counter = linear.Counters[known.Counter];
        if (!linear.UsedCounters.Contains(counter))
        {
            return false;
        }

        FlushGroup();
        if (known.IsTested)
        {
            _writer.WriteLine($"{counter.Name} = {Moved(counter.Name, known.Distance)};");
            _writer.WriteLine($"{counter.Alias} = (int){counter.Name};");
        }
        else
        {
            _writer.WriteLine($"{assignment.Code};");
            _writer.WriteLine($"{counter.Name} = {counter.Alias};");
        }

        return true;
    }
}
