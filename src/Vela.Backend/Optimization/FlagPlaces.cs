using System.Runtime.InteropServices;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>
/// Decides whether an array of flags is faster with one byte for each flag than with one bit. It is when a loop uses flags
/// that are near each other, because a bit takes more operations and the flags are already in the cache:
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
    // Enough for the code that people write. They keep the time to compile a long generated function small.
    private const int MaximumSteps = 256;
    private const int MaximumTerms = 32;
    private const int MaximumPlaces = 32;

    private readonly string _array;
    private readonly List<Loop> _loops = [];
    private readonly Dictionary<string, (ExpressionSyntax Value, int Depth)> _lets = new(StringComparer.Ordinal);
    private int _steps;
    private bool _areNear;
    private bool _areMarked;

    private FlagPlaces(string array) => _array = array;

    /// <summary>A loop around the statement that is being visited.</summary>
    private sealed class Loop
    {
        /// <summary>Gets the names that can have another value in each iteration.</summary>
        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the names that go through the numbers in order.</summary>
        public HashSet<string> Counters { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the places of the array that the loop uses outside its inner loops.</summary>
        public List<List<Term>> Places { get; } = [];
    }

    /// <summary>A value in a product.</summary>
    /// <param name="Depth">The number of loops around the innermost one that changes the value, with that one, or 0 if none does.</param>
    /// <param name="IsAnywhere">Whether the value seems to have nothing to do with the one of the iteration before.</param>
    private readonly record struct Factor(ExpressionSyntax Value, int Depth, bool IsAnywhere)
    {
        public bool IsSame(Factor other) => Depth == other.Depth && (ReferenceEquals(Value, other.Value) || KeptElements.IsSame(Value, other.Value));
    }

    /// <summary>A part of an index: a number multiplied by some values.</summary>
    private readonly record struct Term(long Count, Factor[] Factors)
    {
        public int Depth => Factors.Length == 0 ? 0 : Factors.Max(static factor => factor.Depth);

        public bool IsAnywhere => Array.Exists(Factors, static factor => factor.IsAnywhere);

        public Term Negated => this with { Count = unchecked(-Count) };

        public bool HasSameFactors(Term other) => Factors.Length == other.Factors.Length && HasAll(other.Factors);

        public bool HasAll(Factor[] factors)
        {
            var left = Factors.ToList();
            foreach (var factor in factors)
            {
                var found = left.FindIndex(factor.IsSame);
                if (found < 0)
                {
                    return false;
                }

                left.RemoveAt(found);
            }

            return true;
        }
    }

    /// <summary>Returns whether bytes are better for an array of flags that the program only uses by index.</summary>
    /// <param name="array">The name of the array.</param>
    /// <param name="following">The statements after its declaration, which is not inside a loop.</param>
    internal static bool AreBetterInBytes(string array, ReadOnlySpan<HirStatement> following)
    {
        var places = new FlagPlaces(array);
        foreach (var statement in following)
        {
            places.Visit(statement.Source);
        }

        return places._areNear && !places._areMarked;
    }

    private void Visit(SyntaxNode node)
    {
        switch (node)
        {
            case ExpressionSyntax expression:
                Use(expression);
                break;
            case LetStatementSyntax let:
                Use(let.Initializer);
                _lets[let.Identifier.Text] = (let.Initializer, _loops.Count);
                break;
            case ForStatementSyntax or WhileStatementSyntax when !OperationTree.Walk(node).Any(child => child is NameExpressionSyntax name && name.Identifier.Text == _array):
                // Most loops of a long function use other arrays.
                break;
            case ForStatementSyntax loop:
                Use(loop.Collection);
                Enter(loop);
                Visit(loop.Body);
                if (loop is { Collection: RangeExpressionSyntax range, Body.Statements: [var only] })
                {
                    Mark(only, loop.Identifier.Text, range.Step);
                }

                Leave();
                break;
            case WhileStatementSyntax loop:
                Enter(loop);
                Use(loop.Condition);
                Visit(loop.Body);
                if (loop.Body.Statements is [var first, ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax counter } advance }]
                    && CSharpEmitter.AddedValue(advance) is var (_, step))
                {
                    Mark(first, counter.Identifier.Text, step);
                }

                Leave();
                break;
            default:
                foreach (var name in Declared(node))
                {
                    _lets.Remove(name);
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

    private void Enter(StatementSyntax statement)
    {
        var loop = new Loop();
        foreach (var node in OperationTree.Walk(statement))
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

            if (node is AssignmentExpressionSyntax { IsCompound: true, BinaryOperatorKind: TokenKind.Plus or TokenKind.Minus, Target: NameExpressionSyntax })
            {
                loop.Counters.Add(changed!);
            }
        }

        foreach (var name in Declared(statement))
        {
            _lets.Remove(name);
        }

        if (statement is ForStatementSyntax { Collection: RangeExpressionSyntax } counting)
        {
            loop.Counters.Add(counting.Identifier.Text);
        }

        _loops.Add(loop);
    }

    private void Leave()
    {
        var places = _loops[^1].Places;
        _areNear = _areNear || MoveTogether(places) || places.Exists(IsAroundAnother);
        _loops.RemoveAt(_loops.Count - 1);
    }

    /// <summary>
    /// Finds out whether a loop marks flags at a distance that is not a number in the program. The loop has to be inside
    /// another one, because the time to draw one line of a grid is small.
    /// </summary>
    /// <param name="write">The only statement of the loop, apart from the one that changes the counter.</param>
    private void Mark(StatementSyntax write, string counter, ExpressionSyntax? step)
    {
        if (_loops.Count < 2
            || write is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: IndexExpressionSyntax { Receiver: NameExpressionSyntax array }, Value: NameExpressionSyntax or LiteralExpressionSyntax } }
            || array.Identifier.Text != _array)
        {
            return;
        }

        _steps = MaximumSteps;
        _areMarked = _areMarked
            || (step is not null && Expand(step, _loops.Count) is not [{ Factors.Length: 0 }])
            || _loops[^1].Places is not [var place]
            || place.Exists(term => term.Factors.Length > 1 && Array.Exists(term.Factors, factor => factor.Value is NameExpressionSyntax name && name.Identifier.Text == counter));

        // Both representations write these flags with one call.
        _loops[^1].Places.Clear();
    }

    /// <summary>Whether the distance between two places stays the same in the innermost loop that moves them.</summary>
    private static bool MoveTogether(List<List<Term>> places)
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
                var distance = Merged([.. place, .. places[j].Select(static term => term.Negated)]);
                if (distance.Count > 0 && DepthOf(distance) < depth)
                {
                    return true;
                }
            }
        }

        return false;

        static int DepthOf(List<Term> sum) => sum.Count == 0 ? 0 : sum.Max(static term => term.Depth);
    }

    /// <summary>
    /// Whether the innermost loop moves a place around another one, which only the loops outside it move, as x does in
    /// <c>y * width + x</c>. What moves by whole rows, as dy in <c>(y + dy) * width</c>, needs a row to start from.
    /// </summary>
    private bool IsAroundAnother(List<Term> place)
    {
        var depth = _loops.Count;
        var moving = place.FindAll(term => term.Depth == depth);
        var center = place.FindAll(term => term.Depth > 0 && term.Depth < depth && !term.IsAnywhere);
        return moving.Count > 0 && center.Count > 0 && moving.TrueForAll(term =>
        {
            var still = Array.FindAll(term.Factors, factor => factor.Depth < depth);
            return !term.IsAnywhere && still.Length == term.Factors.Length - 1
                && ((still.Length == 0 && term.Count is 1 or -1) || center.Exists(row => (row.Count == term.Count || row.Count == term.Negated.Count) && row.HasAll(still)));
        });
    }

    /// <summary>Adds the places of the array that an expression uses to the ones of the innermost loop.</summary>
    private void Use(ExpressionSyntax expression)
    {
        if (_loops is not [.., { Places: var places }])
        {
            return;
        }

        foreach (var node in OperationTree.Walk(expression))
        {
            if (places.Count == MaximumPlaces)
            {
                return;
            }

            if (node is IndexExpressionSyntax { Receiver: NameExpressionSyntax receiver } index && receiver.Identifier.Text == _array)
            {
                _steps = MaximumSteps;
                if (Expand(index.Index, _loops.Count) is { } place && !places.Exists(known => IsSame(known, place)))
                {
                    places.Add(place);
                }
            }
        }

        static bool IsSame(List<Term> one, List<Term> other) => one.Count == other.Count
            && one.TrueForAll(term => other.Exists(same => same.Count == term.Count && same.HasSameFactors(term)));
    }

    /// <summary>Writes an index as a sum of products of the values that it depends on, or returns null when it is too long.</summary>
    /// <param name="depth">The number of loops around the place where the program computes the expression.</param>
    private List<Term>? Expand(ExpressionSyntax expression, int depth)
    {
        if (--_steps < 0)
        {
            return null;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax group:
                return Expand(group.Expression, depth);
            case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long number } }:
                return number == 0 ? [] : [new Term(number, [])];
            case NameExpressionSyntax name when _lets.TryGetValue(name.Identifier.Text, out var let):
                return Expand(let.Value, Math.Min(depth, let.Depth));
            case CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Int" or "Long" }, Arguments: [var converted] }:
                return Expand(converted.Expression, depth);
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

        List<Term> Whole(bool isAnywhere) => [new Term(1, [new Factor(expression, ChangedIn(expression, depth), isAnywhere)])];

        bool IsCounted(Term term) => Array.Exists(term.Factors, factor => factor.Depth > 0 && factor.Value is NameExpressionSyntax name
            && _loops[factor.Depth - 1].Counters.Contains(name.Identifier.Text));
    }

    private static List<Term>? Combined(List<Term> left, TokenKind operation, List<Term> right)
    {
        if (operation == TokenKind.Star)
        {
            return left.Count * right.Count > MaximumTerms ? null : Merged([.. from one in left
                                                                             from other in right
                                                                             select new Term(unchecked(one.Count * other.Count), [.. one.Factors, .. other.Factors])]);
        }

        return Merged([.. left, .. operation == TokenKind.Plus ? right : right.ConvertAll(static term => term.Negated)]);
    }

    /// <summary>Adds the numbers of the terms with the same values.</summary>
    private static List<Term> Merged(List<Term> terms)
    {
        var merged = new List<Term>(terms.Count);
        foreach (var term in terms)
        {
            var known = merged.FindIndex(term.HasSameFactors);
            if (known < 0)
            {
                merged.Add(term);
            }
            else
            {
                ref var sum = ref CollectionsMarshal.AsSpan(merged)[known];
                sum = sum with { Count = unchecked(sum.Count + term.Count) };
            }
        }

        merged.RemoveAll(static term => term.Count == 0);
        return merged;
    }

    /// <summary>Returns the number of loops around the innermost one that changes an expression, with that one, or 0 if none does.</summary>
    private int ChangedIn(ExpressionSyntax expression, int depth)
    {
        var nodes = OperationTree.Walk(expression).ToList();
        if (nodes.Exists(static node => node is CallExpressionSyntax))
        {
            return depth;
        }

        var names = nodes.OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text).ToList();
        while (depth > 0 && !_loops[depth - 1].Changed.Overlaps(names))
        {
            depth--;
        }

        return depth;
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
