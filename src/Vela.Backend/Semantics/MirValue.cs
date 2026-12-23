using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

internal enum MirTransfer { Own, Move, Borrow, BorrowMut }

internal enum MirOpcode
{
    Literal, Read, Member, Index, Unary, Await, Binary, AndThen, OrElse, Store,
    Group, Tuple, Call, List, Closure, Range, Interpolate, Match, Select, With
}

/// <summary>
/// A source operation has a stable identity, an ordered operand list and one result type.
/// AndThen, OrElse, Select and Match evaluate only the selected successor. Closure bodies
/// are separate lexical regions. The syntax object retains diagnostics and binding metadata.
/// </summary>
internal sealed class MirValue
{
    internal ExpressionSyntax Source { get; }
    internal MirOpcode Opcode { get; }
    internal string? Symbol { get; }
    internal ExpressionSyntax[] Inputs { get; }
    internal MirTransfer? Transfer { get; set; }
    internal VelaType? Type { get; set; }
    internal VelaType? NumericInput { get; private set; }
    internal FunctionDeclarationSyntax? CallTarget { get; set; }

    internal VelaType Promote(VelaType type) => NumericInput = type;

    private MirValue(ExpressionSyntax source, MirOpcode opcode, ExpressionSyntax[] inputs, string? symbol = null)
    {
        Source = source;
        Opcode = opcode;
        Inputs = inputs;
        Symbol = symbol;
    }

    internal static MirValue Lower(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax n => new(n, MirOpcode.Literal, []),
        NameExpressionSyntax n => new(n, MirOpcode.Read, [], n.Identifier.Text),
        MemberAccessExpressionSyntax n => new(n, MirOpcode.Member, [n.Receiver], n.Member.Text),
        IndexExpressionSyntax n => new(n, MirOpcode.Index, [n.Receiver, n.Index]),
        UnaryExpressionSyntax n => new(n, MirOpcode.Unary, [n.Operand], n.OperatorToken.Text),
        AwaitExpressionSyntax n => new(n, MirOpcode.Await, [n.Expression]),
        BinaryExpressionSyntax n => new(n, n.OperatorToken.Kind switch
        {
            TokenKind.AmpersandAmpersand => MirOpcode.AndThen,
            TokenKind.PipePipe => MirOpcode.OrElse,
            _ => MirOpcode.Binary
        }, [n.Left, n.Right], n.OperatorToken.Text),
        AssignmentExpressionSyntax n => new(n, MirOpcode.Store, [n.Target, n.Value], n.EqualsToken.Text),
        ParenthesizedExpressionSyntax n => new(n, MirOpcode.Group, [n.Expression]),
        TupleExpressionSyntax n => new(n, MirOpcode.Tuple, [.. n.Elements]),
        CallExpressionSyntax n => new(n, MirOpcode.Call, [n.Callee, .. n.Arguments.Select(a => a.Expression)]),
        ListExpressionSyntax n => new(n, MirOpcode.List, [.. n.Elements]),
        LambdaExpressionSyntax n => new(n, MirOpcode.Closure, []),
        RangeExpressionSyntax n => new(n, MirOpcode.Range, n.Step is null ? [n.Start, n.End] : [n.Start, n.End, n.Step],
            n.IsInclusive ? "..=" : ".."),
        InterpolatedStringExpressionSyntax n => new(n, MirOpcode.Interpolate, [.. n.Holes]),
        MatchExpressionSyntax n => new(n, MirOpcode.Match, [n.Subject, .. n.Arms.Select(a => a.Value)]),
        WithExpressionSyntax n => new(n, MirOpcode.With, [n.Receiver, .. n.Fields.Select(static field => field.Expression)]),
        IfExpressionSyntax n => new(n, MirOpcode.Select, [n.Condition, n.WhenTrue, n.WhenFalse]),
        _ => throw new InvalidOperationException($"No MIR instruction for {expression.GetType().Name}.")
    };
}
