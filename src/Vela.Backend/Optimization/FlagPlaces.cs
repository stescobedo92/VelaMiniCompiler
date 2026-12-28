using System.Globalization;
using System.Text;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>
/// Decides whether an array of flags is faster with one byte for each flag than with one bit. It is when a loop uses several
/// flags that are near each other, because a bit takes more operations and the flags are already in the cache:
/// <code>
/// if !wall[at - width] &amp;&amp; !wall[at + 1] { … }                             // two places that move together
/// for side in 0..4 { if !seen[(y + dy[side]) * width + x + dx[side]] { … } }   // places around another one
/// </code>
/// Bits are faster when a loop marks flags at regular distances, because one operation changes many of them, and when the
/// places are anywhere in a large array, because the cache holds eight times more flags.
/// </summary>
/// <remarks>
/// The answer only changes the speed and the memory of the program. So the values of the variables are followed without
/// proving that they are still the same.
/// </remarks>
internal sealed class FlagPlaces
{
    // Each limit is far from the code that people write. An array that reaches the one of the work stays in bits.
    private const int MaximumWork = 100_000;
    private const int MaximumSteps = 256;
    private const int MaximumTerms = 32;
    private const int MaximumFactors = 8;
    private const int MaximumPlaces = 32;

    // A loop with a few iterations looks at the neighbours of a place, and a longer one goes through a row.
    private const int MaximumNeighbours = 16;

    private readonly string _array;
    private readonly Func<CallExpressionSyntax, (FunctionDeclarationSyntax Function, ExpressionSyntax Result)?> _shortFunction;
    private readonly List<Loop> _loops = [];
    private readonly Dictionary<string, (ExpressionSyntax Value, int Depth, bool CanChange)> _values = new(StringComparer.Ordinal);
    private Dictionary<string, List<Term>>? _parameters;
    private int _work = MaximumWork;
    private int _steps;
    private bool _areNear;
    private bool _areMarked;

    private FlagPlaces(string array, Func<CallExpressionSyntax, (FunctionDeclarationSyntax Function, ExpressionSyntax Result)?> shortFunction) =>
        (_array, _shortFunction) = (array, shortFunction);

    /// <summary>A loop around the statement that is being visited.</summary>
    private sealed class Loop
    {
        /// <summary>Gets the names that can have another value in each iteration.</summary>
        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the variables that go through the numbers in order, with what each iteration adds, or null for one.</summary>
        public Dictionary<string, ExpressionSyntax?> Counters { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the places of the array that the loop uses outside its inner loops.</summary>
        public List<List<Term>> Places { get; } = [];

        /// <summary>Gets or sets whether the loop writes in one of those places.</summary>
        public bool IsWriting { get; set; }

        /// <summary>Gets or sets whether the loop always has a few iterations.</summary>
        public bool IsShort { get; set; }
    }

    /// <summary>A value in a product.</summary>
    /// <param name="Name">A text that is the same for the same expression: the name of a variable, if it is one.</param>
    /// <param name="Depth">The number of loops around the innermost one that changes the value, with that one, or 0 if none does.</param>
    /// <param name="IsAnywhere">Whether the value seems to have nothing to do with the one of the iteration before.</param>
    private readonly record struct Factor(string Name, int Depth, bool IsAnywhere);

    /// <summary>A part of an index: a number multiplied by some values, which are in order.</summary>
    private readonly record struct Term(long Count, Factor[] Factors)
    {
        public int Depth => Factors.Length == 0 ? 0 : Factors.Max(static factor => factor.Depth);

        public bool IsAnywhere => Array.Exists(Factors, static factor => factor.IsAnywhere);

        public Term Negated => this with { Count = unchecked(-Count) };

        public bool HasSameFactors(Term other) => Factors.AsSpan().SequenceEqual(other.Factors);
    }

    /// <summary>Returns whether bytes are better for an array of flags that the program only uses by index.</summary>
    /// <param name="array">The name of the array.</param>
    /// <param name="following">The statements after its declaration, which is not inside a loop.</param>
    /// <param name="shortFunction">Returns the function that a call names and its only expression, or null for a longer one.</param>
    internal static bool AreBetterInBytes(string array, ReadOnlySpan<HirStatement> following,
        Func<CallExpressionSyntax, (FunctionDeclarationSyntax Function, ExpressionSyntax Result)?> shortFunction)
    {
        var places = new FlagPlaces(array, shortFunction);
        foreach (var statement in following)
        {
            places.Visit(statement.Source);
        }

        return places is { _areNear: true, _areMarked: false, _work: > 0 };
    }

