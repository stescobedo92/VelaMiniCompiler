using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Finds the loops that take indexes from a list and use the list that each one names, such as the ones that visit a graph.
/// The indexes of the next iterations are already there, so the program can ask the memory for their lists before it needs them.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>
    /// Writes the requests of a loop at the start of its body:
    /// <code>
    /// while head &lt; queue.count {
    ///     let node = queue[head];
    ///     head += 1;
    ///     for next in edges[node] { ... }
    /// }
    /// </code>
    /// </summary>
    /// <param name="cursor">The variable of a loop over consecutive numbers, or null when the body advances one.</param>
    private void WriteListsAhead(BlockSyntax body, string? cursor, Scope scope)
    {
        if (!_optimize || _hasClosures || _localStorage)
        {
            return;
        }

        foreach (var statement in body.Statements)
        {
            if (statement is not LetStatementSyntax
                {
                    Identifier.Text: var name,
                    Initializer: IndexExpressionSyntax { Receiver: NameExpressionSyntax order, Index: NameExpressionSyntax { Identifier.Text: var position } }
                }
                || (cursor is null ? !Advances(body, position) : position != cursor))
            {
                continue;
            }

            if (!scope.TryLookup(order.Identifier.Text, out var indexes) || !IsListOrArray(indexes.Type, out var index) || !index.IsSameAs(VelaType.Int)
                || !scope.TryLookup(position, out var counter) || !counter.Type.IsSameAs(VelaType.Int))
            {
                continue;
            }

            var used = OperationTree.Walk(body).OfType<IndexExpressionSyntax>()
                .Where(element => element.Index is NameExpressionSyntax read && read.Identifier.Text == name)
                .Select(static element => element.Receiver).OfType<NameExpressionSyntax>().Select(static list => list.Identifier.Text).Distinct();
            foreach (var receiver in used)
            {
                if (scope.TryLookup(receiver, out var lists) && IsListOrArray(lists.Type, out var element) && element.Name == "List")
                {
                    _writer.WriteLine($"VelaAhead.Lists({lists.CSharpCode}, {indexes.CSharpCode}, {counter.CSharpCode});");
                    return;
                }
            }
        }
    }

    private static bool IsListOrArray(VelaType type, out VelaType element)
    {
        element = type is { Name: "List" or "Array", TypeArguments: [var only] } ? only : VelaType.Unknown;
        return !element.IsUnknown;
    }

    /// <summary>Whether each iteration adds one to a variable, and does nothing else to it.</summary>
    private static bool Advances(BlockSyntax body, string name)
    {
        var step = OperationTree.Walk(body).OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.Target is NameExpressionSyntax target && target.Identifier.Text == name).Take(2).ToArray();
        return step is [{ IsCompound: true, BinaryOperatorKind: TokenKind.Plus, Value: LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: 1L } } }]
            && body.Statements.Any(statement => statement is ExpressionStatementSyntax { Expression: var expression } && ReferenceEquals(expression, step[0]));
    }
}
