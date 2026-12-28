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
internal sealed class LoopFlow(StatementSyntax loop)
{
    // The most names that a search follows, so that the time grows with the size of the loop and not with its square.
    private const int MaximumSearch = 256;

    // The names that give their values to each variable, field and collection of the loop. A counter is not here.
    private Dictionary<string, HashSet<string>>? _sources;

    private readonly HashSet<string> _counters = new(StringComparer.Ordinal);

    private Dictionary<string, HashSet<string>> Sources => _sources ??= SourcesOf(loop);

    /// <summary>Whether a branch that adds or chooses a number gains without its jump.</summary>
    /// <param name="condition">What the jump would test.</param>
    /// <param name="changed">The variables that the branch changes.</param>
    internal bool GainsWithoutJump(ExpressionSyntax condition, HashSet<string> changed) =>
        !IsSteady(condition) && (!DependsOn(condition, changed) || ParityOf(condition) is not null || ComparesNeighbours(condition));

    /// <summary>Whether a condition only compares counters and what the loop does not change, so its result follows a pattern.</summary>
    internal bool IsSteady(ExpressionSyntax condition) => OperationTree.Walk(condition).All(node => node switch
    {
        LiteralExpressionSyntax or ParenthesizedExpressionSyntax or BinaryExpressionSyntax or UnaryExpressionSyntax => true,
        NameExpressionSyntax name => !Sources.ContainsKey(name.Identifier.Text),
        _ => false
    });

    /// <summary>Whether an expression names an object that is the same one in every iteration.</summary>
    internal bool IsFixed(ExpressionSyntax target) => OperationTree.Walk(target).All(node => node switch
    {
        LiteralExpressionSyntax or ParenthesizedExpressionSyntax or IndexExpressionSyntax => true,
        NameExpressionSyntax name => IsUnchanged(name.Identifier.Text),
        MemberAccessExpressionSyntax member => IsUnchanged(member.Member.Text),
        _ => false
    });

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
    /// Whether a condition compares two elements at a fixed distance, as <c>items[child + 1] &gt; items[child]</c> does. That is
    /// how a program chooses between two neighbours, and both are in memory at the same time.
    /// </summary>
    private static bool ComparesNeighbours(ExpressionSyntax condition) =>
        Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual } comparison
        && Unwrap(comparison.Left) is IndexExpressionSyntax left && Unwrap(comparison.Right) is IndexExpressionSyntax right
        && KeptElements.IsSame(left.Receiver, right.Receiver) && KeptElements.IsSame(BaseOf(left.Index), BaseOf(right.Index));

    /// <summary>Returns an index without the literal that it adds or subtracts.</summary>
    private static ExpressionSyntax BaseOf(ExpressionSyntax index) =>
        Unwrap(index) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } sum && Unwrap(sum.Right) is LiteralExpressionSyntax ? sum.Left : index;

    private bool IsUnchanged(string name) => !Sources.ContainsKey(name) && !_counters.Contains(name);

    /// <summary>
    /// Whether a condition uses one of some variables, or a value that depends on them in this iteration or in an earlier one.
    /// It also returns true when the search is too long.
    /// </summary>
    private bool DependsOn(ExpressionSyntax condition, HashSet<string> variables)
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

            if (!Sources.TryGetValue(name, out var sources))
            {
                continue;
            }

            remaining -= sources.Count;
            if (remaining < 0)
            {
                return true;
            }

            foreach (var source in sources)
            {
                if (seen.Add(source))
                {
                    pending.Push(source);
                }
            }
        }

        return false;
    }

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

    private Dictionary<string, HashSet<string>> SourcesOf(StatementSyntax loop)
    {
        var sources = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var node in OperationTree.Walk(loop))
        {
            switch (node)
            {
                case LetStatementSyntax variable:
                    Add(variable.Identifier, variable.Initializer);
                    break;
                case VarStatementSyntax variable:
                    Add(variable.Identifier, variable.Initializer);
                    break;
                case TupleDestructuringStatementSyntax parts:
                    AddAll(parts.Bindings, parts.Initializer);
                    break;
                case RecordDestructuringStatementSyntax parts:
                    AddAll(parts.Fields, parts.Initializer);
                    break;
                case ForStatementSyntax { Collection: RangeExpressionSyntax } inner:
                    _ = _counters.Add(inner.Identifier.Text);
                    break;
                case ForStatementSyntax inner:
                    AddAll(inner.DestructuringBindings ?? [inner.Identifier], inner.Collection);
                    break;
                case AssignmentExpressionSyntax assignment when PlaceOf(assignment.Target) is { } place:
                    if (IsStep(assignment))
                    {
                        _ = _counters.Add(place.Text);
                    }
                    else
                    {
                        Add(place, assignment.Value);
                    }

                    break;
            }
        }

        return sources;

        void AddAll(IEnumerable<SyntaxToken> names, ExpressionSyntax value)
        {
            foreach (var name in names)
            {
                Add(name, value);
            }
        }

        void Add(SyntaxToken name, ExpressionSyntax value)
        {
            if (!sources.TryGetValue(name.Text, out var names))
            {
                sources[name.Text] = names = new(StringComparer.Ordinal);
            }

            AddNames(value, names);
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

    /// <summary>Whether an assignment moves a counter, as <c>i += 1</c> and <c>i = i + 1</c> do.</summary>
    private static bool IsStep(AssignmentExpressionSyntax assignment) => assignment.Target is NameExpressionSyntax target
        && (assignment.IsCompound
            ? assignment.BinaryOperatorKind is TokenKind.Plus or TokenKind.Minus && Unwrap(assignment.Value) is LiteralExpressionSyntax
            : assignment.Value is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus, Left: NameExpressionSyntax left, Right: LiteralExpressionSyntax }
                && left.Identifier.Text == target.Identifier.Text);
}
