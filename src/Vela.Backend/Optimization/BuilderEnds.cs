using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;
using Vela.Runtime;

namespace Vela.Backend.Optimization;

/// <summary>
/// Finds the places where a function stops using the text builders that nobody else has, so that the next text can use them.
/// </summary>
/// <remarks>
/// Each way out of the block of a variable has one place, which runs after every use of the text builder. A variable with a way
/// out that is not understood has none. An exception has no place either, and the text builder is then lost, as any other object.
/// Variables that would seldom find a free text builder have no places either: the last ones when many are in use at the same
/// time, and one that is in use while the function calls itself, because each level of the calls has its own.
/// </remarks>
internal sealed class BuilderEnds
{
    // The text builders in use at the same time, those of the loops around included. It limits how many times the search goes
    // through each statement, and how many text builders each way out gives back.
    private const int MaximumInUse = 16;

    private readonly IReadOnlyDictionary<int, int[]> _uses;
    private readonly int[] _selfCalls;
    private readonly HashSet<int> _variables = [];
    private readonly Dictionary<int, List<int>> _before = [];
    private readonly Dictionary<int, List<int>> _after = [];
    private readonly Dictionary<int, int> _lastTexts = [];

    // Where the search ended for each text builder in use at this point, and the loops around its variable.
    private readonly List<(int End, int Loops)> _inUse = [];
    private int _loops;

    private BuilderEnds(IReadOnlyDictionary<int, int[]> uses, int[] selfCalls)
    {
        _uses = uses;
        _selfCalls = selfCalls;
    }

    internal static BuilderEnds None { get; } = new(new Dictionary<int, int[]>(), []);

    /// <summary>Returns the places of the text builders of a function.</summary>
    /// <param name="statements">The statements of the function.</param>
    /// <param name="hasResult">Whether the function returns a value, which can be the one of its last expression.</param>
    /// <param name="uses">The positions where the program uses each text builder, in order, by the position of its variable.</param>
    /// <param name="name">
    /// The name of the function, or null when a text builder can be in use while it calls itself. That is worth it when the calls
    /// return a text, because it usually goes into the one in use: the texts are longer, and memory that is already large saves more.
    /// </param>
    internal static BuilderEnds Of(IReadOnlyList<StatementSyntax> statements, bool hasResult, IReadOnlyDictionary<int, int[]> uses, string? name)
    {
        if (uses.Count == 0)
        {
            return None;
        }

        var ends = new BuilderEnds(uses, name is null ? [] : SelfCalls(statements, name));
        ends.VisitStatements(statements, hasResult);
        return ends;
    }

    /// <summary>Whether all the ways out of the block of a variable are understood.</summary>
    /// <param name="variable">The position of the name in the declaration.</param>
    internal bool Has(int variable) => _variables.Contains(variable);

    /// <summary>Finds the variable whose text builder has its last use in a call of <c>to_text</c>.</summary>
    /// <param name="method">The position of the name of the method.</param>
    /// <param name="variable">The position of the name in the declaration.</param>
    internal bool IsLastText(int method, out int variable) => _lastTexts.TryGetValue(method, out variable);

    /// <summary>Returns the variables whose text builder is free before a statement that leaves their block.</summary>
    /// <param name="statement">The position of the statement.</param>
    internal IReadOnlyList<int> Before(int statement) => _before.GetValueOrDefault(statement) ?? [];

    /// <summary>Returns the variables whose text builder is free after a statement.</summary>
    /// <param name="statement">The position of the statement.</param>
    internal IReadOnlyList<int> After(int statement) => _after.GetValueOrDefault(statement) ?? [];

    private void VisitStatements(IReadOnlyList<StatementSyntax> statements, bool hasResult)
    {
        for (var index = 0; index < statements.Count; index++)
        {
            var statement = statements[index];
            var variable = statement switch
            {
                LetStatementSyntax let => let.Identifier.Span.Start,
                VarStatementSyntax changing => changing.Identifier.Span.Start,
                _ => -1
            };
            if (_uses.TryGetValue(variable, out var uses) && uses.Length > 0)
            {
                _ = _inUse.RemoveAll(other => other.End <= variable);
                if (_inUse.Count < MaximumInUse && _inUse.Count(other => other.Loops == _loops) < VelaTextBuilders.MaximumCount)
                {
                    _inUse.Add((Close(variable, uses, statements, index, hasResult), _loops));
                }
            }

            Visit(statement, hasResult && index == statements.Count - 1);
        }
    }

    private void Visit(SyntaxNode node, bool hasResult)
    {
        switch (node)
        {
            case BlockSyntax block:
                VisitStatements(block.Statements, hasResult);
                break;
            case LambdaExpressionSyntax lambda:
                VisitStatements(lambda.Body.Statements, lambda.ReturnType is not NamedTypeSyntax { Identifier.Text: "Void" });
                break;
            case ForStatementSyntax or WhileStatementSyntax:
                _loops++;
                VisitChildren(node, hasResult: false);
                _loops--;
                break;
            default:
                VisitChildren(node, hasResult);
                break;
        }
    }

    private void VisitChildren(SyntaxNode node, bool hasResult)
    {
        foreach (var child in OperationTree.Children(node))
        {
            if (child is not null)
            {
                Visit(child, hasResult);
            }
        }
    }

