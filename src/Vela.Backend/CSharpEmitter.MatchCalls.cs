using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Decides which functions with a match .NET should expand in the functions that call them. The hint applies to every call,
/// and the code of a match has a part for each case. A loop gains much more than that costs. A recursion, or a hot function
/// that rarely makes the call, only gets more code and a larger frame, so a function that no loop calls does not get the hint.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>
    /// What the calls of a program say about its functions and methods. They are known by name, without the type of the
    /// object that has a method, so two of them can share an entry. That only changes how fast a program is.
    /// </summary>
    /// <param name="Repeated">The ones that a loop or a closure calls, itself or through short functions.</param>
    /// <param name="Large">The short ones that create texts or lists, which .NET expands as well.</param>
    /// <param name="Texts">The names of the constants that are texts.</param>
    private sealed record ProgramCalls(HashSet<string> Repeated, HashSet<string> Large, HashSet<string> Texts);

    private Lazy<ProgramCalls> _calls = null!;

    /// <summary>
    /// Whether some call of a function repeats, and its match does not create texts or lists nor compare texts. That work
    /// costs much more than the call.
    /// </summary>
    private bool IsMatchWorthExpanding(FunctionDeclarationSyntax function, SyntaxNode result, bool isHot) =>
        // Tools do not run the program, and nothing is known about the calls to a library.
        _semantic is null
        && (isHot || _libraryMode || _calls.Value.Repeated.Contains(function.Identifier.Text))
        && !OperationTree.Walk(result).Any(node => node switch
        {
            CallExpressionSyntax call => CalledName(call) is { } name && _calls.Value.Large.Contains(name),
            ValueMatchPatternSyntax pattern => OperationTree.Walk(pattern.Value).Any(IsText),
            _ => CreatesTextOrList(node)
        });

    private static bool CreatesTextOrList(SyntaxNode node) => node is InterpolatedStringExpressionSyntax or ListExpressionSyntax;

    /// <summary>Whether an operand of the constant of a case is a text. The case then compares texts.</summary>
    private bool IsText(SyntaxNode operand) => operand switch
    {
        LiteralExpressionSyntax literal => literal.LiteralToken.Kind == TokenKind.StringLiteral,
        NameExpressionSyntax name => _calls.Value.Texts.Contains(name.Identifier.Text),
        MemberAccessExpressionSyntax member => _calls.Value.Texts.Contains(member.Member.Text),
        _ => false
    };

    private static string? CalledName(CallExpressionSyntax call) => call.Callee switch
    {
        NameExpressionSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Member.Text,
        _ => null
    };

    /// <summary>What a program says about a function that only returns an expression or a match.</summary>
    private sealed class ShortFunction(string name)
    {
        public string Name => name;
        public List<string> Callees { get; } = [];
        public int Nodes { get; set; }
        public bool HasMatch { get; set; }
        public bool CreatesTextOrList { get; set; }
    }

    /// <summary>Visits every node of a program once, and then every call between its short functions at most twice.</summary>
    private ProgramCalls FindCalls(CompilationUnitSyntax root)
    {
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        var functions = new List<ShortFunction>();
        var pending = new Stack<(SyntaxNode Node, bool IsRepeated, ShortFunction? Owner)>();
        pending.Push((root, false, null));
        while (pending.TryPop(out var item))
        {
            var (node, isRepeated, owner) = item;
            if (owner is not null && CountsAsNode(node))
            {
                owner.Nodes++;
                owner.HasMatch |= node is MatchExpressionSyntax or MatchStatementSyntax;
                owner.CreatesTextOrList |= CreatesTextOrList(node);
            }

            switch (node)
            {
                case ForStatementSyntax or WhileStatementSyntax or LambdaExpressionSyntax:
                    isRepeated = true;
                    break;
                case CallExpressionSyntax call when CalledName(call) is { } name:
                    owner?.Callees.Add(name);
                    if (isRepeated)
                    {
                        _ = repeated.Add(name);
                    }

                    break;

                // The function that receives another one can call it many times.
                case CallArgumentSyntax { Expression: NameExpressionSyntax value }:
                    _ = repeated.Add(value.Identifier.Text);
                    break;

                // The result is all that the body has.
                case FunctionDeclarationSyntax function when OnlyValue(function) is not null:
                    owner = new ShortFunction(function.Identifier.Text);
                    functions.Add(owner);
                    break;
            }

            foreach (var child in OperationTree.Children(node))
            {
                if (child is not null)
                {
                    pending.Push((child, isRepeated, node is FunctionDeclarationSyntax && child is not BlockSyntax ? null : owner));
                }
            }
        }

        var large = new HashSet<string>(StringComparer.Ordinal);
        var callees = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var function in functions.Where(static function => function.Nodes <= MaximumShortNodes))
        {
            // A match that creates texts or lists stays a call, so the functions that call it do not grow.
            if (function is { CreatesTextOrList: true, HasMatch: false })
            {
                _ = large.Add(function.Name);
            }

            foreach (var callee in function.Callees)
            {
                Add(callees, function.Name, callee);
                if (!function.HasMatch)
                {
                    Add(callers, callee, function.Name);
                }
            }
        }

        Spread(repeated, callees);
        Spread(large, callers);

        // A case with the name of a member of an enum is that member.
        var texts = _constants.Values.Where(static constant => constant.Value?.Type.IsSameAs(VelaType.Text) == true)
            .Select(static constant => constant.Syntax.Identifier.Text).ToHashSet(StringComparer.Ordinal);
        texts.ExceptWith(_enums.Values.SelectMany(static symbol => symbol.Syntax.Members).Select(static member => member.Identifier.Text));
        return new ProgramCalls(repeated, large, texts);

        static void Add(Dictionary<string, List<string>> calls, string from, string to)
        {
            if (!calls.TryGetValue(from, out var names))
            {
                calls[from] = names = [];
            }

            names.Add(to);
        }

        static void Spread(HashSet<string> names, Dictionary<string, List<string>> calls)
        {
            var added = new Stack<string>(names);
            while (added.TryPop(out var name))
            {
                foreach (var next in calls.GetValueOrDefault(name) ?? [])
                {
                    if (names.Add(next))
                    {
                        added.Push(next);
                    }
                }
            }
        }
    }
}