    private void Visit(SyntaxNode node)
    {
        switch (node)
        {
            case var _ when _work <= 0:
                break;
            case ExpressionSyntax expression:
                Use(expression);
                break;
            case LetStatementSyntax let:
                Use(let.Initializer);
                _values[let.Identifier.Text] = (let.Initializer, _loops.Count, false);
                break;
            case VarStatementSyntax variable:
                Use(variable.Initializer);
                _values[variable.Identifier.Text] = (variable.Initializer, _loops.Count, true);
                break;
            case ForStatementSyntax or WhileStatementSyntax when !Nodes(node).Any(child => child is NameExpressionSyntax name && name.Identifier.Text == _array):
                // Most loops of a long function use other arrays.
                break;
            case ForStatementSyntax loop:
                Use(loop.Collection);
                Enter(loop);
                Visit(loop.Body);
                Leave();
                break;
            case WhileStatementSyntax loop:
                Enter(loop);
                Use(loop.Condition);
                Visit(loop.Body);
                Leave();
                break;
            default:
                foreach (var name in Declared(node))
                {
                    _values.Remove(name);
                }

                foreach (var child in OperationTree.Children(node))
                {
                    if (child is not null)
                    {
                        Visit(child);
                    }
                }

                break;
        }
    }

    /// <summary>Goes through an expression or a statement until there has been too much work.</summary>
    private IEnumerable<SyntaxNode> Nodes(SyntaxNode root) => OperationTree.Walk(root).TakeWhile(_ => --_work > 0);

    private void Enter(StatementSyntax statement)
    {
        var loop = new Loop();
        foreach (var node in Nodes(statement))
        {
            loop.Changed.UnionWith(Declared(node));
            var changed = node switch
            {
                AssignmentExpressionSyntax assignment => RootOf(assignment.Target),
                CallExpressionSyntax { Callee: MemberAccessExpressionSyntax method } => RootOf(method.Receiver),
                _ => null
            };
            if (changed is not null)
            {
                loop.Changed.Add(changed);
            }

            if (node is AssignmentExpressionSyntax { Target: NameExpressionSyntax counter } advance && CSharpEmitter.AddedValue(advance) is var (_, step))
            {
                loop.Counters[counter.Identifier.Text] = step;
            }
        }

        if (statement is ForStatementSyntax { Collection: RangeExpressionSyntax range } counting)
        {
            _steps = MaximumSteps;
            loop.Counters[counting.Identifier.Text] = range.Step;
            loop.IsShort = Expand(range.Start, _loops.Count) is { } start && Expand(range.End, _loops.Count) is { } end
                && Combined(end, TokenKind.Minus, start) is [] or [{ Factors.Length: 0, Count: <= MaximumNeighbours }];
        }

        foreach (var name in Declared(statement))
        {
            _values.Remove(name);
        }

        _loops.Add(loop);
    }

    private void Leave()
    {
        var loop = _loops[^1];
        _areMarked = _areMarked || (loop is { IsWriting: true, Places: [var place] } && IsSieve(loop, place));
        _areNear = _areNear || MoveTogether(loop.Places) || loop.Places.Exists(IsAroundAnother);
        _loops.RemoveAt(_loops.Count - 1);
    }

    /// <summary>
    /// Whether a loop moves a place by a distance that a loop outside it changes, as the multiples of each number do. The
    /// distance between two rows of a grid never changes.
    /// </summary>
    private bool IsSieve(Loop loop, List<Term> place)
    {
        var depth = _loops.Count;
        return place.Exists(term => term.Depth == depth && (IsOutside(term) || Array.Exists(term.Factors, HasStepOutside)));

        bool IsOutside(Term term) => Array.Exists(term.Factors, factor => factor.Depth > 0 && factor.Depth < depth);

        bool HasStepOutside(Factor factor)
        {
            _steps = MaximumSteps;
            return loop.Counters.TryGetValue(factor.Name, out var step) && step is not null
                && Expand(step, depth) is { } added && added.Exists(IsOutside) && added.TrueForAll(term => term.Depth < depth);
        }
    }

    /// <summary>Whether the distance between two places stays the same in the innermost loop that moves them.</summary>
    private bool MoveTogether(List<List<Term>> places)
    {
        for (var i = 0; i < places.Count; i++)
        {
            var place = places[i];
            var depth = DepthOf(place);
            if (!place.Exists(term => term.Depth == depth && depth > 0 && !term.IsAnywhere))
            {
                continue;
            }

            for (var j = i + 1; j < places.Count; j++)
            {
                if (Combined(place, TokenKind.Minus, places[j]) is { Count: > 0 } distance && DepthOf(distance) < depth)
                {
                    return true;
                }
            }
        }

        return false;

        static int DepthOf(List<Term> sum) => sum.Count == 0 ? 0 : sum.Max(static term => term.Depth);
    }

