using System.Diagnostics.CodeAnalysis;
using Vela.Backend.Semantics;
using Vela.Core.Source;

namespace Vela.LanguageServer;

/// <summary>A symbol occurrence in the current text.</summary>
internal readonly record struct Occurrence(TextSpan Span, bool IsDeclaration);

/// <summary>A completion candidate: label, LSP <c>CompletionItemKind</c> and optional detail.</summary>
internal readonly record struct CompletionEntry(string Label, int Kind, string? Detail);

/// <summary>Why a rename cannot happen at a position.</summary>
internal enum RenameRejection
{
    None,
    NoIdentifier,
    Keyword,
    SyntaxErrors,
    BuiltIn,
    Unresolved,
}

/// <summary>
/// Editor features computed from a <see cref="SemanticView"/>. Offsets are into the current text; the view maps them
/// to the model. Callers pass reusable buffers so a request allocates little beyond its response.
/// </summary>
internal static class LanguageFeatures
{
    private const int MaxMemberChain = 16;

    /// <summary>Finds the symbol used or declared at <paramref name="offset"/>, also when the offset is just past the name.</summary>
    public static bool TryFindSymbol(in SemanticView view, int offset, out VelaSymbol symbol, out TextSpan currentSpan)
    {
        if (view.HasModel)
        {
            if (TryFindSymbolAt(view, offset, out symbol, out currentSpan))
            {
                return true;
            }

            var text = view.Current.Text;
            if (offset > 0 && offset <= text.Length && Identifiers.IsPart(text[offset - 1])
                && TryFindSymbolAt(view, offset - 1, out symbol, out currentSpan))
            {
                return true;
            }

            // 'self' has no declaration of its own: it names the class or struct whose body contains it.
            if (Identifiers.TryGetWordAt(text, offset, out var start, out var end)
                && text.AsSpan(start, end - start).SequenceEqual("self")
                && view.Model.FindEnclosingType(view.Delta.ToOldClamped(start)) is { } enclosing)
            {
                symbol = enclosing;
                currentSpan = new TextSpan(start, end - start);
                return true;
            }
        }

        symbol = null!;
        currentSpan = default;
        return false;
    }

    /// <summary>
    /// Finds a built-in function named at <paramref name="offset"/> that no document symbol shadows, such as
    /// <c>print</c>. A name after '.' is a member, never a built-in.
    /// </summary>
    public static bool TryFindBuiltin(in SemanticView view, int offset, [NotNullWhen(true)] out VelaBuiltin? builtin, out TextSpan currentSpan)
    {
        var text = view.Current.Text;
        if (Identifiers.TryGetWordAt(text, offset, out var start, out var end)
            && (start == 0 || text[start - 1] != '.')
            && VelaBuiltins.TryGet(text.AsSpan(start, end - start), out builtin))
        {
            currentSpan = new TextSpan(start, end - start);
            return true;
        }

        builtin = null;
        currentSpan = default;
        return false;
    }

    public static string BuildHover(VelaBuiltin builtin)
    {
        ArgumentNullException.ThrowIfNull(builtin);
        return $"```vela\n{builtin.Signature}\n```\n\nbuilt-in function: {builtin.Summary}";
    }

    /// <summary>Returns the span of the symbol's declared name in the current text.</summary>
    public static bool TryGetDeclaration(in SemanticView view, VelaSymbol symbol, out TextSpan currentSpan)
        => view.Delta.TryToNew(SymbolIndex.GetNameSpan(symbol, view.ModelText), out currentSpan);

    public static string BuildHover(VelaSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var description = symbol.ContainerName is { } container
            ? $"{DescribeKind(symbol.Kind)} of `{container}`"
            : DescribeKind(symbol.Kind);
        if (symbol.Type is { IsUnknown: false } type)
        {
            var typeText = type.ToString();
            if (!symbol.Detail.Contains(typeText, StringComparison.Ordinal))
            {
                description = $"{description}, type `{typeText}`";
            }
        }

        var hover = $"```vela\n{symbol.Detail}\n```\n\n{description}";
        return string.IsNullOrWhiteSpace(symbol.Documentation) ? hover : $"{hover}\n\n{symbol.Documentation}";
    }

