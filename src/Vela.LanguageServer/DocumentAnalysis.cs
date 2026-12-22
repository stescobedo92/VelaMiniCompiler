using Vela.Backend;
using Vela.Backend.Semantics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>
/// The compilation of one document snapshot, with its semantic model when the text parsed. Built at most once per
/// snapshot and shared by the diagnostics loop and every request on that version.
/// </summary>
internal sealed class DocumentAnalysis
{
    private static readonly VelaCompileOptions ToolingOptions = new(CollectSemanticModel: true);

    private SymbolIndex? _index;

    private DocumentAnalysis(DocumentState document, VelaCompilation compilation)
    {
        Document = document;
        Compilation = compilation;
    }

    public DocumentState Document { get; }

    public VelaCompilation Compilation { get; }

    /// <summary>Gets the compiled text with its line index.</summary>
    public SourceText Source => Compilation.Source;

    /// <summary>Gets the semantic model, or <see langword="null"/> when the text has parse errors.</summary>
    public VelaSemanticModel? Model => Compilation.SemanticModel;

    /// <summary>Gets the lookup tables over <see cref="Model"/>, built on first use.</summary>
    public SymbolIndex Index
    {
        get
        {
            var index = Volatile.Read(ref _index);
            if (index is not null)
            {
                return index;
            }

            var model = Model ?? throw new InvalidOperationException("The document has no semantic model.");
            index = SymbolIndex.Build(model, Source.Text);
            return Interlocked.CompareExchange(ref _index, index, null) ?? index;
        }
    }

    public static DocumentAnalysis Compile(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var source = new SourceText(document.Text, DocumentPath.FromUri(document.Uri));
        return new DocumentAnalysis(document, VelaCompiler.Compile(source, ToolingOptions));
    }
}

/// <summary>Compiles one snapshot on first request; concurrent callers wait for that single compile.</summary>
internal sealed class LazyDocumentAnalysis(DocumentState document)
{
    private readonly Lock _gate = new();
    private DocumentAnalysis? _analysis;

    public DocumentState Document => document;

    public DocumentAnalysis GetValue()
    {
        var analysis = Volatile.Read(ref _analysis);
        if (analysis is not null)
        {
            return analysis;
        }

        lock (_gate)
        {
            analysis = _analysis;
            if (analysis is null)
            {
                analysis = DocumentAnalysis.Compile(document);
                Volatile.Write(ref _analysis, analysis);
            }

            return analysis;
        }
    }
}

/// <summary>
/// Lookup tables the semantic model does not provide directly: declarations sorted by their name span, members
/// grouped by container, and top-level symbols by name. Built once per analysis.
/// </summary>
internal sealed class SymbolIndex
{
    private readonly TextSpan[] _nameSpans;
    private readonly VelaSymbol[] _declarations;
    private readonly Dictionary<string, List<VelaSymbol>> _members;
    private readonly Dictionary<string, List<VelaSymbol>>.AlternateLookup<ReadOnlySpan<char>> _membersBySpan;
    private readonly Dictionary<string, VelaSymbol> _topLevel;
    private readonly Dictionary<string, VelaSymbol>.AlternateLookup<ReadOnlySpan<char>> _topLevelBySpan;

    private SymbolIndex(
        TextSpan[] nameSpans,
        VelaSymbol[] declarations,
        Dictionary<string, List<VelaSymbol>> members,
        Dictionary<string, VelaSymbol> topLevel,
        List<VelaSymbol> topLevelInOrder)
    {
        _nameSpans = nameSpans;
        _declarations = declarations;
        _members = members;
        _membersBySpan = members.GetAlternateLookup<ReadOnlySpan<char>>();
        _topLevel = topLevel;
        _topLevelBySpan = topLevel.GetAlternateLookup<ReadOnlySpan<char>>();
        TopLevel = topLevelInOrder;
    }

    /// <summary>Gets top-level declarations (types, functions, constants) in declaration order.</summary>
    public IReadOnlyList<VelaSymbol> TopLevel { get; }

