using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a condition on several elements, such as <c>!used[c] &amp;&amp; !left[row + c]</c>, with one jump, for the second version
/// of a loop. The normal code has a jump for each element.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Two tests seldom make the processor guess wrong often enough to pay for reading both elements. With more than four, the
    // normal code often ends before it reads the last ones.
    private const int MinimumFlatElements = 3;
    private const int MaximumFlatElements = 4;

    // See GuessedPlace.
    private const int FlatCost = 16;

    // A chain is looked at once for each of its operators, so a long one would take quadratic time.
    private const int MaximumFlatNodes = 60;

    /// <summary>The parts of a condition that has one jump.</summary>
    private sealed class FlatParts
    {
        /// <summary>Gets the tests that every element exists and that no index overflows.</summary>
        public List<string> Guards { get; } = [];

        /// <summary>Gets or sets how many elements the condition reads.</summary>
        public int Elements { get; set; }

        /// <summary>Gets or sets how many operations the indexes have.</summary>
        public int Operations { get; set; }
    }

    /// <summary>
    /// Adds a chain of <c>&amp;&amp;</c> or <c>||</c> that reads several elements to the places of its loop. The other code reads
    /// them without jumps between them, when all of them exist. Reading them has no other effect, so the result is the same. If
    /// one is missing, the normal code decides whether the program reads it and fails.
    /// </summary>
    private void AddFlatCondition(BinaryExpressionSyntax chain, string normal, Scope scope)
    {
        if (_loop is not { } loop || _loopDepth == 0 || !CanHaveVersions())
        {
            return;
        }

        var nodes = OperationTree.Walk(chain).Take(MaximumFlatNodes + 1).ToList();
        if (nodes.Count > MaximumFlatNodes || nodes.Count(static node => node is IndexExpressionSyntax) is < MinimumFlatElements or > MaximumFlatElements)
        {
            return;
        }

        var diagnostics = _diagnostics.Items.Count;
        var outer = (Intermediate.IsRecording, _namesUsed);
        (Intermediate.IsRecording, _namesUsed) = (false, null);
        try
        {
            if (FlatPlace(chain, normal, scope) is { } place)
            {
                // The operands can have chains that already have a place.
                loop.Places.RemoveAll(inner => normal.Contains(inner.Normal, StringComparison.Ordinal));
                loop.Places.Add(place);
            }
        }
        finally
        {
            _diagnostics.Truncate(diagnostics);
            (Intermediate.IsRecording, _namesUsed) = outer;
        }
    }

    /// <summary>Returns the place of a chain, or null when it has to keep its jumps.</summary>
    private GuessedPlace? FlatPlace(BinaryExpressionSyntax chain, string normal, Scope scope)
    {
        var operation = chain.OperatorToken.Kind;
        var isAnd = operation == TokenKind.AmpersandAmpersand;
        var parts = new FlatParts();
        var first = new List<string>();
        var tests = new List<string>();
        foreach (var operand in Operands(chain, operation))
        {
            if (FlatCondition(operand, parts, scope) is not { } code)
            {
                return null;
            }

            // The processor guesses the tests before the first element, which seldom change, and they can avoid all the reads.
            (parts.Elements == 0 ? first : tests).Add(code);
        }

        if (parts.Elements < MinimumFlatElements || parts.Operations > parts.Elements)
        {
            return null;
        }

        var guards = string.Join(" && ", parts.Guards.Distinct());
        var start = first.Count == 0 ? string.Empty : $"{string.Join(isAnd ? " && " : " || ", first)} {(isAnd ? "&&" : "||")} ";
        var ends = string.Join(", ", tests.Take(MaximumFlatElements).Select(test => isAnd ? Negated(test) : test));
        var joined = Joined(tests, isAnd);
        return new GuessedPlace(normal, FlatCost, 0, (forecast, place) =>
            $"({guards} ? ({start}(({forecast}.IsSettled || {forecast}.Ends({place.ToString(CultureInfo.InvariantCulture)}, {ends})) && {joined})) : {normal})");
    }

    private static string Negated(string test) => test[0] == '!' ? test[1..] : "!" + test;

    /// <summary>Joins tests without jumps. The negated ones share one negation.</summary>
    private static string Joined(List<string> tests, bool isAnd)
    {
        var operands = tests.Where(static test => test[0] != '!').ToList();
        var negated = tests.Where(static test => test[0] == '!').Select(Negated).ToList();
        if (negated.Count > 0)
        {
            operands.Insert(0, negated is [var only] ? "!" + only : $"!({string.Join(isAnd ? " | " : " & ", negated)})");
        }

        return $"({string.Join(isAnd ? " & " : " | ", operands)})";
    }

    /// <summary>Returns the code of a condition that has no jump, or null when it needs one.</summary>
    private string? FlatCondition(ExpressionSyntax condition, FlatParts parts, Scope scope)
    {
        condition = Unwrap(condition);
        switch (condition)
        {
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } negation:
                return FlatCondition(negation.Operand, parts, scope) is { } operand ? $"!{operand}" : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } chain:
                var operands = Operands(chain, chain.OperatorToken.Kind).Select(operand => FlatCondition(operand, parts, scope)).ToList();
                return operands.Contains(null) ? null : Joined(operands!, chain.OperatorToken.Kind == TokenKind.AmpersandAmpersand);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual or TokenKind.EqualsEquals or TokenKind.BangEquals } comparison:
                if (FlatValue(comparison.Left, parts, scope) is not { } left || FlatValue(comparison.Right, parts, scope) is not { } right
                    || !left.Type.IsNumeric || !right.Type.IsNumeric)
                {
                    return null;
                }

                var type = GetNumericResultType(left.Type, right.Type, comparison.Span);
                return Exactly(left, comparison.Left) is { } first && Exactly(right, comparison.Right) is { } second
                    ? $"({first} {comparison.OperatorToken.Text} {second})"
                    : null;

                string? Exactly(ExpressionResult value, SyntaxNode source) => FreeCode(ConvertNumeric(type, value, source));
            default:
                return FlatValue(condition, parts, scope) is { } flag && flag.Type.IsSameAs(VelaType.Bool) ? FreeCode(flag) : null;
        }
    }

    /// <summary>Returns an element that exists when the guards pass, or a value that costs nothing to compute.</summary>
    private ExpressionResult? FlatValue(ExpressionSyntax expression, FlatParts parts, Scope scope)
    {
        expression = Unwrap(expression);
        if (expression is not IndexExpressionSyntax read)
        {
            return expression is NameExpressionSyntax or LiteralExpressionSyntax ? EmitExpression(expression, scope) : null;
        }

        // The elements of an index that jumps can be far away in memory, where reading one costs more than a wrong guess. A list
        // can change its elements for others, so finding them each time costs more too. A negative index always fails.
        if (NumbersOf(read.Receiver, scope) is not { IsArray: true } numbers || PaceOf(read.Index, scope) == Pace.Any || FlatIndex(read.Index, parts, scope) is not { Range.Max: >= 0 } place)
        {
            return null;
        }

        // .NET knows that the test of an Int is the one of the element, and does not repeat it.
        parts.Elements++;
        parts.Guards.Add(place.Int is { } number ? $"(uint){number} < (uint){numbers.Items}.Length" : $"(ulong){place.Code} < (ulong){numbers.Items}.Length");
        var code = $"{numbers.Items}[{place.Int ?? place.Code}]";
        return new ExpressionResult(numbers.Element, code) { Pure = new PureValue(code) };
    }

    /// <summary>
    /// Returns the code of an index with 64 bits, where every operation is exact, and its possible values, with the code of the
    /// Int when it is a variable. The guards test the operands that do not fit in an Int. The result needs no such test,
    /// because it has to be smaller than the array.
    /// </summary>
    private (string Code, ValueRange Range, string? Int)? FlatIndex(ExpressionSyntax index, FlatParts parts, Scope scope)
    {
        index = Unwrap(index);
        if (index is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } operation)
        {
            return index is NameExpressionSyntax or LiteralExpressionSyntax && EmitExpression(index, scope) is var value && value.Type.IsSameAs(VelaType.Int)
                && FreeCode(value) is { } code ? ($"(long){code}", RangeOf(value), code) : null;
        }

        parts.Operations++;
        return Operand(operation.Left) is { } left && Operand(operation.Right) is { } right && ValueRange.Apply(operation.OperatorToken.Kind, left.Range, right.Range) is { } range
            ? ($"({left.Code} {operation.OperatorToken.Text} {right.Code})", range, null)
            : null;

        (string Code, ValueRange Range)? Operand(ExpressionSyntax syntax)
        {
            if (FlatIndex(syntax, parts, scope) is not { } operand)
            {
                return null;
            }

            if (operand.Range.Max < ValueRange.Int.Min || operand.Range.Min > ValueRange.Int.Max)
            {
                // It always overflows, and C# would refuse to compile the guard.
                return null;
            }

            if (!operand.Range.IsInside(ValueRange.Int))
            {
                parts.Guards.Add($"(int){operand.Code} == {operand.Code}");
            }

            return (operand.Code, operand.Range.Intersect(ValueRange.Int));
        }
    }

    /// <summary>Returns the code of a value that does nothing else and cannot fail, or null when it can.</summary>
    private static string? FreeCode(ExpressionResult value) =>
        PureOf(value) is { Checks: 0, MayBeMissing: false, Steps.Count: 0, Kept.Count: 0 } pure ? pure.Code : null;

    /// <summary>Returns how an index changes from one iteration of the loop to the next one.</summary>
    private Pace PaceOf(ExpressionSyntax index, Scope scope)
    {
        switch (Unwrap(index))
        {
            case LiteralExpressionSyntax:
                return Pace.Fixed;
            case NameExpressionSyntax name:
                return !scope.TryLookup(name.Identifier.Text, out var variable) ? Pace.Fixed
                    : variable.LoopDepth < _loopDepth ? _loop!.PaceOf(name.Identifier.Text)
                    : Pace.Any;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum:
                return (PaceOf(sum.Left, scope), PaceOf(sum.Right, scope)) switch
                {
                    (Pace.Fixed, var pace) => pace,
                    (var pace, Pace.Fixed) => pace,
                    _ => Pace.Any
                };
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Star } product:
                return PaceOf(product.Left, scope) == Pace.Fixed && PaceOf(product.Right, scope) == Pace.Fixed ? Pace.Fixed : Pace.Any;
            default:
                return Pace.Any;
        }
    }
}
