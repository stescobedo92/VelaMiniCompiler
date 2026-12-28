using Vela.Backend.Optimization;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Finds the values that whole numbers can have, so that the checks that never fail are not generated.</summary>
internal sealed partial class CSharpEmitter
{
    // A function value can change a variable at any time, so variables have no known values in a body that contains one.
    private bool _hasClosures;

    // The text of the function being emitted.
    private TextSpan _body;

    private static bool HasRange(VelaType type) => type.IsSameAs(VelaType.Int) || type.IsSameAs(VelaType.Long);

    private static ValueRange FullRange(VelaType type) => type.IsSameAs(VelaType.Int) ? ValueRange.Int : ValueRange.Long;

    private static ValueRange RangeOf(ExpressionResult value) => value.IntConstant is int constant
        ? ValueRange.Of(constant)
        : value.Range ?? FullRange(value.Type);

    private static ValueRange RangeOf(VariableSymbol variable, Scope scope) =>
        scope.TryGetFact(variable, out var fact) ? fact : variable.Range ?? FullRange(variable.Type);

    /// <summary>Records what is known about a variable after it takes a value.</summary>
    private void SetRange(Scope scope, VariableSymbol variable, ExpressionResult value)
    {
        if (!_optimize || !HasRange(variable.Type))
        {
            return;
        }

        var range = HasRange(value.Type) ? RangeOf(value).Intersect(FullRange(variable.Type)) : FullRange(variable.Type);
        if (!variable.Mutable)
        {
            variable.Range = range;
            return;
        }

        scope.Forget(variable);
        if (!_hasClosures && range != FullRange(variable.Type))
        {
            scope.SetFact(variable, range);
        }
    }

    /// <summary>
    /// Discards what is known about the variables that a loop changes, because its first statement also runs after its
    /// last. A variable that only grows keeps its lower limit, and one that only shrinks keeps the upper one.
    /// </summary>
    private void ForgetAssigned(StatementSyntax loop, Scope scope)
    {
        if (!_optimize || _hasClosures || !scope.HasFacts)
        {
            return;
        }

        Dictionary<VariableSymbol, (bool Grows, bool Shrinks)>? changes = null;
        foreach (var node in Semantics.OperationTree.Walk(loop))
        {
            if (node is not AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment || !scope.TryLookup(target.Identifier.Text, out var variable))
            {
                continue;
            }

            var isStep = assignment.IsCompound && assignment.Value is LiteralExpressionSyntax { LiteralToken.Kind: TokenKind.IntegerLiteral };
            var direction = (assignment.BinaryOperatorKind == TokenKind.Plus && isStep, assignment.BinaryOperatorKind == TokenKind.Minus && isStep);
            changes ??= new(ReferenceEqualityComparer.Instance);
            changes[variable] = changes.TryGetValue(variable, out var known) ? (known.Grows && direction.Item1, known.Shrinks && direction.Item2) : direction;
        }

        foreach (var (variable, (grows, shrinks)) in changes ?? [])
        {
            var isKnown = scope.TryGetFact(variable, out var before);
            scope.Forget(variable);
            if (isKnown && (grows || shrinks))
            {
                var full = FullRange(variable.Type);
                scope.SetFact(variable, grows ? full with { Min = before.Min } : full with { Max = before.Max });
            }
        }
    }

    /// <summary>Records what a condition says about the variables it compares when its value is <paramref name="truth"/>.</summary>
    private void Assume(ExpressionSyntax condition, bool truth, Scope scope)
    {
        // A condition that also changes a variable says nothing certain about it afterwards.
        if (_optimize && !Semantics.OperationTree.Walk(condition).Any(static node => node is AssignmentExpressionSyntax))
        {
            AssumeCore(condition, truth, scope);
        }
    }

