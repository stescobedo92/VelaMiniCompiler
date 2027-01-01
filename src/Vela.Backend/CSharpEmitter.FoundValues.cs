using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Keeps the value that <c>map.contains(key)</c> finds in a condition, so that the reads of <c>map[key]</c> that follow do not
/// search the key again.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // A function with many searches would follow the same statements once for each of them.
    private const int MaximumFollowedNodes = 1 << 18;

    /// <summary>A search in a condition, and what can use the variable that receives its value.</summary>
    /// <param name="Diagnostics">
    /// How many messages there were before the condition. When the search adds one, the reads have to say the same.
    /// </param>
    private sealed record MapSearch(string Name, VelaType Type, IReadOnlyList<IndexExpressionSyntax> Reads, ExpressionSyntax? Insertion, Scope Scope, int Diagnostics);

    // The conditions that the emitter is writing. The variable of a search exists once its call has been emitted.
    private readonly Dictionary<CallExpressionSyntax, MapSearch> _mapSearches = new(ReferenceEqualityComparer.Instance);
    private int _foundIdentifier;
    private int _nodesToFollow;

    // The variables and the fields whose elements the code that is being written reads.
    private HashSet<string>? _indexedNames;

    // The types of the fields of that code, which many searches ask for.
    private readonly Dictionary<MemberAccessExpressionSyntax, VelaType?> _fieldTypes = new(ReferenceEqualityComparer.Instance);

    /// <summary>Emits a condition whose searches keep their values for the code that depends on it.</summary>
    /// <param name="condition">The condition of a statement that starts in the block of <paramref name="scope"/>.</param>
    /// <param name="whenTrue">What runs if the condition is true.</param>
    /// <param name="whenFalse">What runs if it is false, or null.</param>
    /// <param name="following">The statements that run after either of them.</param>
    /// <param name="scope">The scope of the statement.</param>
    private ExpressionResult EmitCondition(
        ExpressionSyntax condition, BlockSyntax whenTrue, BlockSyntax? whenFalse, ReadOnlySpan<HirStatement> following, Scope scope)
    {
        // What the emitter knows about the function that it writes is not true for the default value of a parameter of another one.
        if (!_optimize || _semantic is not null || _isEmittingDefaultValue)
        {
            return EmitExpression(condition, scope);
        }

        var searches = FindMapSearches(condition, whenTrue, whenFalse, following, scope);
        var result = EmitExpression(condition, scope);
        foreach (var call in searches)
        {
            _ = _mapSearches.Remove(call);
        }

        return result;
    }

    /// <summary>
    /// Finds the searches of a condition whose value the program reads later. In <c>a &amp;&amp; b</c> the map has the key in what
    /// follows <c>map.contains(key)</c>, and in <c>a || b</c> in what follows <c>!map.contains(key)</c>.
    /// </summary>
    private List<CallExpressionSyntax> FindMapSearches(
        ExpressionSyntax condition, BlockSyntax whenTrue, BlockSyntax? whenFalse, ReadOnlySpan<HirStatement> following, Scope scope)
    {
        // Following the program says nothing. The code that uses each part reports what is wrong with it.
        var diagnostics = _diagnostics.Items.Count;
        var searches = new List<CallExpressionSyntax>();
        var operation = Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.PipePipe } ? TokenKind.PipePipe : TokenKind.AmpersandAmpersand;
        var parts = new List<ExpressionSyntax>();
        AddParts(condition);
        for (var index = 0; index < parts.Count; index++)
        {
            var isNegated = parts[index] is UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang };
            var test = isNegated ? Unwrap(((UnaryExpressionSyntax)parts[index]).Operand) : parts[index];
            if ((parts.Count > 1 && isNegated != (operation == TokenKind.PipePipe)) || !IsMapSearch(test, scope, out var call, out var map, out var key, out var value))
            {
                continue;
            }

            var (present, absent) = isNegated ? (whenFalse, whenTrue) : (whenTrue, whenFalse);
            var found = new FoundReads(map, key, value, IsPlainCall, IsLibrary, TypeOf, _hasClosures, _nodesToFollow);
            ExpressionSyntax? insertion = null;
            if (found.Follow(parts.Skip(index + 1)) && found.Follow([present]) && absent is not null && following.Length > 0)
            {
                var before = found.Reads.Count;
                if (AlwaysLeaves(absent) || found.TryFollowInsertion(absent, out insertion))
                {
                    foreach (var statement in following)
                    {
                        if (!found.Follow([statement.Source]))
                        {
                            break;
                        }
                    }
                }

                insertion = found.Reads.Count == before ? null : insertion;
            }

            _nodesToFollow -= found.Nodes;

            // The value that goes into the map has one variable. In contains(k) || contains(k), it is the one of the first search.
            var isTaken = insertion is not null && searches.Exists(search => ReferenceEquals(_mapSearches[search].Insertion, insertion));
            if (found.Reads.Count > 0 && !isTaken && CopySize(value) <= MaximumRecordBytes)
            {
                var name = "__velaFound" + _foundIdentifier++.ToString(CultureInfo.InvariantCulture);
                _mapSearches[call] = new MapSearch(name, value, found.Reads, insertion, scope, diagnostics);
                searches.Add(call);
            }
        }

        _diagnostics.Truncate(diagnostics);
        return searches;

        // The scope does not have yet a variable whose declaration comes after the search. In an object, `self` never means a variable.
        VelaType? TypeOf(ExpressionSyntax place, bool isDeclaredLater) => !isDeclaredLater ? TypeOfPlace(place, scope)
            : place is NameExpressionSyntax { Identifier: { Text: not "self" } name } ? VariableAt(name)?.Collection : null;

        void AddParts(ExpressionSyntax expression)
        {
            if (Unwrap(expression) is BinaryExpressionSyntax binary && binary.OperatorToken.Kind == operation)
            {
                AddParts(binary.Left);
                AddParts(binary.Right);
            }
            else
            {
                parts.Add(Unwrap(expression));
            }
        }
    }

    /// <summary>Whether an expression is <c>map.contains(key)</c>, where naming the map and the key again gives the same ones and does nothing else.</summary>
    private bool IsMapSearch(
        ExpressionSyntax expression, Scope scope, out CallExpressionSyntax call, out ExpressionSyntax map, out ExpressionSyntax key, out VelaType value)
    {
        (call, map, key, value) = (null!, null!, null!, VelaType.Unknown);
        if (expression is not CallExpressionSyntax
            {
                TypeArguments.Count: 0,
                Callee: MemberAccessExpressionSyntax { Member.Text: "contains" } member,
                Arguments: [{ IsNamed: false } argument]
            } found
            || !IsIndexed(member.Receiver) || !IsPlainArithmetic(argument.Expression)
            || OperationTree.Walk(argument.Expression).Any(node => node is CallExpressionSyntax || (node is IndexExpressionSyntax read && !IsPlainRead(read, scope)))
            || TypeOfPlace(member.Receiver, scope) is not { Name: "HashMap", TypeArguments: [var keyType, var type] }
            || MayHoldStruct(keyType) || MayHoldStruct(type))
        {
            return false;
        }

        (call, map, key, value) = (found, member.Receiver, argument.Expression, type);
        return true;
    }

    // An LruCache moves the entry that it reads, so a read that the program does not do changes which one it removes later.
    private bool IsPlainRead(IndexExpressionSyntax read, Scope scope) => TypeOfElements(read.Receiver, scope) is { Name: "List" or "Array" or "HashMap" };

    /// <summary>Returns the type of a variable, a field or an element of one, or null for anything else.</summary>
    private VelaType? TypeOfElements(ExpressionSyntax place, Scope scope) => place is not IndexExpressionSyntax read ? TypeOfPlace(place, scope)
        : TypeOfElements(read.Receiver, scope) is { Name: "List" or "Array" or "HashMap", TypeArguments: [.., var element] } ? element : null;

    /// <summary>Whether an expression is a variable or a field, and the code around it reads an element of one with that name.</summary>
    private bool IsIndexed(ExpressionSyntax map)
    {
        _indexedNames ??= [.. _code.SelectMany(static part => OperationTree.Walk(part)).OfType<IndexExpressionSyntax>().Select(static read => NameOf(read.Receiver)).OfType<string>()];
        return NameOf(map) is { } name && _indexedNames.Contains(name);

        static string? NameOf(ExpressionSyntax place) => place switch
        {
            NameExpressionSyntax variable => variable.Identifier.Text,
            MemberAccessExpressionSyntax field when NameOf(field.Receiver) is not null => field.Member.Text,
            _ => null
        };
    }

    /// <summary>Returns the type of a variable or a field, or null for anything else. The code that uses it reports what is wrong with it.</summary>
    private VelaType? TypeOfPlace(ExpressionSyntax place, Scope scope)
    {
        switch (place)
        {
            case NameExpressionSyntax { Identifier.Text: "self" } when _currentObject is not null && !_isEmittingDefaultValue:
                return EmitExpression(place, scope).Type;
            case NameExpressionSyntax name:
                return scope.TryLookup(name.Identifier.Text, out var variable) ? variable.Type : null;
            case MemberAccessExpressionSyntax member when _isEmittingDefaultValue:
                // Each call that omits an argument writes its default value again, maybe with other types.
                return TypeOfField(member, scope);
            case MemberAccessExpressionSyntax member:
                return _fieldTypes.TryGetValue(member, out var type) ? type : _fieldTypes[member] = TypeOfField(member, scope);
            default:
                return null;
        }
    }

    private VelaType? TypeOfField(MemberAccessExpressionSyntax member, Scope scope)
    {
        if (TypeOfPlace(member.Receiver, scope) is not { } owner)
        {
            return null;
        }

        var diagnostics = _diagnostics.Items.Count;
        var type = EmitField(member.Member, new ExpressionResult(owner, string.Empty))?.Type;
        _diagnostics.Truncate(diagnostics);
        return type;
    }

    /// <summary>Returns the type of the collection that an expression creates, without the type of its elements, or null.</summary>
    private VelaType? NewCollection(ExpressionSyntax expression) => expression switch
    {
        ListExpressionSyntax => new VelaType("List"),
        CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: var name } } call when IsCollectionConstructor(name) && !IsHidden(call.Callee) =>
            new VelaType(name == "Vector" ? "List" : name),
        CallExpressionSyntax call when TextOperation(call) == "builder" => VelaType.TextBuilder,
        _ => null
    };

    /// <summary>
    /// Returns about how many bytes a copy of a value takes, where a large one costs more than another search. A type parameter
    /// can be of any size.
    /// </summary>
    private int CopySize(VelaType type, int depth = 0)
    {
        if (IsGenericParameter(type) || depth > MaximumRecordFields)
        {
            return int.MaxValue;
        }

        if (LayoutOf(type) is { } layout)
        {
            return layout.Bytes;
        }

        // Each part takes at least eight bytes, as a reference does, and so does what says which of them the value has.
        var (parts, size) = type.Name is "Option" or "Result" ? (type.TypeArguments, 8L)
            : type.Name == "Tuple" ? (type.TypeArguments, 0L)
            : IsStruct(type) ? (FieldTypes(_objects[type.Name], type), 0L)
            : _enums.TryGetValue(type.Name, out var data) ? (GetAlgebraicLayout(data).Slots.Select(static slot => slot.Type), 8L)
            : ((IEnumerable<VelaType>)[], 8L);
        foreach (var part in parts)
        {
            size += Math.Max(8, CopySize(part, depth + 1));
            if (size > MaximumRecordBytes)
            {
                return int.MaxValue;
            }
        }

        return (int)size;
    }

    private IEnumerable<VelaType> FieldTypes(ObjectSymbol structure, VelaType type)
    {
        var substitutions = CreateGenericSubstitutions(structure.GenericNames, type.TypeArguments.ToArray());
        return structure.Parameters.Select(field => ResolveType(field.Type, structure.GenericNames, field.Type.Span).Substitute(substitutions));
    }

    // The field of a struct can change without an assignment to the variable that has the struct, as in map[key].move(). Each
    // read of the map gives another copy.
    private bool MayHoldStruct(VelaType type) => IsStruct(type) || IsGenericParameter(type) || (type.Name is "Tuple" or "Option" or "Result" && type.TypeArguments.Any(MayHoldStruct));

    /// <summary>Whether a call only computes a value, creates a record or a collection, or prints, apart from what its arguments do.</summary>
    private bool IsPlainCall(CallExpressionSyntax call) => IsPlainFunction(call) || NewCollection(call) is not null || (!IsHidden(call.Callee) && CalledFunction(call) is null && call.Callee switch
    {
        // Nothing in these modules calls a function of the program.
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } =>
            _coreModuleAliases.TryGetValue(alias.Identifier.Text, out var module) && module is TextModule or MathModule,
        NameExpressionSyntax { Identifier: var name } => name.Text == "print" || _records.ContainsKey(_modules.TypeKey(name)),
        _ => false
    });

    /// <summary>Completes a correct call of a search that keeps its value.</summary>
    private static ExpressionResult WithFoundValue(ExpressionResult operation, MapSearch search)
    {
        foreach (var read in search.Reads)
        {
            search.Scope.Keep(read, new ExpressionResult(search.Type, search.Name));
        }

        if (search.Insertion is not null)
        {
            search.Scope.Keep(search.Insertion, new ExpressionResult(search.Type, search.Name));
        }

        return new ExpressionResult(operation.Type, $"{operation.Code[..^1]}, out var {search.Name})");
    }

    /// <summary>Gives the variable of a search that found nothing the value that goes into the map.</summary>
    private ExpressionResult Keep(ExpressionResult variable, VelaType type, ExpressionResult value, SyntaxNode source) =>
        new(type, $"{variable.Code} = {CoerceCode(type, value, source)}");
}
