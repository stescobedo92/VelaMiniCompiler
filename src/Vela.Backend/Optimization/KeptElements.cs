using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>An element of an array whose index is the loop variable plus a number.</summary>
/// <param name="Array">The name of the array.</param>
/// <param name="Offset">What the index adds to the loop variable.</param>
internal readonly record struct KeptElement(string Array, int Offset);

/// <summary>An element with an index that no iteration changes, in an array that the loop does not write.</summary>
internal sealed record FixedElement(string Array, ExpressionSyntax Index);

/// <summary>
/// Finds the elements that an iteration reads and the next one reads again under another index, as <c>row[j]</c> and
/// <c>row[j - 1]</c>. Generated code keeps them in variables, which the processor has in registers.
/// </summary>
/// <remarks>
/// The arrays have to be different objects, which only the program knows when it runs. An element is still written to its
/// array, so a loop that ends early leaves nothing to do.
/// </remarks>
internal sealed class KeptElements
{
    private const int MaximumDistance = 4;
    internal const int MaximumOffset = 64;

    private readonly string _variable;
    private readonly Func<string, bool> _isArray;
    private readonly Func<ExpressionSyntax, bool> _isPlain;
    private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
    private readonly HashSet<string> _assigned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);
    private readonly HashSet<string> _kept = new(StringComparer.Ordinal);
    private readonly Dictionary<IndexExpressionSyntax, (KeptElement Element, bool IsFirst)> _reads = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IndexExpressionSyntax, KeptElement> _writes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IndexExpressionSyntax, FixedElement> _fixedReads = new(ReferenceEqualityComparer.Instance);
    private readonly List<FixedElement> _fixed = [];
    private HashSet<KeptElement> _known = [];

    private KeptElements(string variable, Func<string, bool> isArray, Func<ExpressionSyntax, bool> isPlain)
    {
        _variable = variable;
        _isArray = isArray;
        _isPlain = isPlain;
    }

    /// <summary>Gets the elements that the previous iteration, or the start of the loop, has already read. The first ones have the lowest index.</summary>
    internal IReadOnlyList<KeptElement> Carried { get; private set; } = [];

    /// <summary>Gets the arrays that the loop writes.</summary>
    internal IReadOnlyCollection<string> Written => _written;

    /// <summary>Gets the elements that are the same in all iterations.</summary>
    internal IReadOnlyList<FixedElement> Fixed => _fixed;

    /// <summary>Gets every element that has a variable.</summary>
    internal IEnumerable<KeptElement> Elements => _reads.Values.Select(static read => read.Element).Concat(_writes.Values).Concat(Carried).Distinct();

    /// <summary>Returns what a loop can keep, or null when it keeps nothing or does something that is not understood.</summary>
    /// <param name="body">The statements of the loop.</param>
    /// <param name="variable">The name of the loop variable, which grows by one.</param>
    /// <param name="isArray">Whether a name outside the loop is an array of whole numbers whose elements have a variable.</param>
    /// <param name="isPlain">Whether an expression only computes numbers.</param>
    internal static KeptElements? Of(BlockSyntax body, string variable, Func<string, bool> isArray, Func<ExpressionSyntax, bool> isPlain)
    {
        var found = new KeptElements(variable, isArray, isPlain);
        return found.Accepts(body) && found.Find(body) ? found : null;
    }

    /// <summary>Returns the element that an expression reads, and whether it has to be read from the array.</summary>
    internal bool TryRead(IndexExpressionSyntax index, out KeptElement element, out bool isFirst)
    {
        var isKept = _reads.TryGetValue(index, out var read);
        (element, isFirst) = read;
        return isKept;
    }

    internal bool TryWrite(IndexExpressionSyntax index, out KeptElement element) => _writes.TryGetValue(index, out element);

    internal bool TryReadFixed(IndexExpressionSyntax index, out FixedElement? element) => _fixedReads.TryGetValue(index, out element);

    /// <summary>Gives an expression that replaces another one the same element.</summary>
    internal void Replace(IndexExpressionSyntax original, IndexExpressionSyntax replacement)
    {
        if (_reads.TryGetValue(original, out var read))
        {
            _reads[replacement] = read;
        }

        if (_writes.TryGetValue(original, out var written))
        {
            _writes[replacement] = written;
        }
    }

    private bool Accepts(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            var isAccepted = statement switch
            {
                LetStatementSyntax let => _declared.Add(let.Identifier.Text) && IsUnderstood(let.Initializer),
                VarStatementSyntax variable => _declared.Add(variable.Identifier.Text) && IsUnderstood(variable.Initializer),
                ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } => Accepts(assignment),
                IfStatementSyntax conditional => Accepts(conditional),
                BreakStatementSyntax => true,
                ReturnStatementSyntax result => result.Expression is null || IsUnderstood(result.Expression),
                _ => false
            };
            if (!isAccepted)
            {
                return false;
            }
        }

        return true;
    }

    private bool Accepts(IfStatementSyntax conditional) => IsUnderstood(conditional.Condition) && Accepts(conditional.ThenBlock)
        && (conditional.ElseClause is not { } otherwise || (otherwise.ElseIf is { } next ? Accepts(next) : Accepts(otherwise.Block)));

    private bool Accepts(AssignmentExpressionSyntax assignment)
    {
        if (!IsUnderstood(assignment.Value))
        {
            return false;
        }

        switch (assignment.Target)
        {
            case NameExpressionSyntax name:
                _assigned.Add(name.Identifier.Text);
                return true;
            case IndexExpressionSyntax { Receiver: NameExpressionSyntax array } index when _isArray(array.Identifier.Text) && _isPlain(index.Index):
                _written.Add(array.Identifier.Text);
                return true;
            default:
                return false;
        }
    }

    private bool IsUnderstood(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax group => IsUnderstood(group.Expression),
        UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } denial => IsUnderstood(denial.Operand),
        BinaryExpressionSyntax
        {
            OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe or TokenKind.EqualsEquals or TokenKind.BangEquals
                or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual
        } condition => IsUnderstood(condition.Left) && IsUnderstood(condition.Right),
        IfExpressionSyntax choice => IsUnderstood(choice.Condition) && IsUnderstood(choice.WhenTrue) && IsUnderstood(choice.WhenFalse),
        _ => _isPlain(expression)
    };

    private bool Find(BlockSyntax body)
    {
        var indexes = Semantics.OperationTree.Walk(body).OfType<IndexExpressionSyntax>().ToArray();
        if (_declared.Contains(_variable) || indexes.Any(index => index.Receiver is NameExpressionSyntax name && _declared.Contains(name.Identifier.Text)))
        {
            return false;
        }

        foreach (var name in indexes.Select(static index => index.Receiver).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text).Where(_isArray))
        {
            _kept.Add(name);
        }

        _kept.ExceptWith(_assigned);

        // The program compares the arrays before the loop, so they cannot change inside it.
        if (_written.Overlaps(_assigned))
        {
            return false;
        }

        // Nobody knows which element changes when the loop writes one with another index.
        _kept.ExceptWith(Semantics.OperationTree.Walk(body).OfType<AssignmentExpressionSyntax>()
            .Select(static assignment => assignment.Target).OfType<IndexExpressionSyntax>()
            .Where(target => OffsetOf(target.Index) is null)
            .Select(static target => ((NameExpressionSyntax)target.Receiver).Identifier.Text));

        // The elements that every path of an iteration reads or writes are known at its end.
        var targets = Semantics.OperationTree.Walk(body).OfType<AssignmentExpressionSyntax>()
            .Where(static assignment => !assignment.IsCompound).Select(static assignment => assignment.Target)
            .ToHashSet<ExpressionSyntax>(ReferenceEqualityComparer.Instance);
        var reads = indexes.Where(index => !targets.Contains(index)).Select(ElementOf).OfType<KeptElement>().ToArray();
        Visit(body);
        var ends = _known;
        var carried = new List<KeptElement>();
        foreach (var array in _kept)
        {
            var offsets = reads.Where(element => element.Array == array).Select(static element => element.Offset).ToArray();
            var lowest = offsets.Length == 0 ? int.MaxValue : offsets.Min();
            var found = new List<KeptElement>();
            var highest = ends.Where(element => element.Array == array).Select(static element => element.Offset).DefaultIfEmpty(int.MinValue).Max();
            for (var offset = (long)highest - 1; offset >= lowest && highest - lowest <= MaximumDistance; offset--)
            {
                var next = new KeptElement(array, (int)offset + 1);
                if (ends.Contains(next) || found.Contains(next))
                {
                    found.Add(new KeptElement(array, (int)offset));
                }
            }

            if (found.Exists(element => offsets.Contains(element.Offset)))
            {
                found.Reverse();
                carried.AddRange(found);
            }
        }

        if (carried.Count == 0)
        {
            return false;
        }

        Carried = carried;
        _kept.IntersectWith(carried.Select(static element => element.Array));
        _reads.Clear();
        _writes.Clear();
        _known = [.. carried];
        Visit(body);
        foreach (var index in indexes)
        {
            FindFixed(index);
        }

        return true;
    }

    private void FindFixed(IndexExpressionSyntax index)
    {
        if (index.Receiver is not NameExpressionSyntax { Identifier.Text: var array } || !_isArray(array) || _written.Contains(array) || _assigned.Contains(array) || !IsFixed(index.Index))
        {
            return;
        }

        var known = _fixed.Find(element => element.Array == array && IsSame(element.Index, index.Index));
        if (known is null)
        {
            known = new FixedElement(array, index.Index);
            _fixed.Add(known);
        }

        _fixedReads[index] = known;
    }

    private bool IsFixed(ExpressionSyntax index) => index switch
    {
        LiteralExpressionSyntax => true,
        NameExpressionSyntax { Identifier.Text: var name } => name != _variable && !_declared.Contains(name) && !_assigned.Contains(name),
        ParenthesizedExpressionSyntax group => IsFixed(group.Expression),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } binary => IsFixed(binary.Left) && IsFixed(binary.Right),
        _ => false
    };

    /// <summary>Whether two expressions of names, numbers, elements and operations are written in the same way.</summary>
    internal static bool IsSame(ExpressionSyntax left, ExpressionSyntax right) => (left, right) switch
    {
        (ParenthesizedExpressionSyntax group, _) => IsSame(group.Expression, right),
        (_, ParenthesizedExpressionSyntax group) => IsSame(left, group.Expression),
        (NameExpressionSyntax one, NameExpressionSyntax other) => one.Identifier.Text == other.Identifier.Text,
        (LiteralExpressionSyntax one, LiteralExpressionSyntax other) => one.LiteralToken.Kind == other.LiteralToken.Kind && one.LiteralToken.Text == other.LiteralToken.Text,
        (MemberAccessExpressionSyntax one, MemberAccessExpressionSyntax other) => one.Member.Text == other.Member.Text && IsSame(one.Receiver, other.Receiver),
        (IndexExpressionSyntax one, IndexExpressionSyntax other) => IsSame(one.Receiver, other.Receiver) && IsSame(one.Index, other.Index),
        (UnaryExpressionSyntax one, UnaryExpressionSyntax other) => one.OperatorToken.Kind == other.OperatorToken.Kind && IsSame(one.Operand, other.Operand),
        (BinaryExpressionSyntax one, BinaryExpressionSyntax other) => one.OperatorToken.Kind == other.OperatorToken.Kind && IsSame(one.Left, other.Left) && IsSame(one.Right, other.Right),
        _ => false
    };

    /// <summary>Returns the number that an index adds to the loop variable, or null for any other index.</summary>
    private int? OffsetOf(ExpressionSyntax index)
    {
        switch (index)
        {
            case ParenthesizedExpressionSyntax group:
                return OffsetOf(group.Expression);
            case NameExpressionSyntax name when name.Identifier.Text == _variable:
                return 0;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus, Left: NameExpressionSyntax name } sum
                when name.Identifier.Text == _variable && Number(sum.Right) is { } number:
                return sum.OperatorToken.Kind == TokenKind.Plus ? number : -number;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus, Right: NameExpressionSyntax name } sum when name.Identifier.Text == _variable:
                return Number(sum.Left);
            default:
                return null;
        }

        static int? Number(ExpressionSyntax expression) =>
            expression is LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long and <= MaximumOffset and var value } } ? (int)value : null;
    }

    /// <summary>Follows the statements in the order in which they run.</summary>
    private void Visit(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case LetStatementSyntax let:
                    Visit(let.Initializer, isCertain: true);
                    break;
                case VarStatementSyntax variable:
                    Visit(variable.Initializer, isCertain: true);
                    break;
                case ReturnStatementSyntax { Expression: { } result }:
                    Visit(result, isCertain: true);
                    break;
                case IfStatementSyntax conditional:
                    Visit(conditional);
                    break;
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }:
                    var target = assignment.Target as IndexExpressionSyntax;
                    if (target is not null)
                    {
                        Visit(target.Index, isCertain: true);
                        if (assignment.IsCompound && ElementOf(target) is not null)
                        {
                            // Generated code computes the index once, so only the element itself is read here.
                            Visit(target, isCertain: true);
                        }
                    }

                    Visit(assignment.Value, isCertain: true);
                    if (target is not null && ElementOf(target) is { } written)
                    {
                        _writes[target] = written;
                        _known.Add(written);
                    }

                    break;
            }
        }
    }

    private void Visit(IfStatementSyntax conditional)
    {
        Visit(conditional.Condition, isCertain: true);
        var before = _known;
        _known = [.. before];
        Visit(conditional.ThenBlock);
        var afterThen = _known;
        _known = before;
        if (conditional.ElseClause is { } otherwise)
        {
            if (otherwise.ElseIf is { } next)
            {
                Visit(next);
            }
            else
            {
                Visit(otherwise.Block);
                if (Leaves(otherwise.Block))
                {
                    _known = afterThen;
                    return;
                }
            }
        }

        if (!Leaves(conditional.ThenBlock))
        {
            _known.IntersectWith(afterThen);
        }
    }

    private static bool Leaves(BlockSyntax block) => block.Statements is [.., BreakStatementSyntax or ReturnStatementSyntax];

    /// <param name="expression">An expression that runs now.</param>
    /// <param name="isCertain">Whether it always runs. An operand of a condition may not run.</param>
    private void Visit(ExpressionSyntax expression, bool isCertain)
    {
        switch (expression)
        {
            case IndexExpressionSyntax index when ElementOf(index) is { } element:
                if (_known.Contains(element))
                {
                    _reads[index] = (element, false);
                }
                else if (isCertain)
                {
                    _reads[index] = (element, true);
                    _known.Add(element);
                }

                break;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } condition:
                Visit(condition.Left, isCertain);
                Visit(condition.Right, isCertain: false);
                break;
            case IfExpressionSyntax choice:
                Visit(choice.Condition, isCertain);
                Visit(choice.WhenTrue, isCertain: false);
                Visit(choice.WhenFalse, isCertain: false);
                break;
            default:
                foreach (var child in Semantics.OperationTree.Children(expression))
                {
                    switch (child)
                    {
                        case ExpressionSyntax operand:
                            Visit(operand, isCertain);
                            break;
                        case CallArgumentSyntax argument:
                            Visit(argument.Expression, isCertain);
                            break;
                    }
                }

                break;
        }
    }

    private KeptElement? ElementOf(IndexExpressionSyntax index) =>
        index.Receiver is NameExpressionSyntax { Identifier.Text: var array } && _kept.Contains(array) && OffsetOf(index.Index) is { } offset
            ? new KeptElement(array, offset)
            : null;
}
