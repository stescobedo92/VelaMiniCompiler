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

    /// <summary>Returns what a node does that .NET does worse in a method with expansions.</summary>
    private static LoopWork WorkOf(SyntaxNode node, WrittenBody body) => node switch
    {
        IndexExpressionSyntax or MemberAccessExpressionSyntax { Member.Text: "value" or "code_at" } => LoopWork.ReadsElements,
        CallExpressionSyntax call when body.QueueOperations.Contains(call) => LoopWork.UsesQueues,
        _ => LoopWork.None
    };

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
                    loop.HasSites = true;
                    method.Sites.Add(new ExpansionSite(site.Index, site.Target, loop.Depth, counts[site.Index]));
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

        return [.. methods.Where(method => method.Sites.Count > 0 || (isExpandable && method == function)).Select(static method => method.Summary())];
    }

    private sealed class Loop(int depth)
    {
        public int Depth => depth;

        public LoopDepths Depths => new(depth, HasSites ? 0 : depth);

        public LoopWork Work { get; set; }

        public bool HasSites { get; set; }

        /// <summary>Gets the functions that .NET always expands in the loop, once for each call.</summary>
        public List<string> AlwaysExpanded { get; } = [];
    }

    private sealed class Method(string name)
    {
        private readonly List<Loop> _loops = [];

        public string Name => name;

        public int Size { get; set; }

        public List<ExpansionSite> Sites { get; } = [];

        /// <summary>Starts a loop, or the code of the method that is outside its loops.</summary>
        public Loop Open(int depth)
        {
            var loop = new Loop(depth);
            _loops.Add(loop);
            return loop;
        }

        public MethodSummary Summary() => new(
            name,
            Size,
            _loops.Count > 1,
            _loops.Aggregate(LoopWork.None, static (work, loop) => work | loop.Work),
            _loops.Max(static loop => loop.Depths.DepthToKeep(loop.Work)),
            [.. _loops.SelectMany(static loop => loop.AlwaysExpanded.Select(target => (Target: target, loop.Depths)))
                .GroupBy(static call => call.Target, StringComparer.Ordinal)
                .Select(static calls => (calls.Key, calls.Count(), new LoopDepths(calls.Max(static call => call.Depths.Deepest), calls.Max(static call => call.Depths.WithoutSites))))],
            [.. Sites]);
    }
}
