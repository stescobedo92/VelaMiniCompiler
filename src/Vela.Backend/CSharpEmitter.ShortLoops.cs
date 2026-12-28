using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the limits of a loop such as <c>for dx in -1..=1</c> in its header. When nothing in the body can fail, .NET repeats
/// it in place of the loop, but only if it sees the limits there. No other optimization of loops pays off in so few iterations.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Loops with more iterations did not gain, and the ones with many were slower.
    private const int MaximumShortIterations = 4;

    private bool TryEmitShortLoop(HirFor loop, RangeExpressionSyntax range, ExpressionResult start, ExpressionResult end, Scope scope, VelaType returnType)
    {
        if (!_optimize || range.Step is not null || start.IntConstant is not { } first || end.IntConstant is not { } last)
        {
            return false;
        }

        // The end that the header names is outside the range, so an inclusive one cannot be the largest Int.
        var after = range.IsInclusive ? last + 1L : last;
        if (after <= first || after - first > MaximumShortIterations || after > int.MaxValue
            || OperationTree.Walk(loop.Body).Any(static node => node is ForStatementSyntax or WhileStatementSyntax))
        {
            return false;
        }

        var name = loop.Syntax.Identifier;
        var loopScope = new Scope(scope);
        var variable = AddVariable(loopScope, name.Text, new VariableSymbol(VelaType.Int, false) { Range = new ValueRange(first, after - 1) }, name.Span, BindingKind.LoopVariable, loop.Syntax.Span);
        var outerSums = EnterLoop(loop.Syntax, scope, loopScope, after - first);
        var cursor = "__velaRangeValue" + _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
        Decision(loop.Syntax, true, "Wrote the limits of a short loop as constants");
        _writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"for (int {cursor} = {first}; {cursor} < {after}; {cursor}++)"));
        _writer.WriteLine("{");
        _writer.Indent();

        // A lambda captures the value of its own iteration.
        _writer.WriteLine($"int {variable} = {cursor};");
        _loopDepth++;
        try
        {
            _ = EmitBlock(loop.Body, loopScope, returnType, isTailBlock: false);
        }
        finally
        {
            _loopDepth--;
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        LeaveLoop(outerSums, scope);
        return true;
    }
}