    /// <summary>
    /// Whether the innermost loop looks at a few places around another one, which only the loops outside it move, as dx does in
    /// <c>y * width + x + dx</c>. What moves by whole rows, as dy in <c>(y + dy) * width</c>, needs a row to start from.
    /// </summary>
    private bool IsAroundAnother(List<Term> place)
    {
        var depth = _loops.Count;
        var loop = _loops[^1];
        var moving = place.FindAll(term => term.Depth == depth);
        var center = place.FindAll(term => term.Depth > 0 && term.Depth < depth && !term.IsAnywhere);
        return moving.Count > 0 && center.Count > 0 && moving.TrueForAll(term =>
        {
            var still = Array.FindAll(term.Factors, factor => factor.Depth < depth);
            return !term.IsAnywhere && still.Length == term.Factors.Length - 1
                && (loop.IsShort || !Array.Exists(term.Factors, factor => loop.Counters.ContainsKey(factor.Name)))
                && ((still.Length == 0 && term.Count is 1 or -1) || center.Exists(row => (row.Count == term.Count || row.Count == term.Negated.Count) && HasAll(row, still)));
        });

        static bool HasAll(Term row, Factor[] factors) => Array.TrueForAll(factors, factor =>
            row.Factors.Count(each => each == factor) >= factors.Count(each => each == factor));
    }

    /// <summary>Adds the places of the array that an expression uses to the ones of the innermost loop.</summary>
    private void Use(ExpressionSyntax expression)
    {
        if (_loops is not [.., var loop])
        {
            return;
        }

        foreach (var node in Nodes(expression))
        {
            loop.IsWriting |= node is AssignmentExpressionSyntax { Target: IndexExpressionSyntax { Receiver: NameExpressionSyntax written } } && written.Identifier.Text == _array;
            if (loop.Places.Count < MaximumPlaces && node is IndexExpressionSyntax { Receiver: NameExpressionSyntax receiver } index && receiver.Identifier.Text == _array)
            {
                _steps = MaximumSteps;
                if (Expand(index.Index, _loops.Count) is { } place && !loop.Places.Exists(known => Combined(known, TokenKind.Minus, place) is []))
                {
                    loop.Places.Add(place);
                }
            }
        }
    }

