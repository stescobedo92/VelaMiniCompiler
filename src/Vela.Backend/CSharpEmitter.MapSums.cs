using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Adds to a value of a map with one search of the key: <c>counts[word] = counts.get_or(word, 0) + 1</c>, the same with
/// <c>counts.set</c>, <c>counts[word] += 1</c>, and an <c>if</c> that adds to a key that exists or gives it the first value.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>Returns the code of <c>map.set(key, value)</c> when it is a sum, or null when the call does something else.</summary>
    private ExpressionResult? EmitMapSum(CallExpressionSyntax call, MemberAccessExpressionSyntax member, ExpressionResult receiver, Scope scope)
    {
        if (member.Member.Text != "set" || receiver.Type.Name != "HashMap"
            || call is not { TypeArguments.Count: 0, Arguments: [{ IsNamed: false, Expression: var key }, { IsNamed: false, Expression: var value }] }
            || FindMapSum(member.Receiver, key, value) is not { } sum)
        {
            return null;
        }

        var diagnostics = _diagnostics.Items.Count;
        if (EmitMapSum(sum, receiver, EmitExpression(key, scope), member.Member.Span, scope) is { } result)
        {
            return new ExpressionResult(VelaType.Unit, result.Code);
        }

        // The normal call says it again.
        _diagnostics.Truncate(diagnostics);
        return null;
    }

    /// <summary>A sum to an element of a map, and the number that takes the place of an element that is not in the map, or null when that is an error.</summary>
    private sealed record MapSum(BinaryExpressionSyntax Sum, LiteralExpressionSyntax? Fallback);

    /// <summary>Returns the sum that a value is, when the program assigns it to an element of a map, or null. The key has no calls.</summary>
    private MapSum? FindMapSum(ExpressionSyntax map, ExpressionSyntax index, ExpressionSyntax value)
    {
        // The amount cannot use the map, so it does not matter whether the program computes it before the search or after.
        if (!_optimize || _semantic is not null || value is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus } sum || !IsPlainArithmetic(sum.Right)
            || OperationTree.Walk(sum.Right).OfType<IndexExpressionSyntax>().Any(read => KeptElements.IsSame(read.Receiver, map)))
        {
            return null;
        }

        switch (sum.Left)
        {
            // A key that the map does not have fails before the amount does, so the amount must be one that cannot fail.
            case IndexExpressionSyntax read when KeptElements.IsSame(read.Receiver, map) && KeptElements.IsSame(read.Index, index)
                && sum.Right is NameExpressionSyntax or LiteralExpressionSyntax:
                return new MapSum(sum, null);
            case CallExpressionSyntax
            {
                TypeArguments.Count: 0,
                Callee: MemberAccessExpressionSyntax { Member.Text: "get_or" } member,
                Arguments: [{ IsNamed: false } searched, { IsNamed: false, Expression: LiteralExpressionSyntax otherwise }]
            } when !IsLibrary(member.Receiver) && KeptElements.IsSame(member.Receiver, map) && KeptElements.IsSame(searched.Expression, index):
                return new MapSum(sum, otherwise);
            default:
                return null;
        }
    }

    /// <summary>Returns the code of a sum, or null when only the normal code can do it.</summary>
    /// <param name="place">Where the normal code would say that the map cannot have those keys.</param>
    private ExpressionResult? EmitMapSum(MapSum found, ExpressionResult receiver, ExpressionResult key, TextSpan place, Scope scope)
    {
        var (sum, fallback) = found;
        if (receiver.Type is not { Name: "HashMap", TypeArguments: [var keyType, { Name: "Int" or "Long" } type] } || !keyType.IsSameAs(key.Type))
        {
            return null;
        }

        // The code of the element is not used, but the compiler can have something to say about it.
        var diagnostics = _diagnostics.Items.Count;
        _ = EmitExpression(sum.Left, scope);
        var reported = _diagnostics.Items.Count;
        var first = fallback is null ? null : EmitExpression(fallback, scope);
        _diagnostics.Truncate(reported);
        var amount = EmitExpression(sum.Right, scope);
        if (!IsAmount(type, amount) || (first is not null && !IsAmount(type, first)))
        {
            _diagnostics.Truncate(diagnostics);
            return null;
        }

        if (Intermediate.IsRecording)
        {
            Intermediate.Instruction(sum).Type = type;
        }

        EnsureHashable(keyType, place);
        var plus = sum.OperatorToken;
        var added = ConvertNumeric(type, amount, sum.Right).Code;
        return new ExpressionResult(type, first is null
            ? $"VelaHashMap.AddTo({receiver.Code}, {key.Code}, {added}, {SourceLocationCode(plus.Span)}, {SourceLocationCode(sum.Left)})"
            : $"VelaHashMap.AddOr({receiver.Code}, {key.Code}, {ConvertNumeric(type, first, fallback!).Code}, {added}, {SourceLocationCode(plus.Span)})");
    }

    /// <summary>
    /// Writes <c>if map.contains(key) { map[key] += amount; } else { map[key] = amount; }</c> as one sum. Returns false when the
    /// statement does something else.
    /// </summary>
    private bool TryEmitMapSum(HirBranch conditional, Scope scope)
    {
        if (!_optimize || _semantic is not null || conditional is not { Chained: false, Then.Statements: [var whenTrue], Otherwise.Statements: [var whenFalse] })
        {
            return false;
        }

        var condition = Unwrap(conditional.Condition);
        if (condition is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } negation)
        {
            (condition, whenTrue, whenFalse) = (Unwrap(negation.Operand), whenFalse, whenTrue);
        }

        // The amounts are the same if their code is. The code of one that can fail has its place in the source.
        if (condition is not CallExpressionSyntax { TypeArguments.Count: 0, Callee: MemberAccessExpressionSyntax { Member.Text: "contains", Receiver: var map }, Arguments: [{ IsNamed: false, Expression: var key }] }
            || AssignedValue(whenFalse) is not { } first || AddedValue(whenTrue) is not var (added, plus)
            || IsLibrary(map) || !IsPlainArithmetic(first) || !IsPlainArithmetic(added)
            || TypeOfPlace(map, scope) is not { Name: "HashMap", TypeArguments: [var keyType, { Name: "Int" or "Long" } type] })
        {
            return false;
        }

        var diagnostics = _diagnostics.Items.Count;
        var receiver = EmitExpression(map, scope);
        var searched = EmitExpression(key, scope);
        var (amount, sameAmount) = (EmitExpression(added, scope), EmitExpression(first, scope));
        EnsureHashable(keyType, key.Span);
        if (_diagnostics.Items.Count != diagnostics || !searched.Type.IsSameAs(keyType) || !IsAmount(type, amount) || !IsAmount(type, sameAmount)
            || ConvertNumeric(type, amount, added).Code is var code && code != ConvertNumeric(type, sameAmount, first).Code)
        {
            // The normal statement reports what there is to say about each of its parts.
            _diagnostics.Truncate(diagnostics);
            return false;
        }

        _writer.WriteLine($"VelaHashMap.AddOr({receiver.Code}, {searched.Code}, {(type.IsSameAs(VelaType.Long) ? "0L" : "0")}, {code}, {SourceLocationCode(plus)});");
        RecordTypes(scope, conditional.Condition, ((ExpressionStatementSyntax)whenTrue).Expression, ((ExpressionStatementSyntax)whenFalse).Expression);
        return true;

        ExpressionSyntax? AssignedValue(StatementSyntax statement) => (statement as ExpressionStatementSyntax)?.Expression switch
        {
            AssignmentExpressionSyntax { EqualsToken.Kind: TokenKind.Equals, Target: IndexExpressionSyntax target } assignment when IsElement(target) => assignment.Value,
            CallExpressionSyntax { TypeArguments.Count: 0, Callee: MemberAccessExpressionSyntax { Member.Text: "set" } set, Arguments: [{ IsNamed: false } name, { IsNamed: false } value] }
                when KeptElements.IsSame(set.Receiver, map) && KeptElements.IsSame(name.Expression, key) => value.Expression,
            _ => null
        };

        (ExpressionSyntax Added, TextSpan Plus)? AddedValue(StatementSyntax statement) =>
            statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { EqualsToken.Kind: TokenKind.PlusEquals, Target: IndexExpressionSyntax target } compound } && IsElement(target)
                ? (compound.Value, compound.EqualsToken.Span)
                : AssignedValue(statement) is BinaryExpressionSyntax { OperatorToken: { Kind: TokenKind.Plus } sign, Left: IndexExpressionSyntax read } sum && IsElement(read)
                    ? (sum.Right, sign.Span)
                    : null;

        bool IsElement(IndexExpressionSyntax element) => KeptElements.IsSame(element.Receiver, map) && KeptElements.IsSame(element.Index, key);
    }

    /// <summary>
    /// Records the types of code that the program does not have, because a sum or a variable takes its place. The check of the
    /// parallel loops reads the type of each expression, and does not see a change to an object without a type.
    /// </summary>
    private void RecordTypes(Scope scope, params ReadOnlySpan<ExpressionSyntax> replaced)
    {
        if (!Intermediate.IsRecording)
        {
            return;
        }

        // The limits do not count code that the program does not have.
        var (longCode, joinedTexts) = (_longCode, _joinedTexts);
        (_longCode, _joinedTexts) = (0, 0);
        foreach (var expression in replaced)
        {
            if (expression is AssignmentExpressionSyntax { IsCompound: true, Target: IndexExpressionSyntax element })
            {
                // It is only valid as a statement, so it is not written as an expression. The sum has already recorded its amount.
                RecordTypes(scope, element.Receiver, element.Index);
                continue;
            }

            _ = EmitExpression(expression, scope);
        }

        (_longCode, _joinedTexts) = (longCode, joinedTexts);
    }

    /// <summary>Whether a value can be added to one of a type without a conversion that fails.</summary>
    private static bool IsAmount(VelaType type, ExpressionResult value) =>
        value.Type.IsSameAs(type) || (type.IsSameAs(VelaType.Long) && value.Type.IsSameAs(VelaType.Int));
}
