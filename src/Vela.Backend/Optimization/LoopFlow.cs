using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>Knows which values of a loop depend on others, to tell whether a branch gains from being written without a jump.</summary>
/// <remarks>
/// A jump that the processor guesses costs almost nothing, and what comes after it does not wait for the condition. Arithmetic
/// always costs the same, and what uses its result waits. So arithmetic loses when a later iteration needs that result to
/// compute the same condition, unless nobody can guess the condition. This only decides what is faster, never what is right:
/// an object with two names, for example, counts as two.
/// </remarks>
/// <param name="loop">The loop.</param>
/// <param name="isConversion">Whether a call only changes the type of a number.</param>
internal sealed class LoopFlow(StatementSyntax loop, Func<CallExpressionSyntax, bool> isConversion)
{
    // The most names that a search follows, so that the time grows with the size of the loop and not with its square.
    private const int MaximumSearch = 256;

    // How many times each part of the loop can be read, on average. A part is read again for each call around it.
    private const int MaximumReadings = 8;

    private Dataflow? _flow;

    private Dataflow Flow => _flow ??= FlowOf(loop);

    /// <summary>Whether the loop is too large to know it.</summary>
    internal bool IsUnknown => Flow.IsUnknown;

    /// <summary>Whether a condition only compares counters and what the loop does not change, so its result follows a pattern.</summary>
    internal bool IsSteady(ExpressionSyntax condition) => OperationTree.Walk(condition).All(node =>
        node is LiteralExpressionSyntax or BinaryExpressionSyntax or UnaryExpressionSyntax || IsUnchanged(node));

    /// <summary>Whether an expression names an object that is the same one in every iteration.</summary>
    internal bool IsFixed(ExpressionSyntax target) => OperationTree.Walk(target).All(IsUnchanged);

    /// <summary>Whether the loop only adds fixed numbers to a variable or subtracts them.</summary>
    internal bool MovesBySteps(NameExpressionSyntax variable) => !Flow.Sources.ContainsKey(variable.Identifier.Text);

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
            Follow(Flow.Deciders, name);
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

    /// <summary>Whether a part of an expression has the same value in every iteration, except the counters. A call can change any field.</summary>
    private bool IsUnchanged(SyntaxNode node) => node switch
    {
        ParenthesizedExpressionSyntax => true,
        NameExpressionSyntax name => !Flow.Sources.ContainsKey(name.Identifier.Text),
        MemberAccessExpressionSyntax member => !Flow.HasCalls && !Flow.Sources.ContainsKey(FieldName(member)),
        _ => false
    };

