using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>Knows which values of a loop depend on others, to tell whether a branch gains from being written without a jump.</summary>
/// <remarks>
/// A jump that the processor guesses costs almost nothing, and what comes after it does not wait for the condition. Arithmetic
/// always costs the same, and what uses its result waits. So arithmetic loses when a later iteration needs that result to
/// compute the same condition, unless nobody can guess the condition.
/// </remarks>
/// <param name="loop">The loop.</param>
/// <param name="isConversion">Whether a call only changes the type of a number.</param>
internal sealed class LoopFlow(StatementSyntax loop, Func<CallExpressionSyntax, bool> isConversion)
{
    // The most names that a search follows, so that the time grows with the size of the loop and not with its square.
    private const int MaximumSearch = 256;

    private Dataflow? _flow;

    private Dataflow Flow => _flow ??= FlowOf(loop);

    /// <summary>Whether a condition only compares counters and what the loop does not change, so its result follows a pattern.</summary>
    internal bool IsSteady(ExpressionSyntax condition) => OperationTree.Walk(condition).All(node =>
        node is LiteralExpressionSyntax or BinaryExpressionSyntax or UnaryExpressionSyntax || IsUnchanged(node));

    /// <summary>Whether an expression names an object that is the same one in every iteration.</summary>
    internal bool IsFixed(ExpressionSyntax target) => OperationTree.Walk(target).All(IsUnchanged);

    /// <summary>
    /// Whether a condition depends on some variables of this iteration or of an earlier one. It also returns true when the
    /// search is too long.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <param name="variables">The variables.</param>
    /// <param name="isObject">Whether a name is a variable with an object, which a call can change.</param>
    internal bool DependsOn(ExpressionSyntax condition, HashSet<string> variables, Func<string, bool> isObject)
    {
        var seen = NamesOf(condition);
        var pending = new Stack<string>(seen);
        var remaining = MaximumSearch;
        while (pending.TryPop(out var name))
        {
            if (variables.Contains(name))
            {
                return true;
            }

            Follow(Flow.Sources, name);
            if (isObject(name))
            {
                Follow(Flow.Received, name);
            }

            if (remaining < 0)
            {
                return true;
            }
        }

        return false;

        void Follow(Dictionary<string, List<HashSet<string>>> places, string name)
        {
            foreach (var names in places.GetValueOrDefault(name) ?? [])
            {
                remaining -= names.Count + 1;
                if (remaining < 0)
                {
                    return;
                }

                foreach (var source in names)
                {
                    if (seen.Add(source))
                    {
                        pending.Push(source);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Returns the number whose parity a condition tests, as <c>n % 2 == 0</c> and <c>(n &amp; 1) == 1</c> do, and whether the
    /// condition is true for the odd ones.
    /// </summary>
    internal static (ExpressionSyntax Number, bool IsOdd)? ParityOf(ExpressionSyntax condition)
    {
        if (Unwrap(condition) is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.EqualsEquals or TokenKind.BangEquals } test
            || Unwrap(test.Left) is not BinaryExpressionSyntax part)
        {
            return null;
        }

        // The remainder of a negative odd number is -1, so only its comparison with zero tests the parity.
        var isEqual = test.OperatorToken.Kind == TokenKind.EqualsEquals;
        return part.OperatorToken.Kind switch
        {
            TokenKind.Percent when IsLiteral(part.Right, 2) && IsLiteral(test.Right, 0) => (part.Left, !isEqual),
            TokenKind.Ampersand when IsLiteral(part.Right, 1) && IsLiteral(test.Right, 0) => (part.Left, !isEqual),
            TokenKind.Ampersand when IsLiteral(part.Right, 1) && IsLiteral(test.Right, 1) => (part.Left, isEqual),
            _ => null
        };
    }

    /// <summary>Whether a condition only compares variables, literals and lengths, so it can run when a program would skip it.</summary>
    internal static bool CanAlwaysRun(ExpressionSyntax condition) => OperationTree.Walk(condition).All(static node => node switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or ParenthesizedExpressionSyntax => true,
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax, Member.Text: "count" or "length" } => true,
        UnaryExpressionSyntax unary => unary.OperatorToken.Kind == TokenKind.Bang,
        BinaryExpressionSyntax binary => IsComparison(binary.OperatorToken.Kind) || binary.OperatorToken.Kind is TokenKind.AmpersandAmpersand or TokenKind.PipePipe,
        _ => false
    });

    internal static bool IsComparison(TokenKind operation) => operation is TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual
        or TokenKind.EqualsEquals or TokenKind.BangEquals;

    internal static bool IsLiteral(ExpressionSyntax expression, long number) =>
        Unwrap(expression) is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long value } } && value == number;