    /// <summary>
    /// Records what is known after a statement that computes a value: the elements that it reads or changes exist, so their
    /// indexes are not negative and can grow by one. A real number can wait for its test, so its index proves nothing yet.
    /// </summary>
    /// <param name="changed">The variable that takes the value of the expression. In the expression, its name means the previous value, or another variable.</param>
    private void AssumeDone(ExpressionSyntax expression, string? changed, Scope scope)
    {
        if (!_optimize || _hasClosures)
        {
            return;
        }

        if (Semantics.OperationTree.Walk(expression).Any(node => node is AssignmentExpressionSyntax ? !ReferenceEquals(node, expression)
            : node is IndexExpressionSyntax read && ElementType(read, scope, changed) is not { Name: "Int" or "Long" or "UInt" or "Bool" or "Array" or "List" }))
        {
            return;
        }

        if (expression is AssignmentExpressionSyntax assignment)
        {
            AssumeReads(assignment.Target, scope, changed);
            expression = assignment.Value;
        }

        AssumeReads(expression, scope, changed);
    }

    /// <summary>Records that the elements that an expression always reads exist.</summary>
    /// <param name="changed">A variable that has another value since then, or null.</param>
    private void AssumeReads(ExpressionSyntax expression, Scope scope, string? changed)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax group:
                    expression = group.Expression;
                    continue;
                case UnaryExpressionSyntax operation:
                    expression = operation.Operand;
                    continue;
                case MemberAccessExpressionSyntax member:
                    expression = member.Receiver;
                    continue;
                case CallExpressionSyntax { TypeArguments.Count: 0, Callee: NameExpressionSyntax function, Arguments: [{ IsNamed: false } argument] } when TryGetNumericType(function.Identifier.Text, out _):
                    expression = argument.Expression;
                    continue;
                case BinaryExpressionSyntax operation:
                    if (operation.OperatorToken.Kind is not (TokenKind.AmpersandAmpersand or TokenKind.PipePipe))
                    {
                        AssumeReads(operation.Right, scope, changed);
                    }

                    expression = operation.Left;
                    continue;
                case IndexExpressionSyntax read:
                    if (ElementType(read, scope, changed) is not null)
                    {
                        AssumeIndex(read.Index, scope, changed);
                    }

