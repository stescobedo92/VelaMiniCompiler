using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Finds what the loops of a body do, for the function and for each of its lambdas, which are other methods in .NET.</summary>
internal static class BodySurvey
{
    // How many variables .NET needs for a use of an option, compared to other nodes.
    private const int OptionSize = 6;

    /// <summary>Returns the name of a lambda in the call graph.</summary>
    /// <param name="caller">The name of the function or the lambda that has it.</param>
    public static string NameOf(string caller, LambdaExpressionSyntax lambda)
    {
        var end = caller.IndexOf('#', StringComparison.Ordinal);
        return string.Create(CultureInfo.InvariantCulture, $"{caller.AsSpan(0, end < 0 ? caller.Length : end)}#{lambda.Span.Start}");
    }

    /// <summary>Returns how many variables .NET needs for a node, compared to others.</summary>
    public static int SizeOf(SyntaxNode node) => node is MemberAccessExpressionSyntax { Member.Text: "value" or "has_value" } ? OptionSize : 1;

    /// <summary>Returns what a node does that .NET does worse in a method with expansions, or in a loop.</summary>
    private static LoopWork WorkOf(SyntaxNode node, WrittenBody body) => node switch
    {
        IndexExpressionSyntax or MemberAccessExpressionSyntax { Member.Text: "value" or "code_at" } => LoopWork.ReadsElements,
        CallExpressionSyntax call => body.Operations.GetValueOrDefault(call),
        IfExpressionSyntax choice when IsPlain(choice.WhenTrue) && IsPlain(choice.WhenFalse) => LoopWork.Chooses,
        BlockSyntax block when HasPlainChoice(block) => LoopWork.Chooses,
        _ => LoopWork.None
    };

    /// <summary>Whether .NET can write an <c>if</c> of a block without a jump.</summary>
    /// <remarks>
    /// It only does it outside loops. The step of a hash or of a random generator took up to three times as long in the loop,
    /// because the processor cannot guess such a jump.
    /// </remarks>
    private static bool HasPlainChoice(BlockSyntax block)
    {
        for (var index = 0; index < block.Statements.Count; index++)
        {
            if (block.Statements[index] is IfStatementSyntax { ThenBlock.Statements: [var chosen] } choice)
            {
                var other = choice.ElseClause is { } clause ? clause.Block.Statements is [var only] ? only : null
                    : chosen is not ReturnStatementSyntax ? chosen
                    : index + 1 < block.Statements.Count ? block.Statements[index + 1] : null;
                if ((SetsVariable(chosen) && SetsVariable(other)) || (ReturnsPlain(chosen) && ReturnsPlain(other)))
                {
                    return true;
                }
            }
        }

        return false;

        static bool SetsVariable(StatementSyntax? statement) =>
            statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax } assignment } && IsPlain(assignment.Value);

        static bool ReturnsPlain(StatementSyntax? statement) => statement is ReturnStatementSyntax { Expression: { } value } && IsPlain(value);
    }

    /// <summary>Whether a value only has variables, fields, literals and operators.</summary>
    private static bool IsPlain(ExpressionSyntax value) => OperationTree.Walk(value).All(static node => node is LiteralExpressionSyntax or NameExpressionSyntax
        or MemberAccessExpressionSyntax { Member.Text: not "value" } or UnaryExpressionSyntax or BinaryExpressionSyntax or ParenthesizedExpressionSyntax);

    /// <summary>Returns the methods of a body that have calls to choose, and the function itself if others can expand it.</summary>
    /// <param name="counts">How many times the code has the call of each site.</param>
    public static MethodSummary[] Of(WrittenBody body, IEnumerable<SyntaxNode> code, int[] counts, bool isExpandable)
    {
        var function = new Method(body.Name);
        var methods = new List<Method> { function };
        var pending = new Stack<(SyntaxNode Node, Method Method, Loop Loop)>();
        var start = function.Open(depth: 0);
        foreach (var statement in code.Reverse())
        {
            pending.Push((statement, function, start));
        }

        while (pending.TryPop(out var item))
        {
            var (node, method, loop) = item;
            method.Size += SizeOf(node);
            loop.Work |= WorkOf(node, body);
            switch (node)
            {
                case LambdaExpressionSyntax lambda:
                    // A lambda usually runs many times, so its code counts as the one of a loop.
                    var other = new Method(NameOf(method.Name, lambda));
                    methods.Add(other);
                    pending.Push((lambda.Body, other, other.Open(depth: 1)));
                    continue;
                case ForStatementSyntax iteration:
                    pending.Push((iteration.Body, method, method.Open(loop.Depth + 1)));
                    pending.Push((iteration.Collection, method, loop));
                    continue;
                case WhileStatementSyntax repetition:
                    var inner = method.Open(loop.Depth + 1);
                    pending.Push((repetition.Body, method, inner));
                    pending.Push((repetition.Condition, method, inner));
                    continue;
                case CallExpressionSyntax call when body.Sites.TryGetValue(call, out var site):
                    loop.Sites.Add(new ExpansionSite(site.Index, site.Target, counts[site.Index]));
                    break;
                case CallExpressionSyntax call when body.AlwaysExpanded.TryGetValue(call, out var expanded):
                    loop.AlwaysExpanded.Add(expanded);
                    break;
            }

            foreach (var child in OperationTree.Children(node).Reverse())
            {
                if (child is not null)
                {
                    pending.Push((child, method, loop));
                }
            }
        }

        return [.. methods.Select(static method => method.Summary()).Where((method, index) => method.HasSites || (isExpandable && index == 0))];
    }

    private sealed class Loop(int depth)
    {
        public int Depth => depth;

        public LoopWork Work { get; set; }

        /// <summary>Gets the functions that .NET always expands in the loop, once for each call.</summary>
        public List<string> AlwaysExpanded { get; } = [];

        public List<ExpansionSite> Sites { get; } = [];

        public LoopSummary Summary() => new(
            depth, Work, [.. AlwaysExpanded.CountBy(static target => target, StringComparer.Ordinal).Select(static call => (call.Key, call.Value))], [.. Sites]);
    }

    private sealed class Method(string name)
    {
        private readonly List<Loop> _loops = [];

        public string Name => name;

        public int Size { get; set; }

        /// <summary>Starts a loop, or the code of the method that is outside its loops.</summary>
        public Loop Open(int depth)
        {
            var loop = new Loop(depth);
            _loops.Add(loop);
            return loop;
        }

        public MethodSummary Summary() => new(name, Size, [.. _loops.Select(static loop => loop.Summary())]);
    }
}