    internal static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax group)
        {
            expression = group.Expression;
        }

        return expression;
    }

    /// <summary>
    /// Whether a condition compares two elements at a short fixed distance, as <c>items[child + 1] &gt; items[child]</c> does.
    /// That is how a program chooses between two neighbours, and both are in memory at the same time.
    /// </summary>
    internal static bool ComparesNeighbours(ExpressionSyntax condition) =>
        Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual } comparison
        && Unwrap(comparison.Left) is IndexExpressionSyntax left && Unwrap(comparison.Right) is IndexExpressionSyntax right
        && KeptElements.IsSame(left.Receiver, right.Receiver) && KeptElements.IsSame(BaseOf(left.Index), BaseOf(right.Index));

    /// <summary>Returns an index without the literal that it adds or subtracts.</summary>
    private static ExpressionSyntax BaseOf(ExpressionSyntax index) =>
        Unwrap(index) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum
        && Unwrap(sum.Right) is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long and <= KeptElements.MaximumOffset } } ? sum.Left : index;

    /// <summary>Whether a part of an expression has the same value in every iteration, except the counters. A call can change any field.</summary>
    private bool IsUnchanged(SyntaxNode node) => node switch
    {
        ParenthesizedExpressionSyntax => true,
        NameExpressionSyntax name => !Flow.Sources.ContainsKey(name.Identifier.Text),
        MemberAccessExpressionSyntax member => !Flow.HasCalls && !Flow.Sources.ContainsKey(member.Member.Text),
        _ => false
    };

    private static HashSet<string> NamesOf(ExpressionSyntax expression)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        AddNames(expression, names);
        return names;
    }

    private static void AddNames(ExpressionSyntax expression, HashSet<string> names)
    {
        foreach (var node in OperationTree.Walk(expression))
        {
            if (node is NameExpressionSyntax name)
            {
                _ = names.Add(name.Identifier.Text);
            }
            else if (node is MemberAccessExpressionSyntax member)
            {
                _ = names.Add(member.Member.Text);
            }
        }
    }

    private Dataflow FlowOf(StatementSyntax loop)
    {
        var flow = new Dataflow();
        foreach (var node in OperationTree.Walk(loop))
        {
            switch (node)
            {
                case LetStatementSyntax variable:
                    Add(flow.Sources, variable.Identifier, NamesOf(variable.Initializer));
                    break;
                case VarStatementSyntax variable:
                    Add(flow.Sources, variable.Identifier, NamesOf(variable.Initializer));
                    break;
                case TupleDestructuringStatementSyntax parts:
                    AddAll(parts.Bindings, NamesOf(parts.Initializer));
                    break;
                case RecordDestructuringStatementSyntax parts:
                    AddAll(parts.Fields, NamesOf(parts.Initializer));
                    break;
                case ForStatementSyntax { Collection: not RangeExpressionSyntax } inner:
                    AddAll(inner.DestructuringBindings ?? [inner.Identifier], NamesOf(inner.Collection));
                    break;
                case MatchStatementSyntax match:
                    var subject = NamesOf(match.Expression);
                    foreach (var part in match.Cases)
                    {
                        AddAll((part.Pattern as VariantMatchPatternSyntax)?.Bindings ?? [], subject);
                    }

                    break;
                case AssignmentExpressionSyntax assignment when !IsStep(assignment) && PlaceOf(assignment.Target) is { } place:
                    var value = NamesOf(assignment.Value);
                    Add(flow.Sources, place, value);

                    // A method can read the field or the element later.
                    if (OwnerOf(assignment.Target) is { } owner && owner.Text != place.Text)
                    {
                        Add(flow.Received, owner, value);
                    }

                    break;
                case CallExpressionSyntax call when !isConversion(call):
                    flow.HasCalls = true;

                    // A method can keep its arguments in the object, and a function in the objects that it receives.
                    var owners = call.Arguments.Select(static argument => argument.Expression).Append(call.Callee).Select(OwnerOf).OfType<SyntaxToken>().ToList();
                    if (owners.Count > 0 && call.Arguments.Count > 0)
                    {
                        var arguments = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var argument in call.Arguments)
                        {
                            AddNames(argument.Expression, arguments);
                        }

                        owners.ForEach(name => Add(flow.Received, name, arguments));
                    }

                    break;
            }
        }

        return flow;

        void AddAll(IEnumerable<SyntaxToken> names, HashSet<string> values)
        {
            foreach (var name in names)
            {
                Add(flow.Sources, name, values);
            }
        }

        static void Add(Dictionary<string, List<HashSet<string>>> places, SyntaxToken name, HashSet<string> values)
        {
            if (!places.TryGetValue(name.Text, out var all))
            {
                places[name.Text] = all = [];
            }

            all.Add(values);
        }
    }

    /// <summary>Returns the name of the variable, the field or the collection that an assignment changes.</summary>
    private static SyntaxToken? PlaceOf(ExpressionSyntax target) => target switch
    {
        ParenthesizedExpressionSyntax group => PlaceOf(group.Expression),
        NameExpressionSyntax name => name.Identifier,
        MemberAccessExpressionSyntax member => member.Member,
        IndexExpressionSyntax index => PlaceOf(index.Receiver),
        _ => null
    };

    /// <summary>Returns the variable through which an expression reaches a place, or null for any other expression.</summary>
    private static SyntaxToken? OwnerOf(ExpressionSyntax target) => target switch
    {
        ParenthesizedExpressionSyntax group => OwnerOf(group.Expression),
        NameExpressionSyntax name => name.Identifier,
        MemberAccessExpressionSyntax member => OwnerOf(member.Receiver),
        IndexExpressionSyntax index => OwnerOf(index.Receiver),
        _ => null
    };

    /// <summary>Whether an assignment moves a counter, as <c>i += 1</c> and <c>i = i + 1</c> do.</summary>
    private static bool IsStep(AssignmentExpressionSyntax assignment) => assignment.Target is NameExpressionSyntax target
        && (assignment.IsCompound
            ? assignment.BinaryOperatorKind is TokenKind.Plus or TokenKind.Minus && Unwrap(assignment.Value) is LiteralExpressionSyntax
            : assignment.Value is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus, Left: NameExpressionSyntax left, Right: LiteralExpressionSyntax }
                && left.Identifier.Text == target.Identifier.Text);

    /// <summary>What a loop gives to each name.</summary>
    private sealed class Dataflow
    {
        /// <summary>The names in the values of each variable, field and collection. A counter is not here.</summary>
        public Dictionary<string, List<HashSet<string>>> Sources { get; } = new(StringComparer.Ordinal);

        /// <summary>The names in the values that a variable with an object receives through its fields, its methods and other functions.</summary>
        public Dictionary<string, List<HashSet<string>>> Received { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether the loop calls a function, which can change the fields of any object.</summary>
        public bool HasCalls { get; set; }
    }
}