    private static HashSet<string> NamesOf(ExpressionSyntax expression)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in OperationTree.Walk(expression))
        {
            AddName(node, names);
        }

        return names;
    }

    private static void AddName(SyntaxNode node, HashSet<string> names)
    {
        if (node is NameExpressionSyntax name)
        {
            _ = names.Add(name.Identifier.Text);
        }
        else if (node is MemberAccessExpressionSyntax member)
        {
            _ = names.Add(FieldName(member));
        }
    }

    /// <summary>Returns the name of a field, which no variable can have.</summary>
    private static string FieldName(MemberAccessExpressionSyntax member) => "." + member.Member.Text;

    private Dataflow FlowOf(StatementSyntax loop)
    {
        var flow = new Dataflow();
        var remaining = (long)MaximumReadings * OperationTree.Walk(loop).Count();
        foreach (var node in OperationTree.Walk(loop))
        {
            switch (node)
            {
                case LetStatementSyntax variable:
                    Add(flow.Sources, variable.Identifier.Text, Read(variable.Initializer));
                    break;
                case VarStatementSyntax variable:
                    Add(flow.Sources, variable.Identifier.Text, Read(variable.Initializer));
                    break;
                case TupleDestructuringStatementSyntax parts:
                    AddAll(parts.Bindings, Read(parts.Initializer));
                    break;
                case RecordDestructuringStatementSyntax parts:
                    AddAll(parts.Fields, Read(parts.Initializer));
                    break;
                case ForStatementSyntax { Collection: not RangeExpressionSyntax } inner:
                    AddAll(inner.DestructuringBindings ?? [inner.Identifier], Read(inner.Collection));
                    break;
                case MatchStatementSyntax match:
                    var subject = Read(match.Expression);
                    foreach (var part in match.Cases)
                    {
                        AddAll((part.Pattern as VariantMatchPatternSyntax)?.Bindings ?? [], subject);
                    }

                    break;
                case IfStatementSyntax branch when DecidedBy(branch) is { Count: > 0 } decided:
                    var condition = Read(branch.Condition);
                    decided.ForEach(name => Add(flow.Deciders, name, condition));
                    break;
                case AssignmentExpressionSyntax assignment when !IsStep(assignment) && PlaceOf(assignment.Target) is { } place:
                    var value = Read(assignment.Value);
                    Add(flow.Sources, place, value);

                    // A method can read the field or the element later.
                    if (OwnerOf(assignment.Target) is { } owner && owner != place)
                    {
                        Add(flow.Received, owner, value);
                    }

                    break;
                case CallExpressionSyntax call when !isConversion(call):
                    flow.HasCalls = true;

                    // A method can keep its arguments in the object, and a function in the objects that it receives.
                    var owners = call.Arguments.Select(static argument => argument.Expression).Append(call.Callee).Select(OwnerOf).OfType<string>().ToList();
                    if (owners.Count > 0 && call.Arguments.Count > 0)
                    {
                        var arguments = Read([.. call.Arguments.Select(static argument => argument.Expression)]);
                        owners.ForEach(name => Add(flow.Received, name, arguments));
                    }

                    break;
            }

            if (remaining < 0)
            {
                return new Dataflow { IsUnknown = true };
            }
        }

        return flow;

        HashSet<string> Read(params ReadOnlySpan<ExpressionSyntax> expressions)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var expression in expressions)
            {
                foreach (var node in OperationTree.Walk(expression))
                {
                    AddName(node, names);
                    remaining--;
                }
            }

            return names;
        }

        void AddAll(IEnumerable<SyntaxToken> names, HashSet<string> values)
        {
            foreach (var name in names)
            {
                Add(flow.Sources, name.Text, values);
            }
        }

        static void Add(Dictionary<string, List<HashSet<string>>> places, string name, HashSet<string> values)
        {
            if (!places.TryGetValue(name, out var all))
            {
                places[name] = all = [];
            }

            all.Add(values);
        }
    }

    /// <summary>
    /// Returns the variables that a branch changes when it only assigns to variables. If it becomes arithmetic, they wait for its
    /// condition. After a jump they do not, because the processor guesses it.
    /// </summary>
    private static List<string> DecidedBy(IfStatementSyntax branch)
    {
        var names = new List<string>();
        foreach (var statement in branch.ThenBlock.Statements.Concat(branch.ElseClause?.Block.Statements ?? []))
        {
            if (statement is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } })
            {
                return [];
            }

            names.Add(target.Identifier.Text);
        }

        return names;
    }

    /// <summary>Returns the name of the variable, the field or the collection that an assignment changes.</summary>
    private static string? PlaceOf(ExpressionSyntax target) => target switch
    {
        ParenthesizedExpressionSyntax group => PlaceOf(group.Expression),
        NameExpressionSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax member => FieldName(member),
        IndexExpressionSyntax index => PlaceOf(index.Receiver),
        _ => null
    };

    /// <summary>Returns the variable through which an expression reaches a place, or null for any other expression.</summary>
    private static string? OwnerOf(ExpressionSyntax target) => target switch
    {
        ParenthesizedExpressionSyntax group => OwnerOf(group.Expression),
        NameExpressionSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax member => OwnerOf(member.Receiver),
        IndexExpressionSyntax index => OwnerOf(index.Receiver),
        _ => null
    };

    /// <summary>Whether an assignment moves a counter, as <c>i += 1</c> and <c>i = i + 1</c> do.</summary>
    private static bool IsStep(AssignmentExpressionSyntax assignment) => assignment.Target is NameExpressionSyntax target
        && (assignment.IsCompound
            ? assignment.BinaryOperatorKind is TokenKind.Plus or TokenKind.Minus && SyntaxShape.Unwrap(assignment.Value) is LiteralExpressionSyntax
            : assignment.Value is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus, Left: NameExpressionSyntax left, Right: LiteralExpressionSyntax }
                && left.Identifier.Text == target.Identifier.Text);

    /// <summary>What a loop gives to each name.</summary>
    private sealed class Dataflow
    {
        /// <summary>The names in the values of each variable, field and collection. A counter is not here.</summary>
        public Dictionary<string, List<HashSet<string>>> Sources { get; } = new(StringComparer.Ordinal);

        /// <summary>The names in the values that a variable with an object receives through its fields, its methods and other functions.</summary>
        public Dictionary<string, List<HashSet<string>>> Received { get; } = new(StringComparer.Ordinal);

        /// <summary>The names in the conditions that decide the value of each variable.</summary>
        public Dictionary<string, List<HashSet<string>>> Deciders { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether the loop is too large, so the rest is empty.</summary>
        public bool IsUnknown { get; init; }

        /// <summary>Whether the loop calls a function, which can change the fields of any object.</summary>
        public bool HasCalls { get; set; }
    }
}
