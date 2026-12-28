using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private int _arenaLength;
    private bool _localStorage;
    private bool _hasFlags;
    private bool _canUseStack;

    private const string FilledFlags = "Filled flags with one call";

    // Local storage cannot be passed, returned, boxed, captured or shared with another thread. Inspect
    // every use after the declaration. A shadowing declaration can only make this test more conservative.
    private static bool OnlyIndexed(string name, ReadOnlySpan<HirStatement> following)
    {
        var seen = false;
        foreach (var statement in following)
        {
            foreach (var node in OperationTree.Walk(statement.Source))
            {
                if (node is LambdaExpressionSyntax or DeferStatementSyntax)
                {
                    return false;
                }

                if (node is IndexExpressionSyntax { Receiver: NameExpressionSyntax receiver } && receiver.Identifier.Text == name)
                {
                    seen = true;
                }

                if (node is IndexExpressionSyntax or MemberAccessExpressionSyntax { Member.Text: "length" })
                {
                    // An index expression can also read the variable as the index itself.
                    if (node is IndexExpressionSyntax { Index: NameExpressionSyntax index } && index.Identifier.Text == name)
                    {
                        return false;
                    }

                    continue;
                }

                foreach (var child in OperationTree.Children(node))
                {
                    if (child is NameExpressionSyntax read && read.Identifier.Text == name)
                    {
                        return false;
                    }
                }
            }
        }

        return seen;
    }

    private bool TryScratch(HirBinding local, VariableSymbol symbol, ExpressionResult value, ReadOnlySpan<HirStatement> following)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _options.Profile || _options.DebugHooks || _options.Coverage
            || _loopDepth != 0 || _isEmittingAsyncFunction || _tailFunction is not null || symbol.Mutable
            || value.Type is not { Name: "Array", TypeArguments: [var element] }
            || !symbol.Type.IsSameAs(value.Type)
            || local.Initializer is not CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Array" }, Arguments: [var length] }
            || element.Name is not ("Bool" or "Int") || !OnlyIndexed(local.Name.Text, following))
        {
            return false;
        }

        if (element.Name == "Bool")
        {
            const string prefix = "new VelaArray<bool>(";
            // An index that overflows must also be outside, so the array cannot be longer than those of .NET.
            if (value.FixedLength is < 1024 || value.FixedLength > Array.MaxLength || !value.Code.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            symbol.IsFlags = true;
            _hasFlags = true;
            if (FlagPlaces.AreBetterInBytes(local.Name.Text, following, call => CalledFunction(call) is { } function && CanExpand(call, function) ? (function, OnlyResult(function)!) : null))
            {
                Decision(local.Syntax, true, "Kept a Bool array in bytes, because a loop uses flags that are near each other");
                return false;
            }

            FlushGroup();
            _writer.WriteLine($"var {symbol.CSharpCode} = new VelaPackedFlags({value.Code[prefix.Length..]};");
            Decision(local.Syntax, true, "Packed a non-escaping Bool array into words");
        }
        else
        {
            if (length.Expression is not LiteralExpressionSyntax || value.FixedLength is not (>= 1 and <= 16384 and var count)
                || count + _arenaLength > 16384)
            {
                return false;
            }

            _arenaLength += count;
            FlushGroup();
            symbol.IsSpan = true;
            _writer.WriteLine($"var {symbol.CSharpCode} = __velaArena.Take({count.ToString(CultureInfo.InvariantCulture)});");
            Decision(local.Syntax, true, "Replaced an unaliased Int array with a scoped span");
        }

        _localStorage = true;
        return true;
    }

    /// <summary>
    /// Returns the condition that does all the work of a loop that only writes the same flag at regular distances in an
    /// array of flags, or null when the loop does something else:
    /// <code>
    /// for y in 0..height {
    ///     cells[y * width + x] = true;
    /// }
    /// </code>
    /// The condition is false, before any write, when the loop is short or a position could be outside. Then the loop runs,
    /// and reports the failure. The loop has already been emitted, without errors.
    /// </summary>
    /// <param name="write">The only statement of the body that writes in memory.</param>
    /// <param name="name">The name of the variable that counts.</param>
    /// <param name="scope">The scope of the body.</param>
    /// <param name="identifier">The number that makes the names of the new C# variables unique.</param>
    /// <param name="start">The C# code of the first value of the variable.</param>
    /// <param name="bounds">The C# code of the end, the step and whether the end is included.</param>
    private string? FlagFill(StatementSyntax write, string name, Scope scope, string identifier, string start, string bounds)
    {
        if (FlagTarget(write, scope) is not { } flags
            || write is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: IndexExpressionSyntax target } assignment }
            || !scope.TryLookup(name, out var counter) || !counter.Type.IsSameAs(VelaType.Int)
            || CountUses(target.Index, name) == 0 || !IsStraight(target.Index, name) || !IsPlainArithmetic(target.Index)
            || Unwrap(assignment.Value) is not (NameExpressionSyntax or LiteralExpressionSyntax))
        {
            return null;
        }

        // The loop has already reported the warnings of these expressions.
        var diagnostics = _diagnostics.Items.Count;

        // The body changes no other variable, so the flag is the same in all the iterations.
        var value = EmitExpression(assignment.Value, scope);
        var (second, last) = ("__velaSecond" + identifier, "__velaLast" + identifier);
        var fill = value.Type.IsSameAs(VelaType.Bool) && PositionAt(start) is { } first && PositionAt(second) is { } next && PositionAt(last) is { } end
            ? $"VelaRange.TryBounds({start}, {bounds}, out int {second}, out int {last}) && {flags.CSharpCode}.TryFill({first}, {next}, {end}, {value.Code})"
            : null;
        _diagnostics.Truncate(diagnostics);
        return fill;

        // An operation that overflows gives a position outside any array.
        string? PositionAt(string number) => ElementIndex(EmitExpression(target.Index, IterationScope(scope, name, counter, number)));
    }

    /// <summary>Returns the array of flags that a statement writes in, or null when it does something else.</summary>
    private static VariableSymbol? FlagTarget(StatementSyntax write, Scope scope) =>
        write is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: IndexExpressionSyntax { Receiver: NameExpressionSyntax array } } }
            && scope.TryLookup(array.Identifier.Text, out var flags) && flags.IsFlags ? flags : null;

    /// <summary>
    /// Whether an Int changes by the same amount each time that a variable does. All its operations are exact between two
    /// values of the variable if they are in both.
    /// </summary>
    private static bool IsStraight(ExpressionSyntax expression, string name) => CountUses(expression, name) == 0 || expression switch
    {
        NameExpressionSyntax => true,
        ParenthesizedExpressionSyntax group => IsStraight(group.Expression, name),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum => IsStraight(sum.Left, name) && IsStraight(sum.Right, name),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Star } product => (CountUses(product.Left, name) == 0 && IsStraight(product.Right, name))
            || (CountUses(product.Right, name) == 0 && IsStraight(product.Left, name)),
        _ => false
    };

    /// <summary>Writes the condition of a loop over numbers before the loop, which then only runs when the condition is false.</summary>
    /// <param name="values">The values that the variable of the loop can have.</param>
    /// <param name="stride">The values that the step can have.</param>
    private bool TryFillBeforeRange(HirFor loop, RangeExpressionSyntax range, Scope scope, string identifier, int loopStart, ValueRange values, ValueRange stride)
    {
        // VelaRange.TryBounds always refuses a loop with 16 iterations or fewer.
        var shortestStep = Int128.Max(1, Int128.Max(stride.Min, -(Int128)stride.Max));
        if (!_hasFlags || IterationsOver(values) <= 16 * shortestStep)
        {
            return false;
        }

        // The counter of the loop can be a Long, but the three numbers of the range are Int when the variable is.
        var bounds = $"(int)__velaRangeEnd{identifier}, {(range.Step is null ? "1" : "(int)__velaRangeStep" + identifier)}, {(range.IsInclusive ? "true" : "false")}";
        if (loop.Body.Statements is not [var write]
            || FlagFill(write, loop.Syntax.Identifier.Text, scope, identifier, "(int)__velaRangeStart" + identifier, bounds) is not { } fill)
        {
            return false;
        }

        Decision(loop.Syntax, true, FilledFlags);
        var normalLoop = _writer.Since(loopStart);
        _writer.Truncate(loopStart);
        _writer.WriteLine($"if (!({fill}))");
        _writer.WriteLine("{");
        _writer.AppendGenerated(normalLoop);
        _writer.WriteLine("}");
        return true;
    }

    /// <summary>
    /// Does the same for a loop that counts by itself:
    /// <code>
    /// while j &lt;= limit {
    ///     flags[j] = true;
    ///     j += step;
    /// }
    /// </code>
    /// The variable gets its last value inside the loop, which repeats that write, adds the step with its check, and ends.
    /// </summary>
    private void FillBeforeWhile(HirWhile loop, Scope scope, Scope bodyScope, int loopStart)
    {
        if (loop.Body.Statements is not [var write, ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax counter } advance }]
            || FlagTarget(write, bodyScope) is null
            || AddedValue(advance) is not var (operation, step)
            || Unwrap(loop.Condition) is not BinaryExpressionSyntax { Left: NameExpressionSyntax tested } condition || tested.Identifier.Text != counter.Identifier.Text
            || (operation, condition.OperatorToken.Kind) is not (("+", TokenKind.Less or TokenKind.LessOrEqual) or ("-", TokenKind.Greater or TokenKind.GreaterOrEqual))
            || !scope.TryLookup(counter.Identifier.Text, out var variable) || variable is not { Mutable: true, Kind: BindingKind.Local, Shared: null }
            || FixedNumber(condition.Right) is not { } end || FixedNumber(step) is not { } distance)
        {
            return;
        }

        var identifier = _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
        var isInclusive = condition.OperatorToken.Kind is TokenKind.LessOrEqual or TokenKind.GreaterOrEqual;
        var bounds = $"{end}, {(operation == "+" ? distance : $"unchecked(-({distance}))")}, {(isInclusive ? "true" : "false")}";
        if (FlagFill(write, counter.Identifier.Text, bodyScope, identifier, variable.CSharpCode, bounds) is not { } fill)
        {
            return;
        }

        Decision(loop.Syntax, true, FilledFlags);
        var normalLoop = _writer.Since(loopStart);
        _writer.Truncate(loopStart);

        // Without the first test, a step with the wrong sign would look like a loop that counts the other way.
        _writer.WriteLine($"if ({variable.CSharpCode} {condition.OperatorToken.Text} {end} && {fill})");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{variable.CSharpCode} = __velaLast{identifier};");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.AppendGenerated(normalLoop);

        // Code that can run before the loop, because it cannot fail and the body does not change what it reads.
        string? FixedNumber(ExpressionSyntax number)
        {
            if (CountUses(number, counter.Identifier.Text) > 0 || !IsPlainArithmetic(number))
            {
                return null;
            }

            var diagnostics = _diagnostics.Items.Count;
            var value = EmitExpression(number, scope);
            _diagnostics.Truncate(diagnostics);
            return value.Type.IsSameAs(VelaType.Int) && PureOf(value) is { Checks: 0, Steps.Count: 0, Kept.Count: 0 } pure ? pure.Code : null;
        }
    }
}
