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
/// The last <c>to_text</c> gives back the text builder when it can, and does not wait for the end of its statement. A loop over
/// the lines of a large text would keep the characters twice.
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
    private readonly HashSet<int> _early = [];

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

    /// <summary>
    /// Whether a call of <c>to_text</c> can give back the text builder before one of the places of <see cref="Before"/> or
    /// <see cref="After"/>, so the variable has to say it.
    /// </summary>
    /// <param name="variable">The position of the name in the declaration.</param>
    internal bool CanEndEarly(int variable) => _early.Contains(variable);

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
        var ways = new Ways(uses, [], [], []);
        StatementSyntax end;
        ExpressionSyntax? start;
        bool isFinished;
        do
        {
            end = statements[++index];
            start = StartOf(end);
            isFinished = start is not null && end.Span.End > uses[^1] && Count(uses, end) == 1 && FindLastText(start, ways);
            var span = isFinished ? start!.Span : end.Span;
            if (CountBefore(_selfCalls, span.End) > CountBefore(_selfCalls, span.Start) || (!isFinished && !FindWays(end, ways, isInLoop: false, isInTry: false)))
            {
                return span.End;
            }
        }
        while (end.Span.End <= uses[^1]);

        if (!isFinished && end is not ReturnStatementSyntax)
        {
            if (hasResult && index == statements.Count - 1 && (end is ExpressionStatementSyntax || HasValue(end)))
            {
                // The function ends in the statement, so it has no place after it.
                return end.Span.End;
            }

            FindEarlyTexts(end, ways, isUsedAfter: false);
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

        foreach (var method in ways.EarlyTexts)
        {
            _lastTexts.Add(method, variable);
            _ = _early.Add(variable);
        }

        _ = _variables.Add(variable);
        return isFinished ? start!.Span.End : end.Span.End;
    }

    /// <summary>Returns the expression that a statement computes first, and only once.</summary>
    private static ExpressionSyntax? StartOf(StatementSyntax statement) => statement switch
    {
        LetStatementSyntax let => let.Initializer,
        VarStatementSyntax changing => changing.Initializer,
        ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax } assignment } => assignment.Value,
        ExpressionStatementSyntax { Expression: var value } => value,
        ForStatementSyntax loop => loop.Collection,
        IfStatementSyntax test => test.Condition,
        MatchStatementSyntax match => match.Expression,
        SwitchStatementSyntax selection => selection.Expression,
        _ => null
    };

    /// <summary>Finds the calls of <c>to_text</c> that are the last use of the text builder when the program goes through them.</summary>
    /// <param name="node">A part of the last statement that uses the text builder.</param>
    /// <param name="ways">Where to add the calls.</param>
    /// <param name="isUsedAfter">Whether something can use the text builder after the part.</param>
    private static void FindEarlyTexts(SyntaxNode node, Ways ways, bool isUsedAfter)
    {
        // The search for the ways out has the texts of a return, and the condition of a while repeats.
        if (isUsedAfter || Count(ways.Uses, node) == 0 || node is ReturnStatementSyntax or WhileStatementSyntax or MatchPatternSyntax)
        {
            return;
        }

        if (LastText(node, ways) is { } method)
        {
            ways.EarlyTexts.Add(method);
            return;
        }

        foreach (var child in OperationTree.Children(node))
        {
            if (child is not null && !(node is ForStatementSyntax && child is BlockSyntax))
            {
                FindEarlyTexts(child, ways, IsUsedAfter(node, child, ways.Uses));
            }
        }
    }

    /// <summary>Whether a part of a statement can run after another one of its parts and use the text builder.</summary>
    private static bool IsUsedAfter(SyntaxNode node, SyntaxNode child, int[] uses) => (node, child) switch
    {
        // Only one of these runs, and nothing of its statement after it.
        (IfStatementSyntax test, _) when child != test.Condition => false,
        (IfExpressionSyntax choice, _) when child != choice.Condition => false,
        (SwitchCaseSyntax, not BlockSyntax) => true,
        (MatchCaseSyntax or SwitchCaseSyntax, _) => false,
        (MatchStatementSyntax match, _) when child != match.Expression => false,
        (MatchExpressionSyntax match, _) when child != match.Subject => false,
        (SwitchStatementSyntax selection, _) when child != selection.Expression => false,
        (BlockSyntax, _) => CountBefore(uses, node.Span.End) > CountBefore(uses, child.Span.End),
        _ => Count(uses, node) > Count(uses, child)
    };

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

        if (LastText(expression, ways) is { } method)
        {
            ways.LastTexts.Add(method);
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

    /// <summary>Returns the position of the name of the method when an expression is <c>to_text</c> of the text builder.</summary>
    private static int? LastText(SyntaxNode node, Ways ways) =>
        node is CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member: { Text: "to_text" } method, Receiver: var receiver } }
        && Inner(receiver) is NameExpressionSyntax name && Array.BinarySearch(ways.Uses, name.Span.Start) >= 0 ? method.Span.Start : null;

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
    /// <param name="LastTexts">The positions of the names of the methods that are the last use before the function leaves the block.</param>
    /// <param name="EarlyTexts">Those that are the last use when they run.</param>
    private sealed record Ways(int[] Uses, List<int> Exits, List<int> LastTexts, List<int> EarlyTexts);
}
