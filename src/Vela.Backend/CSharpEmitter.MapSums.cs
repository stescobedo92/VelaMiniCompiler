using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Adds to a value of a map with one search of the key: <c>counts[word] = counts.get_or(word, 0) + 1</c> and <c>counts[word] += 1</c>.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>Returns the code of the sum, or null when the statement does something else.</summary>
    private ExpressionResult? EmitMapSum(IndexExpressionSyntax index, ExpressionSyntax valueSyntax, ExpressionResult receiver, ExpressionResult key, Scope scope)
    {
        // The amount cannot use the map, so it does not matter whether the program computes it before the search or after.
        if (!_optimize || _semantic is not null || receiver.Type is not { Name: "HashMap", TypeArguments: [var keyType, { Name: "Int" or "Long" } type] } || !keyType.IsSameAs(key.Type)
            || valueSyntax is not BinaryExpressionSyntax { OperatorToken: { Kind: TokenKind.Plus } plus } sum || !IsPlainArithmetic(sum.Right)
            || Semantics.OperationTree.Walk(sum.Right).OfType<IndexExpressionSyntax>().Any(read => AreSame(read.Receiver, index.Receiver)))
        {
            return null;
        }

        ExpressionSyntax? fallback;
        switch (sum.Left)
        {
            // A key that the map does not have fails before the amount does, so the amount must be one that cannot fail.
            case IndexExpressionSyntax read when AreSame(read.Receiver, index.Receiver) && AreSame(read.Index, index.Index)
                && sum.Right is NameExpressionSyntax or LiteralExpressionSyntax:
                fallback = null;
                break;
            case CallExpressionSyntax
            {
                TypeArguments.Count: 0,
                Callee: MemberAccessExpressionSyntax { Member.Text: "get_or" } member,
                Arguments: [{ IsNamed: false } searched, { IsNamed: false, Expression: LiteralExpressionSyntax otherwise }]
            } when AreSame(member.Receiver, index.Receiver) && AreSame(searched.Expression, index.Index):
                fallback = otherwise;
                break;
            default:
                return null;
        }

        var first = fallback is null ? null : EmitExpression(fallback, scope);
        var amount = EmitExpression(sum.Right, scope);
        if (amount.Type.IsUnknown)
        {
            // The mistake has been reported.
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        if (!CanAdd(amount) || (first is not null && !CanAdd(first)))
        {
            return null;
        }

        var added = ConvertNumeric(type, amount, sum.Right).Code;
        return new ExpressionResult(type, first is null
            ? $"VelaHashMap.AddTo({receiver.Code}, {key.Code}, {added}, {SourceLocationCode(plus.Span)}, {SourceLocationCode(sum.Left)})"
            : $"VelaHashMap.AddOr({receiver.Code}, {key.Code}, {ConvertNumeric(type, first, fallback!).Code}, {added}, {SourceLocationCode(plus.Span)})");

        bool CanAdd(ExpressionResult value) => value.Type.IsSameAs(type) || (type.IsSameAs(VelaType.Long) && value.Type.IsSameAs(VelaType.Int));
    }

    /// <summary>Whether two expressions read the same variable, field or number.</summary>
    private static bool AreSame(ExpressionSyntax left, ExpressionSyntax right) => (left, right) switch
    {
        (NameExpressionSyntax first, NameExpressionSyntax second) => first.Identifier.Text == second.Identifier.Text,
        (LiteralExpressionSyntax first, LiteralExpressionSyntax second) => first.LiteralToken.Kind == second.LiteralToken.Kind && first.LiteralToken.Text == second.LiteralToken.Text,
        (MemberAccessExpressionSyntax first, MemberAccessExpressionSyntax second) => first.Member.Text == second.Member.Text && AreSame(first.Receiver, second.Receiver),
        _ => false
    };
}
