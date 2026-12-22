using Vela.Core.Source;

namespace Vela.Backend.Semantics;

/// <summary>Classifies a declared Vela symbol for tooling.</summary>
public enum VelaSymbolKind
{
    /// <summary>A <c>let</c> or <c>var</c> binding, destructuring binding, or pattern binding.</summary>
    Local,

    /// <summary>A function, method, lambda, or constructor parameter.</summary>
    Parameter,

    /// <summary>A <c>const</c> declaration.</summary>
    Constant,

    /// <summary>A top-level function.</summary>
    Function,

    /// <summary>A record type.</summary>
    Record,

    /// <summary>A class type.</summary>
    Class,

    /// <summary>A struct type.</summary>
    Struct,

    /// <summary>An interface type.</summary>
    Interface,

    /// <summary>An enum type, including enums whose variants carry data.</summary>
    Enum,

    /// <summary>An enum member or variant.</summary>
    EnumMember,

    /// <summary>A record or object field, or an enum variant field.</summary>
    Field,

    /// <summary>An object or interface method.</summary>
    Method
}

/// <summary>A declared symbol with the span of its name.</summary>
/// <param name="Name">The declared name.</param>
/// <param name="Kind">The symbol category.</param>
/// <param name="Type">The resolved type, when the symbol has one.</param>
/// <param name="Detail">A one-line, source-like description such as <c>fn add(a: Int, b: Int) -> Int</c>.</param>
/// <param name="Declaration">The span of the declared name.</param>
/// <param name="Container">The <see cref="Key"/> of the declaring type for members, or null for top-level symbols and locals.</param>
/// <param name="Scope">
/// For locals and parameters, the span in which the binding is visible: its block, the loop, catch clause, match case,
/// or lambda that introduces it, or the function for parameters. Null for top-level symbols and members.
/// </param>
/// <param name="Extent">For declarations other than locals, the whole declaration including its body.</param>
/// <param name="Documentation">The text of the declaration's <c>///</c> documentation comment, when it has one.</param>
public sealed record VelaSymbol(
    string Name,
    VelaSymbolKind Kind,
    VelaType? Type,
    string Detail,
    TextSpan Declaration,
    string? Container = null,
    TextSpan? Scope = null,
    TextSpan? Extent = null,
    string? Documentation = null)
{
    /// <summary>
    /// Gets the type of the symbol: the declared type of a local, parameter, field, or constant, the return type of
    /// a function or method, or the type itself for a type declaration. Null when it could not be resolved.
    /// </summary>
    public VelaType? Type { get; internal set; } = Type;

    /// <summary>Gets the identity of a top-level symbol: its name, or a module-specific key when several modules declare it.</summary>
    public string Key { get; internal set; } = Name;

    /// <summary>Gets the declaring type of a member as users write it: <c>module.Type</c> when several modules declare that name.</summary>
    public string? ContainerName { get; internal set; } = Container;
}

/// <summary>A use of a symbol at <paramref name="Span"/>.</summary>
/// <param name="Span">The span of the name at the use site.</param>
/// <param name="Symbol">The referenced symbol.</param>
public readonly record struct VelaSymbolReference(TextSpan Span, VelaSymbol Symbol);