    /// <summary>Collects the uses of <paramref name="symbol"/> (and its declaration) in source order, without duplicates.</summary>
    public static void CollectOccurrences(in SemanticView view, VelaSymbol symbol, bool includeDeclaration, List<Occurrence> results)
    {
        results.Clear();
        if (includeDeclaration && TryGetDeclaration(view, symbol, out var declaration))
        {
            results.Add(new Occurrence(declaration, IsDeclaration: true));
        }

        var references = view.Model.References;
        for (var i = 0; i < references.Count; i++)
        {
            var reference = references[i];
            if (ReferenceEquals(reference.Symbol, symbol) && view.Delta.TryToNew(reference.Span, out var span))
            {
                results.Add(new Occurrence(span, IsDeclaration: false));
            }
        }

        results.Sort(static (left, right) => left.Span.Start.CompareTo(right.Span.Start));
        var kept = 0;
        for (var i = 0; i < results.Count; i++)
        {
            var occurrence = results[i];
            if (kept > 0 && results[kept - 1].Span == occurrence.Span)
            {
                results[kept - 1] = results[kept - 1] with { IsDeclaration = results[kept - 1].IsDeclaration || occurrence.IsDeclaration };
                continue;
            }

            results[kept++] = occurrence;
        }

        results.RemoveRange(kept, results.Count - kept);
    }

    /// <summary>Returns the LSP <c>DocumentHighlightKind</c> of an occurrence: Text 1, Read 2 or Write 3.</summary>
    public static int GetHighlightKind(string text, VelaSymbol symbol, Occurrence occurrence)
    {
        var isVariable = symbol.Kind is VelaSymbolKind.Local or VelaSymbolKind.Parameter or VelaSymbolKind.Constant or VelaSymbolKind.Field;
        if (occurrence.IsDeclaration)
        {
            return isVariable ? 3 : 1;
        }

        return isVariable && IsAssignmentTarget(text, occurrence.Span) ? 3 : 2;
    }

    /// <summary>
    /// Collects completions at <paramref name="offset"/>: the members of the receiver after <c>identifier.</c>, or
    /// keywords plus the symbols in scope. Works on a stale model while the current text does not parse.
    /// </summary>
    public static void CollectCompletions(
        in SemanticView view,
        int offset,
        List<CompletionEntry> items,
        Dictionary<string, int> itemByName)
    {
        items.Clear();
        itemByName.Clear();
        var text = view.Current.Text;
        offset = Math.Clamp(offset, 0, text.Length);
        var wordStart = offset;
        while (wordStart > 0 && Identifiers.IsPart(text[wordStart - 1]))
        {
            wordStart--;
        }

        if (wordStart > 0 && text[wordStart - 1] == '.')
        {
            if (view.HasModel)
            {
                CollectMemberCompletions(view, text, wordStart - 1, items);
            }

            return;
        }

        foreach (var keyword in Identifiers.CompletionKeywords)
        {
            items.Add(new CompletionEntry(keyword, CompletionItemKinds.Keyword, null));
        }

        // Before the document's symbols, so a declaration with the same name replaces the built-in entry.
        var builtins = VelaBuiltins.All;
        for (var i = 0; i < builtins.Count; i++)
        {
            itemByName[builtins[i].Name] = items.Count;
            items.Add(new CompletionEntry(builtins[i].Name, CompletionItemKinds.Function, builtins[i].Signature));
        }

        if (!view.HasModel)
        {
            return;
        }

        // Later declarations shadow earlier ones with the same name (locals are declared after top-level symbols).
        foreach (var symbol in view.Model.GetVisibleSymbols(view.Delta.ToOldClamped(wordStart)))
        {
            var entry = new CompletionEntry(symbol.Name, CompletionItemKinds.From(symbol.Kind), symbol.Detail);
            if (itemByName.TryGetValue(symbol.Name, out var index))
            {
                items[index] = entry;
            }
            else
            {
                itemByName.Add(symbol.Name, items.Count);
                items.Add(entry);
            }
        }
    }

    /// <summary>Checks whether the identifier at <paramref name="offset"/> can be renamed.</summary>
    public static RenameRejection PrepareRename(in SemanticView view, int offset, out VelaSymbol symbol, out TextSpan span)
    {
        symbol = null!;
        span = default;
        var text = view.Current.Text;
        if (!Identifiers.TryGetWordAt(text, offset, out var start, out var end))
        {
            return RenameRejection.NoIdentifier;
        }

        if (Identifiers.IsReserved(text.AsSpan(start, end - start)))
        {
            return RenameRejection.Keyword;
        }

        // A stale model could miss uses typed since the last successful parse, so rename needs an exact one.
        if (!view.IsExact)
        {
            return RenameRejection.SyntaxErrors;
        }

        if (!TryFindSymbol(view, start, out symbol, out span) || !text.AsSpan(span.Start, span.Length).SequenceEqual(symbol.Name))
        {
            return VelaBuiltins.TryGet(text.AsSpan(start, end - start), out _) ? RenameRejection.BuiltIn : RenameRejection.Unresolved;
        }

        return RenameRejection.None;
    }

    /// <summary>Collects the spans a rename rewrites: the declaration and every use whose text is the old name.</summary>
    public static void CollectRenameSpans(in SemanticView view, VelaSymbol symbol, List<Occurrence> results)
    {
        CollectOccurrences(view, symbol, includeDeclaration: true, results);
        var text = view.Current.Text;
        var kept = 0;
        for (var i = 0; i < results.Count; i++)
        {
            var occurrence = results[i];
            if (text.AsSpan(occurrence.Span.Start, occurrence.Span.Length).SequenceEqual(symbol.Name))
            {
                results[kept++] = occurrence;
            }
        }

        results.RemoveRange(kept, results.Count - kept);
    }

