using System.Diagnostics.CodeAnalysis;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>
/// Finds the reads of <c>map[key]</c> whose value a search has already found, as in
/// <c>if ages.contains(name) { print(ages[name]); }</c>. It follows the program in the order in which it runs, and stops where
/// the map, the key or the variables that name them may change.
/// </summary>
internal sealed class FoundReads
{
    // These fields of a collection depend on its elements.
    private static readonly HashSet<string> Sizes = ["count", "length", "capacity", "is_empty"];

    // The reads that a search serves are near it, and each one near the one before.
    private const int MaximumNodes = 4096;
    private const int MaximumDistance = 1024;

    private readonly ExpressionSyntax _map;
    private readonly ExpressionSyntax _key;
    private readonly VelaType _value;
    private readonly Func<CallExpressionSyntax, bool> _isPlainCall;
    private readonly Func<ExpressionSyntax, bool> _isLibrary;
    private readonly Func<ExpressionSyntax, bool, VelaType?> _typeOf;
    private readonly bool _hasClosures;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fields = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
    private readonly List<IndexExpressionSyntax> _reads = [];
    private readonly bool _readsElements;
    private readonly int _maximumNodes;
    private int _lastRead;

    // Before a write to the same key, only the place matters and not the value that it has.
    private bool _isBeforeWrite;

    /// <param name="map">The map, which is a variable or a field.</param>
    /// <param name="key">The key, which has no calls.</param>
    /// <param name="value">The type of the values of the map.</param>
    /// <param name="isPlainCall">Whether a call changes nothing that existed before it, apart from what its arguments do.</param>
    /// <param name="isLibrary">Whether the name before a call means a module or a package, and not the variable with that name.</param>
    /// <param name="typeOf">Gives the type of a variable or of a field of one, or null. It also takes whether the search is before the declaration.</param>
    /// <param name="hasClosures">Whether a lambda may change the variables of the function.</param>
    /// <param name="maximumNodes">How many nodes the function can still follow.</param>
    internal FoundReads(
        ExpressionSyntax map, ExpressionSyntax key, VelaType value, Func<CallExpressionSyntax, bool> isPlainCall, Func<ExpressionSyntax, bool> isLibrary,
        Func<ExpressionSyntax, bool, VelaType?> typeOf, bool hasClosures, int maximumNodes)
    {
        (_map, _key, _value, _isPlainCall, _isLibrary, _typeOf, _hasClosures) = (map, key, value, isPlainCall, isLibrary, typeOf, hasClosures);
        _maximumNodes = Math.Min(maximumNodes, MaximumNodes);
        foreach (var node in OperationTree.Walk(map).Concat(OperationTree.Walk(key)))
        {
            switch (node)
            {
                case NameExpressionSyntax name:
                    _ = _names.Add(name.Identifier.Text);
                    break;
                case MemberAccessExpressionSyntax member:
                    _ = _fields.Add(member.Member.Text);
                    break;
                case IndexExpressionSyntax:
                    _readsElements = true;
                    break;
            }
        }

        _readsElements |= _fields.Overlaps(Sizes);
    }

    /// <summary>Gets the reads that can use the value that the search found.</summary>
    internal IReadOnlyList<IndexExpressionSyntax> Reads => _reads;

    /// <summary>Gets how many nodes it has followed.</summary>
    internal int Nodes { get; private set; }