    /// <summary>Finds the ways out of the block of a variable.</summary>
    /// <param name="variable">The position of the name in the declaration.</param>
    /// <param name="uses">The positions of the uses of the text builder.</param>
    /// <param name="statements">The statements of the block.</param>
    /// <param name="index">The place of the declaration in the block.</param>
    /// <param name="hasResult">Whether the last statement of the block can give the result of the function.</param>
    /// <returns>Where the search ended.</returns>
    private int Close(int variable, int[] uses, IReadOnlyList<StatementSyntax> statements, int index, bool hasResult)
    {
        var ways = new Ways(uses, [], []);
        StatementSyntax end;
        do
        {
            end = statements[++index];
            if (CountBefore(_selfCalls, end.Span.End) > CountBefore(_selfCalls, end.Span.Start) || !FindWays(end, ways, isInLoop: false, isInTry: false))
            {
                return end.Span.End;
            }
        }
        while (end.Span.End <= uses[^1]);

        var isResult = hasResult && index == statements.Count - 1;
        if (isResult && end is ExpressionStatementSyntax { Expression: var result })
        {
            if (!FindLastText(result, ways))
            {
                return end.Span.End;
            }
        }
        else if (isResult && HasValue(end))
        {
            return end.Span.End;
        }
        else if (end is not ReturnStatementSyntax)
        {
            Add(_after, end.Span.Start, variable);
        }

        foreach (var statement in ways.Exits)
        {
            Add(_before, statement, variable);
        }

        foreach (var method in ways.LastTexts)
        {
            _lastTexts.Add(method, variable);
        }

        _ = _variables.Add(variable);
        return end.Span.End;
    }

    /// <summary>Finds the statements that leave the block of a variable.</summary>
    /// <returns>Whether each one can end the use of the text builder.</returns>
    private static bool FindWays(SyntaxNode node, Ways ways, bool isInLoop, bool isInTry)
    {
        switch (node)
        {
            case LambdaExpressionSyntax or DeferStatementSyntax:
                // It does not use the text builder, and it does not leave the block.
                return true;
            case BreakStatementSyntax or ContinueStatementSyntax when isInLoop:
                return true;
            case ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax when isInTry:
                // The handler, or the rest of the block, can use the text builder when the result fails.
                return false;
            case ReturnStatementSyntax { Expression: { } result } when Count(ways.Uses, result) > 0:
                return FindLastText(result, ways);
            case ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax:
                ways.Exits.Add(node.Span.Start);
                return true;
            case TryStatementSyntax { FinallyClause: null } guard:
                return FindWays(guard.TryBlock, ways, isInLoop, isInTry: true) && guard.Catches.All(handler => FindWays(handler, ways, isInLoop, isInTry));
            default:
                foreach (var child in OperationTree.Children(node))
                {
                    if (child is not null && !FindWays(child, ways, isInLoop || node is ForStatementSyntax or WhileStatementSyntax, isInTry || node is TryStatementSyntax))
                    {
                        return false;
                    }
                }

                return true;
        }
    }

    /// <summary>
    /// Finds the only use of the text builder in an expression that leaves the block, when it is <c>to_text</c> and always runs once.
    /// </summary>
    private static bool FindLastText(ExpressionSyntax expression, Ways ways)
    {
        if (Count(ways.Uses, expression) != 1)
        {
            return false;
        }

        if (expression is CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member: { Text: "to_text" } method, Receiver: var receiver } }
            && Inner(receiver) is NameExpressionSyntax name && Array.BinarySearch(ways.Uses, name.Span.Start) >= 0)
        {
            ways.LastTexts.Add(method.Span.Start);
            return true;
        }

        IEnumerable<ExpressionSyntax> parts = expression switch
        {
            ParenthesizedExpressionSyntax group => [group.Expression],
            CallExpressionSyntax { Callee: MemberAccessExpressionSyntax member } call => [member.Receiver, .. call.Arguments.Select(static argument => argument.Expression)],
            CallExpressionSyntax call => call.Arguments.Select(static argument => argument.Expression),
            InterpolatedStringExpressionSyntax text => text.Holes,
            BinaryExpressionSyntax { OperatorToken.Text: "+" } sum => [sum.Left, sum.Right],
            _ => []
        };
        return parts.Any(part => FindLastText(part, ways));
    }

    /// <summary>Whether a statement can give the result of the function without <c>return</c>.</summary>
    private static bool HasValue(StatementSyntax statement) => statement is not (ForStatementSyntax or WhileStatementSyntax)
        && OperationTree.Walk(statement, enterBlocks: false).OfType<BlockSyntax>().Any(static block => block.Statements is [.., var last] && (last is ExpressionStatementSyntax || HasValue(last)));

    private static int Count(int[] uses, SyntaxNode node) => CountBefore(uses, node.Span.End) - CountBefore(uses, node.Span.Start);

    private static int CountBefore(int[] positions, int position)
    {
        var index = Array.BinarySearch(positions, position);
        return index < 0 ? ~index : index;
    }

    /// <summary>Returns the positions of the calls to a name, in order. A method with the same name of another class counts too.</summary>
    private static int[] SelfCalls(IReadOnlyList<StatementSyntax> statements, string name) =>
        [.. statements.SelectMany(static statement => OperationTree.Walk(statement)).OfType<CallExpressionSyntax>().Select(static call => call.Callee switch
        {
            NameExpressionSyntax callee => callee.Identifier,
            MemberAccessExpressionSyntax callee => callee.Member,
            _ => null
        }).OfType<SyntaxToken>().Where(callee => callee.Text == name).Select(static callee => callee.Span.Start).Order()];

    private static ExpressionSyntax Inner(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax group ? Inner(group.Expression) : expression;

    private static void Add(Dictionary<int, List<int>> places, int position, int variable)
    {
        if (!places.TryGetValue(position, out var variables))
        {
            places.Add(position, variables = []);
        }

        variables.Add(variable);
    }

    /// <param name="Uses">The positions of the uses of the text builder, in order.</param>
    /// <param name="Exits">The positions of the statements that leave the block without a use.</param>
    /// <param name="LastTexts">The positions of the names of the methods that are the last use.</param>
    private sealed record Ways(int[] Uses, List<int> Exits, List<int> LastTexts);
}
