using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Finds the short functions and methods of several statements, such as one that adds to two fields. Their checks make them
/// look large to .NET, so without a hint a loop calls them although the call takes longer than the work.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const int MaximumBodyNodes = 60;

    // Whether the body being emitted computes with Decimal. Its values stay in memory, so a function that expands others with
    // them needs a much larger frame: a recursive one would end the stack twenty times sooner, and none of them is faster.
    private bool _usesDecimal;

    /// <summary>Whether a function that has just been emitted does little enough to be expanded where it is called.</summary>
    /// <remarks>
    /// A text with values and a list also fill the frame of the caller. A body with several calls spends its time in them, and
    /// expanding each one inside the others would multiply the code.
    /// </remarks>
    private bool IsShortBody(FunctionDeclarationSyntax function)
    {
        if (!_optimize || _options.Profile || _options.Coverage || _options.DebugHooks || _usesDecimal || function.AsyncKeyword is not null || function.FfiKeyword is not null)
        {
            return false;
        }

        var nodes = 0;
        var calls = 0;
        foreach (var node in OperationTree.Walk(function.Body))
        {
            switch (node)
            {
                case BlockSyntax or ElseClauseSyntax or LetStatementSyntax or VarStatementSyntax or ExpressionStatementSyntax or IfStatementSyntax or ReturnStatementSyntax:
                    break;
                case StatementSyntax or LambdaExpressionSyntax or AwaitExpressionSyntax or MatchExpressionSyntax or InterpolatedStringExpressionSyntax or ListExpressionSyntax:
                case CallExpressionSyntax call when (!IsOperation(call) && ++calls > 1) || IsSelfCall(call, function):
                    return false;
            }

            if (++nodes > MaximumBodyNodes)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a call is written as one, but .NET only sees an operation or a new value.</summary>
    private bool IsOperation(CallExpressionSyntax call) =>
        (call.Callee is NameExpressionSyntax { Identifier.Text: var name } && (name is "some" or "none" || TryGetNumericType(name, out _))) || IsMathFunction(call);

    private static bool IsSelfCall(CallExpressionSyntax call, FunctionDeclarationSyntax function) => call.Callee switch
    {
        NameExpressionSyntax name => name.Identifier.Text == function.Identifier.Text,
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier.Text: "self" } } member => member.Member.Text == function.Identifier.Text,
        _ => false
    };
}