    public static SymbolIndex Build(VelaSemanticModel model, string text)
    {
        var declarations = model.Declarations;
        var nameSpans = new TextSpan[declarations.Count];
        var symbols = new VelaSymbol[declarations.Count];
        var members = new Dictionary<string, List<VelaSymbol>>(StringComparer.Ordinal);
        var topLevel = new Dictionary<string, VelaSymbol>(StringComparer.Ordinal);
        var topLevelInOrder = new List<VelaSymbol>();
        for (var i = 0; i < declarations.Count; i++)
        {
            var symbol = declarations[i];
            symbols[i] = symbol;
            nameSpans[i] = GetNameSpan(symbol, text);
            if (symbol.Container is { } container)
            {
                if (!members.TryGetValue(container, out var list))
                {
                    list = [];
                    members.Add(container, list);
                }

                list.Add(symbol);
            }
            else if (symbol.Scope is null && topLevel.TryAdd(symbol.Key, symbol))
            {
                // Text that has no resolved reference yet can only be looked up by its plain name.
                _ = topLevel.TryAdd(symbol.Name, symbol);
                topLevelInOrder.Add(symbol);
            }
        }

        Array.Sort(nameSpans, symbols, NameSpanComparer.Instance);
        return new SymbolIndex(nameSpans, symbols, members, topLevel, topLevelInOrder);
    }

    /// <summary>
    /// Returns the span of the declared name. The model records some declarations, such as <c>let</c> statements,
    /// with the span of the whole statement; the name is then the first whole-word occurrence inside it.
    /// </summary>
    public static TextSpan GetNameSpan(VelaSymbol symbol, string text)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        ArgumentNullException.ThrowIfNull(text);
        var span = symbol.Declaration;
        var name = symbol.Name;
        if (span.End > text.Length || span.Length == name.Length || name.Length == 0)
        {
            return span;
        }

        var declaration = text.AsSpan(span.Start, span.Length);
        var from = 0;
        while (from < declaration.Length)
        {
            var found = declaration[from..].IndexOf(name, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            var start = from + found;
            var end = start + name.Length;
            if ((start == 0 || !Identifiers.IsPart(declaration[start - 1]))
                && (end == declaration.Length || !Identifiers.IsPart(declaration[end])))
            {
                return new TextSpan(span.Start + start, name.Length);
            }

            from = start + 1;
        }

        return span;
    }

    /// <summary>Returns the declaration whose name span contains <paramref name="offset"/>.</summary>
    public bool TryFindDeclaration(int offset, out VelaSymbol symbol, out TextSpan nameSpan)
    {
        var low = 0;
        var high = _nameSpans.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var span = _nameSpans[middle];
            if (span.End <= offset)
            {
                low = middle + 1;
            }
            else if (span.Start > offset)
            {
                high = middle - 1;
            }
            else
            {
                symbol = _declarations[middle];
                nameSpan = span;
                return true;
            }
        }

        symbol = null!;
        nameSpan = default;
        return false;
    }

    /// <summary>Returns the fields, methods or enum members declared by <paramref name="container"/>.</summary>
    public IReadOnlyList<VelaSymbol> GetMembers(string container)
        => _members.TryGetValue(container, out var members) ? members : [];

    public IReadOnlyList<VelaSymbol> GetMembers(ReadOnlySpan<char> container)
        => _membersBySpan.TryGetValue(container, out var members) ? members : [];

    public VelaSymbol? FindTopLevel(ReadOnlySpan<char> name)
        => _topLevelBySpan.TryGetValue(name, out var symbol) ? symbol : null;

    public VelaSymbol? FindTopLevel(string name) => _topLevel.GetValueOrDefault(name);

    /// <summary>Returns the member <paramref name="name"/> of <paramref name="container"/>.</summary>
    public VelaSymbol? FindMember(string container, ReadOnlySpan<char> name)
    {
        var members = GetMembers(container);
        for (var i = 0; i < members.Count; i++)
        {
            if (name.SequenceEqual(members[i].Name))
            {
                return members[i];
            }
        }

        return null;
    }

    private sealed class NameSpanComparer : IComparer<TextSpan>
    {
        public static readonly NameSpanComparer Instance = new();

        public int Compare(TextSpan x, TextSpan y) => x.Start.CompareTo(y.Start);
    }
}
