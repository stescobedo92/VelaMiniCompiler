using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the limits of a loop such as <c>for dx in -1..=1</c> in its header. .NET then writes its body as many times as the
/// loop repeats it, without the loop, but only when the first jump of the body is not the one of a check. Otherwise it takes the
/// check for the end of the loop, and the result is slower than the normal loop, which can also check its indexes once.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Loops with more iterations did not gain, and the ones with many were slower.
    private const int MaximumShortIterations = 4;

    // What jumps in the middle of a line.
    private static readonly string[] Jumps = [" && ", " || ", " ? "];

    private bool TryEmitShortLoop(HirFor loop, RangeExpressionSyntax range, ExpressionResult start, ExpressionResult end, Scope scope, VelaType returnType)
    {
        if (!_optimize || _semantic is not null || range.Step is not null || start.IntConstant is not { } first || end.IntConstant is not { } last)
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
        var known = RangesOfAssigned(loop.Syntax, scope);
        var diagnostics = _diagnostics.Items.Count;
        var loopScope = new Scope(scope);
        var variable = AddVariable(loopScope, name.Text, new VariableSymbol(VelaType.Int, false) { Range = new ValueRange(first, after - 1) }, name.Span, BindingKind.LoopVariable, loop.Syntax.Span);
        var outerSums = EnterLoop(loop.Syntax, scope, loopScope, after - first);
        var cursor = "__velaRangeValue" + _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
        var loopStart = _writer.Length;
        _writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"for (int {cursor} = {first}; {cursor} < {after}; {cursor}++)"));
        _writer.WriteLine("{");
        _writer.Indent();

        // A lambda captures the value of its own iteration.
        _writer.WriteLine($"int {variable} = {cursor};");
        var bodyStart = _writer.Length;
        _loopDepth++;
        try
        {
            _ = EmitBlock(loop.Body, loopScope, returnType, isTailBlock: false);
        }
        finally
        {
            _loopDepth--;
        }

        var startsWithCheck = StartsWithCheck(_writer.Since(bodyStart), loop.Syntax);
        _writer.Unindent();
        _writer.WriteLine("}");
        LeaveLoop(outerSums, scope);
        if (startsWithCheck && !_diagnostics.HasErrors)
        {
            // Nothing remains of this loop, and the caller writes the normal one.
            _writer.Truncate(loopStart);
            _diagnostics.Truncate(diagnostics);
            Restore(known, scope);
            return false;
        }

        Decision(loop.Syntax, true, "Wrote the limits of a short loop as constants");
        return true;
    }

    /// <summary>Whether the first jump of some code is the one of a check.</summary>
    private bool StartsWithCheck(string code, SyntaxNode source)
    {
        // Only the checks receive the place of the source that they report. The element of a missing index is a NaN, which fails later.
        string[] checks = [", " + QuoteString(_getLocation(source.Span).FilePath + ":").TrimEnd('"'), "VelaElements.Read("];
        foreach (var line in code.AsSpan().EnumerateLines())
        {
            var check = FirstOf(checks, line);
            var jump = FirstOf(Jumps, line);
            if (check < jump)
            {
                return true;
            }

            // The jump of a statement comes after its condition.
            if (jump < line.Length || line.TrimStart() is ['i', 'f', ' ', ..] or ['s', 'w', 'i', 't', 'c', 'h', ' ', ..])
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