    /// <summary>Follows some nodes in order. Returns whether the value that was found is still the one of the map after them.</summary>
    internal bool Follow(IEnumerable<SyntaxNode?> nodes)
    {
        foreach (var node in nodes)
        {
            if (!Follow(node))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Follows a block that runs when the map does not have the key and gives it a value. Returns whether that value is still
    /// the one of the map at the end of the block.
    /// </summary>
    /// <param name="block">The block.</param>
    /// <param name="insertion">The element or the call that receives the value.</param>
    internal bool TryFollowInsertion(BlockSyntax block, [NotNullWhen(true)] out ExpressionSyntax? insertion)
    {
        insertion = null;
        if (_readsElements)
        {
            // The write can change the key itself, as in map[map.count] = value.
            return false;
        }

        var position = 0;
        _isBeforeWrite = true;
        for (; position < block.Statements.Count && !IsInsertion(block.Statements[position], out insertion, out _); position++)
        {
            if (!Follow(block.Statements[position]))
            {
                break;
            }
        }

        var before = _reads.Count;
        if (insertion is not null && IsInsertion(block.Statements[position], out _, out var value) && Follow(value))
        {
            _isBeforeWrite = false;
            if (Follow(block.Statements.Skip(position + 1)))
            {
                return true;
            }
        }

        _isBeforeWrite = false;
        _reads.RemoveRange(before, _reads.Count - before);
        insertion = null;
        return false;
    }

    /// <summary>Whether a statement gives a value to the key, with <c>map[key] = value</c> or <c>map.set(key, value)</c>.</summary>
    private bool IsInsertion(StatementSyntax statement, [NotNullWhen(true)] out ExpressionSyntax? insertion, [NotNullWhen(true)] out ExpressionSyntax? value)
    {
        (insertion, value) = (statement as ExpressionStatementSyntax)?.Expression switch
        {
            AssignmentExpressionSyntax { EqualsToken.Kind: TokenKind.Equals, Target: IndexExpressionSyntax target } assignment when IsFound(target) =>
                (target, assignment.Value),
            CallExpressionSyntax
            {
                TypeArguments.Count: 0,
                Callee: MemberAccessExpressionSyntax { Member.Text: "set" } member,
                Arguments: [{ IsNamed: false } key, { IsNamed: false } added]
            } call when KeptElements.IsSame(member.Receiver, _map) && KeptElements.IsSame(key.Expression, _key) => (call, added.Expression),
            _ => ((ExpressionSyntax?)null, (ExpressionSyntax?)null)
        };
        return insertion is not null && value is not null;
    }

    private bool IsFound(IndexExpressionSyntax index) => KeptElements.IsSame(index.Receiver, _map) && KeptElements.IsSame(index.Index, _key);

    /// <summary>Counts one more node. Returns false when it is far from the last read, or when there have been too many.</summary>
    private bool TryCount()
    {
        if (Nodes >= _maximumNodes || Nodes - _lastRead >= MaximumDistance)
        {
            return false;
        }

        Nodes++;
        return true;
    }

    private bool Follow(SyntaxNode? node)
    {
        if (!TryCount())
        {
            return false;
        }

        switch (node)
        {
            // A lambda runs in a call, and the call stops the search for reads.
            case null or LambdaExpressionSyntax or LiteralExpressionSyntax or NameExpressionSyntax or TypeSyntax or MatchPatternSyntax:
                return true;
            case IndexExpressionSyntax index when !_isBeforeWrite && IsFound(index):
                _reads.Add(index);
                _lastRead = Nodes;
                return true;
            case AssignmentExpressionSyntax assignment:
                return FollowAssignment(assignment) && IsKeptBy(assignment.Target);
            case CallExpressionSyntax call:
                return Follow(call.Callee) && Follow(call.Arguments) && IsKeptBy(call);
            case AwaitExpressionSyntax:
                return false;
            case IfExpressionSyntax choice:
                return Follow(choice.Condition) && FollowEach([choice.WhenTrue, choice.WhenFalse]);
            case IfStatementSyntax choice:
                return Follow(choice.Condition) && FollowEach([choice.ThenBlock, choice.ElseClause]);
            case MatchExpressionSyntax match:
                return Follow(match.Subject) && ArePlain(match.Arms.Select(static arm => arm.Pattern)) && FollowEach(match.Arms);
            case MatchStatementSyntax match:
                return Follow(match.Expression) && ArePlain(match.Cases.Select(static matchCase => matchCase.Pattern)) && FollowEach([.. match.Cases, match.DefaultClause]);
            case SwitchStatementSyntax choice:
                return Follow(choice.Expression) && ArePlain(choice.Cases.Select(static switchCase => switchCase.Value)) && FollowEach([.. choice.Cases, choice.DefaultClause]);
            case MatchArmSyntax arm:
                return Declares(arm.Pattern) && Follow(arm.Value);
            case MatchCaseSyntax matchCase:
                return Declares(matchCase.Pattern) && Follow(matchCase.Body);
            case ForStatementSyntax loop:
                return Follow(loop.Collection) && Declares([loop.Identifier, .. loop.DestructuringBindings ?? []]) && FollowLoop([loop.Body]);
            case WhileStatementSyntax loop:
                return FollowLoop([loop.Condition, loop.Body]);
            case TryStatementSyntax guard:
                // A handler starts after any part of the block.
                _ = Follow(guard.TryBlock);
                return false;
            case LetStatementSyntax let:
                return Follow(let.Initializer) && Declares([let.Identifier]);
            case VarStatementSyntax variable:
                return Follow(variable.Initializer) && Declares([variable.Identifier]);
            case ConstStatementSyntax constant:
                return Follow(constant.Initializer) && Declares([constant.Identifier]);
            case TupleDestructuringStatementSyntax tuple:
                return Follow(tuple.Initializer) && Declares(tuple.Bindings);
            case RecordDestructuringStatementSyntax record:
                return Follow(record.Initializer) && Declares(record.Fields);
            case ExpressionSyntax or BlockSyntax or CallArgumentSyntax or ElseClauseSyntax or SwitchCaseSyntax or SwitchDefaultClauseSyntax
                or ExpressionStatementSyntax or ReturnStatementSyntax or AssertStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax:
                return Follow(OperationTree.Children(node));
            default:
                return false;
        }
    }

    /// <summary>Follows an assignment up to the write. The value runs before the place in some of them, and after it in others.</summary>
    private bool FollowAssignment(AssignmentExpressionSyntax assignment)
    {
        var before = _reads.Count;
        var isKept = Follow(OperationTree.Children(assignment.Target));
        var after = _reads.Count;
        if (isKept && Follow(assignment.Value))
        {
            return true;
        }

        _reads.RemoveRange(before, after - before);
        return false;
    }

    /// <summary>Whether no value of a case runs code of the program. The values run one after the other until one is the same, and before any body.</summary>
    private bool ArePlain(IEnumerable<SyntaxNode?> cases)
    {
        foreach (var node in cases.OfType<SyntaxNode>().SelectMany(static value => OperationTree.Walk(value)))
        {
            if (!TryCount() || node is CallExpressionSyntax or AssignmentExpressionSyntax or AwaitExpressionSyntax)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Follows parts of which only one runs.</summary>
    private bool FollowEach(IEnumerable<SyntaxNode?> parts)
    {
        var isKept = true;
        foreach (var part in parts)
        {
            isKept &= Follow(part);
        }

        return isKept;
    }

    /// <summary>Follows parts that run again after themselves, so a change at their end is also one at their start.</summary>
    private bool FollowLoop(SyntaxNode[] parts)
    {
        var before = _reads.Count;
        if (Follow(parts))
        {
            return true;
        }

        _reads.RemoveRange(before, _reads.Count - before);
        return false;
    }

    private bool Declares(MatchPatternSyntax? pattern) => pattern is not VariantMatchPatternSyntax variant || Declares(variant.Bindings);

    /// <summary>Remembers new names. Returns false when one of them hides a name of the map or of the key.</summary>
    private bool Declares(IEnumerable<SyntaxToken> names)
    {
        var isKept = true;
        foreach (var name in names)
        {
            _ = _declared.Add(name.Text);
            isKept &= !_names.Contains(name.Text);
        }

        return isKept;
    }

    /// <summary>Whether the value stays the one of the map after a write.</summary>
    private bool IsKeptBy(ExpressionSyntax target) => target switch
    {
        NameExpressionSyntax name => !_names.Contains(name.Identifier.Text),
        MemberAccessExpressionSyntax member => !_fields.Contains(member.Member.Text),
        IndexExpressionSyntax index when TypeOf(index.Receiver) is { Name: "List" or "Array" } => !_readsElements,
        IndexExpressionSyntax => IsKeptByAnything,
        ParenthesizedExpressionSyntax group => IsKeptBy(group.Expression),
        _ => false
    };

    /// <summary>Whether the value stays the one of the map after a call.</summary>
    private bool IsKeptBy(CallExpressionSyntax call)
    {
        if (_isPlainCall(call))
        {
            return true;
        }

        // A function of a package can change the map, also when a list has the name of the package.
        if (call is not { TypeArguments.Count: 0, Callee: MemberAccessExpressionSyntax member } || _isLibrary(member.Receiver))
        {
            return IsKeptByAnything;
        }

        return member.Member.Text switch
        {
            "contains" or "get_or" or "try_get" when KeptElements.IsSame(member.Receiver, _map) || TypeOf(member.Receiver) is { Name: "HashMap" } => true,
            "contains" or "peek" or "peek_front" or "peek_back" when ChangesOnlyItself(TypeOf(member.Receiver)) => true,
            "append" or "append_int" or "append_char" or "append_line" or "add" or "push" or "push_back" or "push_front" or "enqueue" or "pop" or "pop_back" or "pop_front" or "dequeue"
                or "insert" or "remove_at" or "clear" when ChangesOnlyItself(TypeOf(member.Receiver)) => !_readsElements,
            _ => IsKeptByAnything
        };
    }

    /// <summary>Gets whether the value stays after code that can change every object. The variables are only of their function.</summary>
    private bool IsKeptByAnything => _isBeforeWrite && _fields.Count == 0 && !_hasClosures;

    private VelaType? TypeOf(ExpressionSyntax collection) => collection switch
    {
        IndexExpressionSyntax index when IsFound(index) => _value,
        IndexExpressionSyntax index => TypeOf(index.Receiver) is { Name: "List" or "Array" or "HashMap", TypeArguments: [.., var element] } ? element : null,
        NameExpressionSyntax or MemberAccessExpressionSyntax => _typeOf(collection, IsDeclared(collection)),
        _ => null
    };

    private bool IsDeclared(ExpressionSyntax place)
    {
        while (place is MemberAccessExpressionSyntax member)
        {
            place = member.Receiver;
        }

        return place is not NameExpressionSyntax name || _declared.Contains(name.Identifier.Text);
    }

    private static bool ChangesOnlyItself(VelaType? collection) =>
        collection is { Name: "List" or "Array" or "HashSet" or "Deque" or "Queue" or "Stack" or "PriorityQueue" or "RingBuffer" or "TextBuilder" };
}
