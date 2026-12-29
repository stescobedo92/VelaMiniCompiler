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

    /// <summary>Whether a name in the call graph is the one of a lambda in the code of a body.</summary>
    public static bool IsLambdaOf(string body, string name) =>
        name.Length > body.Length && name[body.Length] == '#' && name.StartsWith(body, StringComparison.Ordinal);

    /// <summary>Returns how many variables .NET needs for a node, compared to others.</summary>
    public static int SizeOf(SyntaxNode node) => node is MemberAccessExpressionSyntax { Member.Text: "value" or "has_value" } ? OptionSize : 1;

    /// <summary>Returns what a node does that .NET does worse in a method with expansions, or in a loop.</summary>
    private static LoopWork WorkOf(SyntaxNode node, WrittenBody body) => node switch
    {
        IndexExpressionSyntax or MemberAccessExpressionSyntax { Member.Text: "value" or "code_at" } => LoopWork.ReadsElements,
        CallExpressionSyntax call => body.Operations.GetValueOrDefault(call),
        _ => Chooses(node) ? LoopWork.Chooses : LoopWork.None
    };

    /// <summary>Whether .NET could write a choice between two values without a jump, which it only does outside loops.</summary>
    /// <remarks>
    /// Only .NET knows which ones it writes that way, so this is true unless one of the sides has to jump: it stores in a field or
    /// an element, or it reads an element or what may be missing.
    /// </remarks>
    /// <param name="node">An expression, or the block that has an <c>if</c>.</param>
    public static bool Chooses(SyntaxNode node) => node switch
    {
        MatchExpressionSyntax or MatchStatementSyntax or SwitchStatementSyntax => true,
        IfExpressionSyntax choice => IsPlain(choice.WhenTrue) && IsPlain(choice.WhenFalse),
        BlockSyntax block => block.Statements.Index().Any(item => item.Item is IfStatementSyntax choice && Chooses(choice, block.Statements, item.Index + 1)),
        _ => false
    };

    /// <param name="block">The statements around the <c>if</c>, which are its other side when it returns.</param>
    /// <param name="next">The position of the statement after the <c>if</c>.</param>
    private static bool Chooses(IfStatementSyntax choice, IReadOnlyList<StatementSyntax> block, int next)
    {
        var first = choice.ThenBlock.Statements;
        var second = choice.ElseClause?.Block.Statements;
        return first is [.., ReturnStatementSyntax]
            ? (second ?? block) is [.., ReturnStatementSyntax] && IsPlain(first) && (second is null ? IsPlain(block, next) : IsPlain(second))
            : second is not [.., ReturnStatementSyntax] && IsPlain(first) && (second is null || IsPlain(second));
    }

    /// <summary>Whether some statements only compute a value that they return, or that they give to one variable of the code around them.</summary>
    private static bool IsPlain(IReadOnlyList<StatementSyntax> statements, int start = 0)
    {
        var values = statements.Skip(start).Select(static statement => statement switch
        {
            LetStatementSyntax constant => constant.Initializer,
            VarStatementSyntax variable => variable.Initializer,
            ConstStatementSyntax constant => constant.Initializer,
            ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax } assignment } => assignment.Value,
            ReturnStatementSyntax result => result.Expression,
            _ => null
        });
        var changed = statements.Skip(start).OfType<ExpressionStatementSyntax>()
            .Select(static statement => statement.Expression is AssignmentExpressionSyntax { Target: NameExpressionSyntax target } ? target.Identifier.Text : string.Empty)
            .Except(statements.Skip(start).OfType<VarStatementSyntax>().Select(static variable => variable.Identifier.Text), StringComparer.Ordinal);
        return statements.Count > start && values.All(static value => value is not null && IsPlain(value)) && changed.Count() < 2;
    }

    /// <summary>Whether a value comes from variables, fields, operators and calls. A call can be a conversion, or a function that .NET expands.</summary>
    private static bool IsPlain(ExpressionSyntax value) => OperationTree.Walk(value).All(static node => node is LiteralExpressionSyntax or NameExpressionSyntax
        or MemberAccessExpressionSyntax { Member.Text: not ("value" or "code_at") } or UnaryExpressionSyntax or BinaryExpressionSyntax or ParenthesizedExpressionSyntax
        or IfExpressionSyntax or CallExpressionSyntax or CallArgumentSyntax);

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