                    AssumeReads(read.Index, scope, changed);
                    expression = read.Receiver;
                    continue;
                default:
                    return;
            }
        }
    }

    /// <summary>Records that a list or an array has an element with an index, such as <c>i</c>, <c>i + 1</c> or <c>i - 1</c>.</summary>
    private void AssumeIndex(ExpressionSyntax index, Scope scope, string? changed)
    {
        var (name, offset) = Unwrap(index) switch
        {
            BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus, Right: LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } } sum => (Unwrap(sum.Left), value),
            BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus, Left: LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } } sum => (Unwrap(sum.Right), value),
            BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus, Right: LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } } difference => (Unwrap(difference.Left), -value),
            var other => (other, 0L)
        };
        if (name is NameExpressionSyntax variable && variable.Identifier.Text != changed && Math.Abs(offset) <= int.MaxValue)
        {
            // The number of elements is an Int, so the last index is smaller than the largest one.
            Refine(name, TokenKind.GreaterOrEqual, ValueRange.Of(-offset), scope);
            Refine(name, TokenKind.Less, ValueRange.Of(int.MaxValue - offset), scope);
        }
    }

    /// <summary>Returns the type of an element of a list or an array that a variable has, or null for any other expression.</summary>
    /// <param name="changed">A name that means another variable now, which can have another type, or null.</param>
    private static VelaType? ElementType(IndexExpressionSyntax read, Scope scope, string? changed)
    {
        var collection = Unwrap(read.Receiver) switch
        {
            NameExpressionSyntax name when name.Identifier.Text != changed && scope.TryLookup(name.Identifier.Text, out var variable) => variable.Type,
            IndexExpressionSyntax outer => ElementType(outer, scope, changed),
            _ => null
        };
        return collection is { Name: "Array" or "List", TypeArguments: [var element] } ? element : null;
    }

    private void AssumeCore(ExpressionSyntax condition, bool truth, Scope scope)
    {
        switch (condition)
        {
            case ParenthesizedExpressionSyntax group:
                AssumeCore(group.Expression, truth, scope);
                return;
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } negation:
                AssumeCore(negation.Operand, !truth, scope);
                return;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand } both when truth:
                AssumeCore(both.Left, true, scope);
                AssumeCore(both.Right, true, scope);
                return;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.PipePipe } either when !truth:
                AssumeCore(either.Left, false, scope);
                AssumeCore(either.Right, false, scope);
                return;
            default:
                AssumeReads(condition, scope, changed: null);
                if (condition is BinaryExpressionSyntax comparison
                    && (truth ? comparison.OperatorToken.Kind : Opposite(comparison.OperatorToken.Kind)) is { } operation
                    && RangeOf(comparison.Left, scope) is { } left && RangeOf(comparison.Right, scope) is { } right)
                {
                    Refine(comparison.Left, operation, right, scope);
                    Refine(comparison.Right, Mirror(operation), left, scope);
                }

                return;
        }
    }

    private void Refine(ExpressionSyntax operand, TokenKind operation, ValueRange other, Scope scope)
    {
        while (operand is ParenthesizedExpressionSyntax group)
        {
            operand = group.Expression;
        }

        if (operand is not NameExpressionSyntax name || !scope.TryLookup(name.Identifier.Text, out var variable)
            || !HasRange(variable.Type) || (variable.Mutable && _hasClosures))
        {
            return;
        }

        var known = RangeOf(variable, scope);
        var refined = operation switch
        {
            TokenKind.Less when other.Max > long.MinValue => known.Intersect(new ValueRange(long.MinValue, other.Max - 1)),
            TokenKind.LessOrEqual => known.Intersect(new ValueRange(long.MinValue, other.Max)),
            TokenKind.Greater when other.Min < long.MaxValue => known.Intersect(new ValueRange(other.Min + 1, long.MaxValue)),
            TokenKind.GreaterOrEqual => known.Intersect(new ValueRange(other.Min, long.MaxValue)),
            TokenKind.EqualsEquals => known.Intersect(other),
            TokenKind.BangEquals when other.Min == other.Max && known.Min == other.Min && known.Min < known.Max => known with { Min = known.Min + 1 },
            TokenKind.BangEquals when other.Min == other.Max && known.Max == other.Max && known.Min < known.Max => known with { Max = known.Max - 1 },
            _ => known
        };

        if (refined != known)
        {
            scope.SetFact(variable, refined);
        }
    }

    private static TokenKind? Opposite(TokenKind operation) => operation switch
    {
        TokenKind.Less => TokenKind.GreaterOrEqual,
        TokenKind.LessOrEqual => TokenKind.Greater,
        TokenKind.Greater => TokenKind.LessOrEqual,
        TokenKind.GreaterOrEqual => TokenKind.Less,
        TokenKind.EqualsEquals => TokenKind.BangEquals,
        TokenKind.BangEquals => TokenKind.EqualsEquals,
        _ => null
    };

    private static TokenKind Mirror(TokenKind operation) => operation switch
    {
        TokenKind.Less => TokenKind.Greater,
        TokenKind.LessOrEqual => TokenKind.GreaterOrEqual,
        TokenKind.Greater => TokenKind.Less,
        TokenKind.GreaterOrEqual => TokenKind.LessOrEqual,
        _ => operation
    };

    /// <summary>Returns the values of a whole number that a condition names, or null when nothing is known about it.</summary>
    private ValueRange? RangeOf(ExpressionSyntax expression, Scope scope)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return RangeOf(group.Expression, scope);
            case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } }:
                return ValueRange.Of(value);
            case NameExpressionSyntax name when scope.TryLookup(name.Identifier.Text, out var variable) && HasRange(variable.Type):
                return RangeOf(variable, scope);
            case NameExpressionSyntax name when !scope.TryLookup(name.Identifier.Text, out _) && _constants.TryGetValue(_modules.ConstantKey(name.Identifier), out var constant):
                return EvaluateConstant(constant).IntConstant is int known ? ValueRange.Of(known) : null;
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation when RangeOf(negation.Operand, scope) is { } operand:
                return ValueRange.Apply(TokenKind.Minus, ValueRange.Of(0), operand);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent } arithmetic
                when RangeOf(arithmetic.Left, scope) is { } left && RangeOf(arithmetic.Right, scope) is { } right:
                return ValueRange.Apply(arithmetic.OperatorToken.Kind, left, right);
            case MemberAccessExpressionSyntax { Member.Text: "count" or "length", Receiver: NameExpressionSyntax receiver }
                when scope.TryLookup(receiver.Identifier.Text, out var collection) && IsBuiltInCollection(collection.Type):
                return ValueRange.Count;
            default:
                return null;
        }
    }

    /// <summary>Returns the results of <c>min</c>, <c>max</c> and <c>abs</c> on whole numbers.</summary>
    private static ValueRange? FunctionRange(string function, ExpressionResult[] arguments)
    {
        var first = RangeOf(arguments[0]);
        switch (function)
        {
            case "min":
                var least = RangeOf(arguments[1]);
                return new ValueRange(Math.Min(first.Min, least.Min), Math.Min(first.Max, least.Max));
            case "max":
                var most = RangeOf(arguments[1]);
                return new ValueRange(Math.Max(first.Min, most.Min), Math.Max(first.Max, most.Max));
            case "abs" when first.Min >= 0:
                return first;
            case "abs":
                return new ValueRange(0, first.Min == long.MinValue ? long.MaxValue : Math.Min(Math.Max(-first.Min, first.Max), FullRange(arguments[0].Type).Max));
            default:
                return null;
        }
    }

    private static bool IsBuiltInCollection(VelaType type) => type.Name is "List" or "Array" or "HashMap" or "HashSet";

    /// <summary>Whether the statements after a block never run once the block has started.</summary>
    private static bool AlwaysLeaves(BlockSyntax block) => block.Statements.Count > 0 && block.Statements[^1] is ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax;

    /// <summary>Finds what a body can do that limits the optimizer.</summary>
    private void InspectBody(TextSpan body, string? function = null)
    {
        _body = body;
        _shape = new BodyShape(function);
        _hasClosures = Mentions(body, "fn");
        _hasHandlers = Mentions(body, "try");
    }

    /// <summary>
    /// Finds what the body of a lambda can do. Its variables are only its own, so it has the optimizations of a function
    /// unless it uses one from outside that can change at any time.
    /// </summary>
    private void InspectLambda(LambdaExpressionSyntax lambda, Scope scope)
    {
        InspectBody(lambda.Body.Span);
        _hasClosures = _hasClosures
            || (!_parallelFunctions.Contains(lambda) && scope.VisibleVariables().Any(variable => variable.Mutable && Mentions(_body, variable.Name)));
    }

    /// <summary>Whether a text contains a word. It may be part of a text or a comment, which only loses an optimization.</summary>
    private bool Mentions(TextSpan span, string word)
    {
        var text = _source.Text.AsSpan(span.Start, span.Length);
        for (var start = 0; text[start..].IndexOf(word, StringComparison.Ordinal) is >= 0 and var offset;)
        {
            var index = start + offset;
            var end = index + word.Length;
            if ((index == 0 || !IsNamePart(text[index - 1])) && (end == text.Length || !IsNamePart(word[^1]) || !IsNamePart(text[end])))
            {
                return true;
            }

            start = end;
        }

        return false;
    }

    private static bool IsNamePart(char character) => char.IsLetterOrDigit(character) || character == '_';
}