    public static string DescribeKind(VelaSymbolKind kind) => kind switch
    {
        VelaSymbolKind.Local => "local",
        VelaSymbolKind.Parameter => "parameter",
        VelaSymbolKind.Constant => "constant",
        VelaSymbolKind.Function => "function",
        VelaSymbolKind.Record => "record",
        VelaSymbolKind.Class => "class",
        VelaSymbolKind.Struct => "struct",
        VelaSymbolKind.Interface => "interface",
        VelaSymbolKind.Enum => "enum",
        VelaSymbolKind.EnumMember => "enum member",
        VelaSymbolKind.Field => "field",
        VelaSymbolKind.Method => "method",
        _ => "symbol",
    };

    /// <summary>Maps a symbol kind to an LSP <c>SymbolKind</c>.</summary>
    public static int ToSymbolKind(VelaSymbolKind kind) => kind switch
    {
        VelaSymbolKind.Class => 5,
        VelaSymbolKind.Method => 6,
        VelaSymbolKind.Field => 8,
        VelaSymbolKind.Enum => 10,
        VelaSymbolKind.Interface => 11,
        VelaSymbolKind.Function => 12,
        VelaSymbolKind.Constant => 14,
        VelaSymbolKind.EnumMember => 22,
        VelaSymbolKind.Record or VelaSymbolKind.Struct => 23,
        _ => 13,
    };

    private static bool TryFindSymbolAt(in SemanticView view, int offset, out VelaSymbol symbol, out TextSpan currentSpan)
    {
        var modelOffset = offset < view.Current.Length ? view.Delta.ToOld(offset) : -1;
        if (modelOffset >= 0)
        {
            TextSpan modelSpan;
            if (view.Model.FindReference(modelOffset) is { } reference)
            {
                symbol = reference.Symbol;
                modelSpan = reference.Span;
            }
            else if (!view.Index.TryFindDeclaration(modelOffset, out symbol, out modelSpan))
            {
                currentSpan = default;
                return false;
            }

            // The symbol only counts when its name is intact in the current text.
            if (view.Delta.TryToNew(modelSpan, out currentSpan))
            {
                return true;
            }
        }

        symbol = null!;
        currentSpan = default;
        return false;
    }