/// <summary>
/// Declarations and resolved references collected while compiling one document, for editor features such as
/// hover, go-to-definition, and completion. Collection is opt-in, so ordinary builds pay nothing for it.
/// </summary>
public sealed class VelaSemanticModel
{
    private readonly List<VelaSymbol> _declarations = [];
    private readonly Dictionary<string, VelaSymbol> _topLevel = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Container, string Name), VelaSymbol> _members = [];
    private List<VelaSymbolReference> _references = [];

    // Uses whose symbol is known only by its declaration span, e.g. a named argument naming a parameter of a
    // function that is compiled later. They are resolved once every declaration exists.
    private List<(TextSpan Use, TextSpan Declaration)>? _pendingReferences;

    // Built by Freeze: declarations sorted by name span, and members grouped by container.
    private VelaSymbol[] _declarationsByPosition = [];
    private Dictionary<string, VelaSymbol[]> _membersByContainer = new(StringComparer.Ordinal);
    private Dictionary<VelaSymbol, List<TextSpan>>? _uses;
    private bool _frozen;

    /// <summary>Gets every declared symbol in declaration order.</summary>
    public IReadOnlyList<VelaSymbol> Declarations => _declarations;

    /// <summary>Gets every resolved reference, sorted by position.</summary>
    public IReadOnlyList<VelaSymbolReference> References => _references;

    /// <summary>Returns the reference whose name span contains <paramref name="position"/>.</summary>
    public VelaSymbolReference? FindReference(int position)
    {
        var low = 0;
        var high = _references.Count - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var span = _references[middle].Span;
            if (span.End <= position && !(span.Length == 0 && span.Start == position))
            {
                low = middle + 1;
            }
            else if (span.Start > position)
            {
                high = middle - 1;
            }
            else
            {
                return _references[middle];
            }
        }

        return null;
    }

    /// <summary>Returns the symbol whose declared name contains <paramref name="position"/>.</summary>
    public VelaSymbol? FindDeclaration(int position)
    {
        // Name spans do not overlap, so the candidate is the last declaration that starts at or before the position.
        var low = 0;
        var high = _declarationsByPosition.Length - 1;
        VelaSymbol? candidate = null;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (_declarationsByPosition[middle].Declaration.Start <= position)
            {
                candidate = _declarationsByPosition[middle];
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return candidate is not null && position < candidate.Declaration.End ? candidate : null;
    }

    /// <summary>Returns the symbol at <paramref name="position"/>, whether it is a use or a declaration.</summary>
    public VelaSymbol? FindSymbol(int position) => FindReference(position)?.Symbol ?? FindDeclaration(position);

    /// <summary>Returns the innermost class or struct whose declaration contains <paramref name="position"/>.</summary>
    public VelaSymbol? FindEnclosingType(int position)
    {
        VelaSymbol? innermost = null;
        foreach (var symbol in _topLevel.Values)
        {
            if (symbol.Kind is VelaSymbolKind.Class or VelaSymbolKind.Struct
                && symbol.Extent is { } extent
                && extent.Start <= position && position <= extent.End
                && (innermost is null || extent.Start >= innermost.Extent!.Value.Start))
            {
                innermost = symbol;
            }
        }

        return innermost;
    }

    /// <summary>Returns a top-level declaration by its <see cref="VelaSymbol.Key"/>.</summary>
    public VelaSymbol? FindTopLevel(string name) => _topLevel.GetValueOrDefault(name);

    /// <summary>Returns the fields, methods, or variants declared by <paramref name="container"/>.</summary>
    public IReadOnlyList<VelaSymbol> GetMembers(string container) =>
        _membersByContainer.TryGetValue(container, out var members) ? members : [];

    /// <summary>
    /// Returns the symbols usable at <paramref name="position"/>: every top-level declaration plus the locals and
    /// parameters of the enclosing function that are declared before the position.
    /// </summary>
    public IEnumerable<VelaSymbol> GetVisibleSymbols(int position)
    {
        foreach (var symbol in _declarations)
        {
            if (symbol.Container is not null)
            {
                continue;
            }

            if (symbol.Scope is not { } scope)
            {
                yield return symbol;
            }
            else if (scope.Start <= position && position <= scope.End && symbol.Declaration.Start < position)
            {
                yield return symbol;
            }
        }
    }

    /// <summary>Returns every use of <paramref name="symbol"/>, in source order.</summary>
    public IReadOnlyList<TextSpan> FindUses(VelaSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var uses = Volatile.Read(ref _uses);
        if (uses is null)
        {
            // Grouped on first use: rename and highlight then cost one lookup instead of a scan per request.
            uses = new Dictionary<VelaSymbol, List<TextSpan>>(ReferenceEqualityComparer.Instance);
            foreach (var reference in _references)
            {
                if (!uses.TryGetValue(reference.Symbol, out var spans))
                {
                    spans = [];
                    uses[reference.Symbol] = spans;
                }

                spans.Add(reference.Span);
            }

            uses = Interlocked.CompareExchange(ref _uses, uses, null) ?? uses;
        }

        return uses.TryGetValue(symbol, out var found) ? found : [];
    }

    internal VelaSymbol Declare(VelaSymbol symbol, string? lookupName = null)
    {
        _declarations.Add(symbol);
        if (symbol.Container is not null)
        {
            symbol.ContainerName = _topLevel.GetValueOrDefault(symbol.Container)?.Type?.DisplayName ?? symbol.Container;
            _ = _members.TryAdd((symbol.Container, symbol.Name), symbol);
        }
        else if (symbol.Scope is null)
        {
            symbol.Key = lookupName ?? symbol.Name;
            _ = _topLevel.TryAdd(symbol.Key, symbol);
        }

        return symbol;
    }

    internal VelaSymbol? FindMember(string container, string name) => _members.GetValueOrDefault((container, name));

    internal void AddReference(TextSpan span, VelaSymbol symbol) => _references.Add(new VelaSymbolReference(span, symbol));

    /// <summary>Records a use of whatever symbol is declared at <paramref name="declaration"/>, resolved by <see cref="Freeze"/>.</summary>
    internal void AddReferenceToDeclaration(TextSpan use, TextSpan declaration) =>
        (_pendingReferences ??= []).Add((use, declaration));

    /// <summary>Sorts references and removes duplicates produced when an expression is analyzed more than once.</summary>
    internal void Freeze()
    {
        if (_frozen)
        {
            return;
        }

        _frozen = true;
        _declarationsByPosition = [.. _declarations];
        Array.Sort(_declarationsByPosition, static (left, right) => left.Declaration.Start.CompareTo(right.Declaration.Start));
        ResolvePendingReferences();
        foreach (var group in _declarations.Where(static symbol => symbol.Container is not null).GroupBy(static symbol => symbol.Container!, StringComparer.Ordinal))
        {
            _membersByContainer[group.Key] = [.. group];
        }

        _references.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        var unique = new List<VelaSymbolReference>(_references.Count);
        foreach (var reference in _references)
        {
            if (unique.Count == 0 || unique[^1].Span != reference.Span || !ReferenceEquals(unique[^1].Symbol, reference.Symbol))
            {
                unique.Add(reference);
            }
        }

        _references = unique;
    }

    private void ResolvePendingReferences()
    {
        if (_pendingReferences is null)
        {
            return;
        }

        foreach (var (use, declaration) in _pendingReferences)
        {
            if (FindDeclaration(declaration.Start) is { } symbol && symbol.Declaration == declaration)
            {
                _references.Add(new VelaSymbolReference(use, symbol));
            }
        }

        _pendingReferences = null;
    }
}
