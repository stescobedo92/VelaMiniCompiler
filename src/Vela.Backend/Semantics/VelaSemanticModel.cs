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
/// <param name="Container">The declaring type for members, or null for top-level symbols and locals.</param>
/// <param name="Scope">For locals and parameters, the span of the enclosing function or script; otherwise null.</param>
public sealed record VelaSymbol(
    string Name,
    VelaSymbolKind Kind,
    VelaType? Type,
    string Detail,
    TextSpan Declaration,
    string? Container = null,
    TextSpan? Scope = null);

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
        foreach (var symbol in _declarations)
        {
            if (symbol.Declaration.Start <= position && position < symbol.Declaration.End)
            {
                return symbol;
            }
        }

        return null;
    }

    /// <summary>Returns the symbol at <paramref name="position"/>, whether it is a use or a declaration.</summary>
    public VelaSymbol? FindSymbol(int position) => FindReference(position)?.Symbol ?? FindDeclaration(position);

    /// <summary>Returns a top-level declaration by name.</summary>
    public VelaSymbol? FindTopLevel(string name) => _topLevel.GetValueOrDefault(name);

    /// <summary>Returns the fields, methods, or variants declared by <paramref name="container"/>.</summary>
    public IEnumerable<VelaSymbol> GetMembers(string container)
    {
        foreach (var symbol in _declarations)
        {
            if (string.Equals(symbol.Container, container, StringComparison.Ordinal))
            {
                yield return symbol;
            }
        }
    }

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
    public IEnumerable<TextSpan> FindUses(VelaSymbol symbol)
    {
        foreach (var reference in _references)
        {
            if (ReferenceEquals(reference.Symbol, symbol))
            {
                yield return reference.Span;
            }
        }
    }

    internal VelaSymbol Declare(VelaSymbol symbol)
    {
        _declarations.Add(symbol);
        if (symbol.Container is not null)
        {
            _ = _members.TryAdd((symbol.Container, symbol.Name), symbol);
        }
        else if (symbol.Scope is null)
        {
            _ = _topLevel.TryAdd(symbol.Name, symbol);
        }

        return symbol;
    }

    internal VelaSymbol? FindMember(string container, string name) => _members.GetValueOrDefault((container, name));

    internal void AddReference(TextSpan span, VelaSymbol symbol) => _references.Add(new VelaSymbolReference(span, symbol));

    /// <summary>Sorts references and removes duplicates produced when an expression is analyzed more than once.</summary>
    internal void Freeze()
    {
        if (_frozen)
        {
            return;
        }

        _frozen = true;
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
}