    private static void CollectMemberCompletions(in SemanticView view, string text, int dot, List<CompletionEntry> items)
    {
        // Walk back over a dotted chain such as "self.origin." and record each identifier, innermost first.
        Span<Range> chain = stackalloc Range[MaxMemberChain];
        var count = 0;
        var end = dot;
        while (true)
        {
            var start = end;
            while (start > 0 && Identifiers.IsPart(text[start - 1]))
            {
                start--;
            }

            // Calls, indexers and literals ("f().", "a[0].", "1.") are not resolved.
            if (start == end || !Identifiers.IsStart(text[start]) || count == MaxMemberChain)
            {
                return;
            }

            chain[count++] = new Range(start, end);
            if (start == 0 || text[start - 1] != '.')
            {
                break;
            }

            end = start - 1;
        }

        var container = ResolveReceiverType(view, text, chain[count - 1]);
        for (var i = count - 2; i >= 0 && container is not null; i--)
        {
            var member = view.Index.FindMember(container, text.AsSpan()[chain[i]]);
            container = member is null ? null : GetTypeContainer(view.Index, member);
        }

        if (container is null)
        {
            return;
        }

        var members = view.Index.GetMembers(container);
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            items.Add(new CompletionEntry(member.Name, CompletionItemKinds.From(member.Kind), member.Detail));
        }
    }

    /// <summary>Returns the declared type whose members follow <c>root.</c>, or null.</summary>
    private static string? ResolveReceiverType(in SemanticView view, string text, Range root)
    {
        var name = text.AsSpan()[root];
        var (rootStart, _) = root.GetOffsetAndLength(text.Length);
        if (name.SequenceEqual("self"))
        {
            return FindEnclosingType(view, view.Delta.ToOldClamped(rootStart));
        }

        if (ResolveName(view, name, rootStart) is not { } symbol)
        {
            return null;
        }

        return symbol.Kind switch
        {
            VelaSymbolKind.Enum => symbol.Key,
            VelaSymbolKind.Record or VelaSymbolKind.Class or VelaSymbolKind.Struct or VelaSymbolKind.Interface => null,
            _ => GetTypeContainer(view.Index, symbol),
        };
    }

    /// <summary>Resolves a name as it is used at <paramref name="currentStart"/>: the reference there, else the
    /// innermost binding in scope, else a top-level declaration.</summary>
    private static VelaSymbol? ResolveName(in SemanticView view, ReadOnlySpan<char> name, int currentStart)
    {
        var modelStart = view.Delta.ToOld(currentStart);
        if (modelStart >= 0 && view.Model.FindReference(modelStart) is { } reference && name.SequenceEqual(reference.Symbol.Name))
        {
            return reference.Symbol;
        }

        VelaSymbol? innermost = null;
        foreach (var symbol in view.Model.GetVisibleSymbols(view.Delta.ToOldClamped(currentStart)))
        {
            if (symbol.Scope is not null
                && name.SequenceEqual(symbol.Name)
                && (innermost is null || symbol.Declaration.Start > innermost.Declaration.Start))
            {
                innermost = symbol;
            }
        }

        return innermost ?? view.Index.FindTopLevel(name);
    }

    /// <summary>
    /// The class or struct whose declaration contains <paramref name="modelOffset"/> is the one <c>self</c> names; without
    /// declaration extents, the one declared last before the offset.
    /// </summary>
    private static string? FindEnclosingType(in SemanticView view, int modelOffset)
    {
        if (view.Model.FindEnclosingType(modelOffset) is { } containing)
        {
            return containing.Key;
        }

        string? enclosing = null;
        var topLevel = view.Index.TopLevel;
        for (var i = 0; i < topLevel.Count; i++)
        {
            var symbol = topLevel[i];
            if (symbol.Kind is VelaSymbolKind.Class or VelaSymbolKind.Struct && symbol.Declaration.Start < modelOffset)
            {
                enclosing = symbol.Key;
            }
        }

        return enclosing;
    }

    /// <summary>Returns the name of the declared record, class, struct, interface or enum that types <paramref name="symbol"/>.</summary>
    private static string? GetTypeContainer(SymbolIndex index, VelaSymbol symbol)
    {
        var typeName = symbol.Type is { IsUnknown: false } type
            ? type.Name.AsSpan()
            : symbol.Kind is VelaSymbolKind.Field or VelaSymbolKind.Constant or VelaSymbolKind.Local or VelaSymbolKind.Parameter
                ? ParseDeclaredType(symbol.Detail)
                : default;
        if (typeName.IsEmpty)
        {
            return null;
        }

        var target = index.FindTopLevel(typeName);
        return target?.Kind is VelaSymbolKind.Record or VelaSymbolKind.Class or VelaSymbolKind.Struct or VelaSymbolKind.Interface or VelaSymbolKind.Enum
            ? target.Key
            : null;
    }

    /// <summary>Reads the plain type name after the first ':' of a detail such as <c>x: Point</c>.</summary>
    private static ReadOnlySpan<char> ParseDeclaredType(string detail)
    {
        var colon = detail.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return default;
        }

        var rest = detail.AsSpan(colon + 1).TrimStart();
        var length = 0;
        while (length < rest.Length && Identifiers.IsPart(rest[length]))
        {
            length++;
        }

        // Optional and generic types ("Point?", "List<Point>") do not expose the members of their head type.
        if (length == 0 || (length < rest.Length && rest[length] is '?' or '<'))
        {
            return default;
        }

        return rest[..length];
    }

    private static bool IsAssignmentTarget(string text, TextSpan span)
    {
        var index = span.End;
        while (index < text.Length && text[index] is ' ' or '\t')
        {
            index++;
        }

        if (index >= text.Length)
        {
            return false;
        }

        var next = index + 1 < text.Length ? text[index + 1] : '\0';
        return text[index] switch
        {
            '=' => next is not ('=' or '>'),
            '+' or '-' or '*' or '/' or '%' => next == '=',
            _ => false,
        };
    }
}

/// <summary>LSP <c>CompletionItemKind</c> values.</summary>
internal static class CompletionItemKinds
{
    public const int Method = 2;
    public const int Function = 3;
    public const int Field = 5;
    public const int Variable = 6;
    public const int Class = 7;
    public const int Interface = 8;
    public const int Enum = 13;
    public const int Keyword = 14;
    public const int EnumMember = 20;
    public const int Constant = 21;
    public const int Struct = 22;

    public static int From(VelaSymbolKind kind) => kind switch
    {
        VelaSymbolKind.Local or VelaSymbolKind.Parameter => Variable,
        VelaSymbolKind.Constant => Constant,
        VelaSymbolKind.Function => Function,
        VelaSymbolKind.Record or VelaSymbolKind.Struct => Struct,
        VelaSymbolKind.Class => Class,
        VelaSymbolKind.Interface => Interface,
        VelaSymbolKind.Enum => Enum,
        VelaSymbolKind.EnumMember => EnumMember,
        VelaSymbolKind.Field => Field,
        VelaSymbolKind.Method => Method,
        _ => Variable,
    };
}