    /// <summary>Writes an index as a sum of products of the values that it depends on, or returns null when it is too long.</summary>
    /// <param name="depth">The number of loops around the place where the program computes the expression.</param>
    private List<Term>? Expand(ExpressionSyntax expression, int depth)
    {
        if (--_steps < 0 || --_work < 0)
        {
            return null;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return Expand(group.Expression, depth);
            case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long number } }:
                return number == 0 ? [] : [new Term(number, [])];
            case NameExpressionSyntax name when _parameters is not null:
                return _parameters.TryGetValue(name.Identifier.Text, out var argument) ? argument : Whole(isAnywhere: false);
            case NameExpressionSyntax name when _values.TryGetValue(name.Identifier.Text, out var known) && (!known.CanChange || _loops.Exists(loop => loop.Counters.ContainsKey(name.Identifier.Text))):
                // A variable that += changes is its first value and what has been added to it.
                return Expand(known.Value, Math.Min(depth, known.Depth)) is not { } value ? null
                    : !known.CanChange ? value
                    : Whole(isAnywhere: false) is { } added ? Combined(value, TokenKind.Plus, added) : null;
            case CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Int" or "Long" }, Arguments: [var converted] }:
                return Expand(converted.Expression, depth);
            case CallExpressionSyntax call when _shortFunction(call) is var (function, result):
                return ExpandCall(call, function, result, depth) ?? Whole(isAnywhere: true);
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negative:
                return Expand(negative.Operand, depth)?.ConvertAll(static term => term.Negated);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } operation:
                return Expand(operation.Left, depth) is { } left && Expand(operation.Right, depth) is { } right ? Combined(left, operation.OperatorToken.Kind, right) : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Percent } remainder:
                // A counter goes back to the start only from time to time, as in a row where the two ends are neighbours.
                return Expand(remainder.Left, depth) is not { } dividend ? null : dividend.Exists(IsCounted) ? dividend : Whole(isAnywhere: true);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Slash } quotient:
                return Expand(quotient.Left, depth) is not { } divided ? null : Whole(divided.Exists(static term => term.IsAnywhere));
            default:
                return Whole(expression is CallExpressionSyntax { Arguments.Count: > 0 });
        }

        List<Term>? Whole(bool isAnywhere) => FactorOf(expression, depth, isAnywhere) is { } factor ? [new Term(1, [factor])] : null;

        bool IsCounted(Term term) => Array.Exists(term.Factors, factor => factor.Depth > 0 && _loops[factor.Depth - 1].Counters.ContainsKey(factor.Name));
    }

    /// <summary>Writes the result of a short function with its arguments, or returns null when it needs more than sums and products.</summary>
    private List<Term>? ExpandCall(CallExpressionSyntax call, FunctionDeclarationSyntax function, ExpressionSyntax result, int depth)
    {
        var arguments = new Dictionary<string, List<Term>>(StringComparer.Ordinal);
        foreach (var (index, parameter) in function.Parameters.Index())
        {
            if (Expand(call.Arguments[index].Expression, depth) is not { } argument)
            {
                return null;
            }

            arguments[parameter.Identifier.Text] = argument;
        }

        var outer = _parameters;
        _parameters = arguments;
        var expanded = Expand(result, depth);
        _parameters = outer;
        return expanded;
    }

    private List<Term>? Combined(List<Term> left, TokenKind operation, List<Term> right)
    {
        _work -= operation == TokenKind.Star ? left.Count * right.Count : left.Count + right.Count;
        IEnumerable<Term> terms = operation switch
        {
            _ when _work < 0 => [],
            TokenKind.Star => from one in left
                              from other in right
                              select new Term(unchecked(one.Count * other.Count), [.. one.Factors.Concat(other.Factors).OrderBy(static factor => factor.Name, StringComparer.Ordinal)]),
            TokenKind.Minus => left.Concat(right.Select(static term => term.Negated)),
            _ => left.Concat(right)
        };

        var sum = new List<Term>();
        foreach (var term in terms)
        {
            var known = sum.FindIndex(term.HasSameFactors);
            if (known >= 0)
            {
                sum[known] = term with { Count = unchecked(sum[known].Count + term.Count) };
            }
            else if (sum.Count < MaximumTerms && term.Factors.Length <= MaximumFactors)
            {
                sum.Add(term);
            }
            else
            {
                return null;
            }
        }

        sum.RemoveAll(static term => term.Count == 0);
        return _work < 0 ? null : sum;
    }

    /// <summary>
    /// Returns the value of an expression that is not a sum or a product. In a short function it can only be a constant,
    /// because the text of an expression with a parameter would be the same for all its arguments: then this returns null.
    /// </summary>
    private Factor? FactorOf(ExpressionSyntax expression, int depth, bool isAnywhere)
    {
        var text = new StringBuilder();
        var names = new List<string>();
        var hasCall = false;
        foreach (var node in Nodes(expression))
        {
            switch (node)
            {
                case ParenthesizedExpressionSyntax:
                    continue;
                case NameExpressionSyntax name:
                    names.Add(name.Identifier.Text);
                    text.Append(name.Identifier.Text);
                    break;
                case LiteralExpressionSyntax literal:
                    text.Append(literal.LiteralToken.Text);
                    break;
                case MemberAccessExpressionSyntax member:
                    text.Append('.').Append(member.Member.Text);
                    break;
                case IndexExpressionSyntax:
                    text.Append("[]");
                    break;
                case BinaryExpressionSyntax operation:
                    text.Append(operation.OperatorToken.Text);
                    break;
                default:
                    // Two calls can have different results, and the other expressions are too rare to compare them.
                    hasCall |= node is CallExpressionSyntax;
                    text.Append('@').Append(node.Span.Start.ToString(CultureInfo.InvariantCulture));
                    break;
            }

            text.Append(' ');
        }

        _work -= text.Length / 8;
        if (_work < 0 || (_parameters is { } parameters && names.Exists(parameters.ContainsKey)))
        {
            return null;
        }

        while (!hasCall && depth > 0 && !_loops[depth - 1].Changed.Overlaps(names))
        {
            depth--;
        }

        return new Factor(text.ToString(0, text.Length - 1), depth, isAnywhere);
    }

    private static IEnumerable<string> Declared(SyntaxNode node) => node switch
    {
        LetStatementSyntax let => [let.Identifier.Text],
        VarStatementSyntax variable => [variable.Identifier.Text],
        ForStatementSyntax loop => (loop.DestructuringBindings ?? [loop.Identifier]).Select(static name => name.Text),
        TupleDestructuringStatementSyntax tuple => tuple.Bindings.Select(static name => name.Text),
        RecordDestructuringStatementSyntax record => record.Fields.Select(static name => name.Text),
        VariantMatchPatternSyntax pattern => pattern.Bindings.Select(static name => name.Text),
        _ => []
    };

    /// <summary>Returns the variable that holds what an expression names, as <c>grid</c> in <c>grid.rows[y]</c>.</summary>
    private static string? RootOf(ExpressionSyntax target) => target switch
    {
        NameExpressionSyntax name => name.Identifier.Text,
        IndexExpressionSyntax index => RootOf(index.Receiver),
        MemberAccessExpressionSyntax member => RootOf(member.Receiver),
        ParenthesizedExpressionSyntax group => RootOf(group.Expression),
        _ => null
    };
}
