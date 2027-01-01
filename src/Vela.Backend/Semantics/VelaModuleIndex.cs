using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>Resolves file-local imports and checks declaration access before generating C#.</summary>
/// <param name="reservedType">Whether Vela itself gives a meaning to the name of a type.</param>
/// <param name="hostType">Whether the generated C# uses the name for something else, so a declaration needs its own key.</param>
internal sealed class VelaModuleIndex(
    Func<TextSpan, TextLocation> location, Func<TextSpan, string?>? package, DiagnosticBag diagnostics,
    Func<string, bool> reservedType, Func<string, bool> hostType)
{
    private readonly Dictionary<string, string> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<(string File, string Alias), string> _aliases = [];
    private readonly Dictionary<string, NamedDeclaration> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NamedDeclaration> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declaration> _functions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<(string File, string Module)> _imports = [];

    // Where the message about each use is, to report it once.
    private readonly Dictionary<TextSpan, int> _reported = [];
    private bool _reusesReservedType;

    private sealed record Declaration(string File, string? Package, string? Module, string? Visibility);

    /// <summary>
    /// A type or constant. Declarations of the same name in other modules are chained, so the usual case of a
    /// unique name costs one lookup and keeps its source name as its key.
    /// </summary>
    private sealed class NamedDeclaration(string name, Declaration declaration)
    {
        public Declaration Declaration { get; } = declaration;
        public string Key { get; set; } = name;
        public NamedDeclaration? Next { get; set; }
    }

    public void Bind(CompilationUnitSyntax root)
    {
        var directives = root.Members.OfType<IncludeDirectiveSyntax>().ToArray();
        foreach (var directive in directives.Where(static d => d.IsModule))
        {
            var file = location(directive.Span).FilePath;
            var name = directive.PackageName;
            if (directive.Alias is not null || name is "vela" || name.StartsWith("vela.", StringComparison.Ordinal)
                || !_modules.TryAdd(file, name))
            {
                diagnostics.ReportError("VEL3040", directive.Span, "Declare one module per file without an alias. The 'vela' namespace is reserved.");
                continue;
            }

            _names.Add(name);
        }

        BindImports(directives);

        HashSet<string>? namedLikeAMember = null;
        foreach (var member in root.Members)
        {
            var identifier = member switch
            {
                FunctionDeclarationSyntax function => function.Identifier,
                RecordDeclarationSyntax record => record.Identifier,
                ObjectDeclarationSyntax obj => obj.Identifier,
                ConstStatementSyntax constant => constant.Identifier,
                EnumDeclarationSyntax enumeration => enumeration.Identifier,
                _ => null
            };
            if (identifier is null)
            {
                continue;
            }

            var file = location(identifier.Span).FilePath;
            var module = _modules.GetValueOrDefault(file);
            var declaration = new Declaration(file, package?.Invoke(identifier.Span), module, member.Visibility?.Text);
            if (member is FunctionDeclarationSyntax)
            {
                _functions.TryAdd(Key(module, identifier.Text), declaration);
            }
            else
            {
                AddNamed(member is ConstStatementSyntax ? _constants : _types, identifier.Text, declaration);
                if (DeclaredMembers.HasNameOfType(member, identifier.Text))
                {
                    _ = (namedLikeAMember ??= new(StringComparer.Ordinal)).Add(identifier.Text);
                }
            }
        }

        _reusesReservedType = _types.Keys.Any(reservedType);
        QualifyKeys(_types, 't', name => reservedType(name) || hostType(name) || namedLikeAMember?.Contains(name) == true);
        QualifyKeys(_constants, 'c', static _ => false);
    }

    private static void AddNamed(Dictionary<string, NamedDeclaration> table, string name, Declaration declaration)
    {
        if (table.TryAdd(name, new NamedDeclaration(name, declaration)))
        {
            return;
        }

        // A repeated name in one module keeps the first declaration; the emitter reports the duplicate.
        var last = table[name];
        while (last.Declaration.Module != declaration.Module)
        {
            if (last.Next is null)
            {
                last.Next = new NamedDeclaration(name, declaration);
                return;
            }

            last = last.Next;
        }
    }

    /// <summary>
    /// Gives each declaration of a repeated name, or of a name that is taken in the generated C#, its own key. Other
    /// unique names, and repeated names in files without a module, keep theirs.
    /// </summary>
    private static void QualifyKeys(Dictionary<string, NamedDeclaration> table, char kind, Func<string, bool> reserved)
    {
        foreach (var (name, first) in table)
        {
            var isReserved = reserved(name);
            for (var item = first.Next is null && !isReserved ? null : first; item is not null; item = item.Next)
            {
                if (item.Declaration.Module is { } module)
                {
                    item.Key = Mangle(kind, module, name);
                }
                else if (isReserved)
                {
                    item.Key = Mangle(kind, string.Empty, name);
                }
            }
        }
    }

    private void BindImports(IncludeDirectiveSyntax[] directives)
    {
        var graph = new Dictionary<string, List<IncludeDirectiveSyntax>>(StringComparer.Ordinal);
        var reserved = new HashSet<string>(directives.Where(d => !Handles(d))
            .Select(static d => d.Alias?.Text ?? d.PackageSegments[^1].Text), StringComparer.Ordinal);
        foreach (var import in directives.Where(d => !d.IsModule && Handles(d)))
        {
            var file = location(import.Span).FilePath;
            var alias = import.Alias?.Text ?? import.PackageSegments[^1].Text;
            if (reserved.Contains(alias) || !_aliases.TryAdd((file, alias), import.PackageName))
            {
                diagnostics.ReportError("VEL3041", import.Span, $"Duplicate module alias '{alias}'.");
            }

            _imports.Add((file, import.PackageName));
            if (_modules.TryGetValue(file, out var source))
            {
                if (!graph.TryGetValue(source, out var edges))
                {
                    graph[source] = edges = [];
                }

                edges.Add(import);
            }
        }

        // Remove nodes with no incoming edges. Any remaining edge belongs to a cycle or depends on one.
        var incoming = _names.ToDictionary(static name => name, static _ => 0, StringComparer.Ordinal);
        foreach (var edge in graph.Values.SelectMany(static edges => edges))
        {
            incoming[edge.PackageName]++;
        }

        var ready = new Queue<string>(_names.Where(name => incoming[name] == 0));
        while (ready.TryDequeue(out var name))
        {
            if (!graph.TryGetValue(name, out var edges))
            {
                continue;
            }

            foreach (var edge in edges)
            {
                if (--incoming[edge.PackageName] == 0)
                {
                    ready.Enqueue(edge.PackageName);
                }
            }
        }

        if (incoming.Any(static pair => pair.Value > 0))
        {
            var remaining = graph.Where(pair => incoming[pair.Key] > 0)
                .SelectMany(static pair => pair.Value).First(edge => incoming[edge.PackageName] > 0);
            diagnostics.ReportError("VEL3042", remaining.Span, "Cyclic module imports.", "Move shared declarations to an independent module.");
        }
    }

    public bool Handles(IncludeDirectiveSyntax directive) => directive.IsModule || _names.Contains(directive.PackageName);

    public string? ResolveAlias(SyntaxToken alias) => _aliases.GetValueOrDefault((location(alias.Span).FilePath, alias.Text));

    public string FunctionKey(SyntaxToken identifier) =>
        Key(_modules.GetValueOrDefault(location(identifier.Span).FilePath), identifier.Text);

    public string Key(string? module, string name) =>
        name == "main" ? name
        : module is not null ? Mangle('m', module, name)
        : name == "Main" || hostType(name) ? Mangle('m', string.Empty, name)
        : name;

    private static string Mangle(char kind, string module, string name) =>
        $"__{kind}{module.Length}_{module.Replace("_", "_u", StringComparison.Ordinal).Replace(".", "_d", StringComparison.Ordinal)}_{name}";

    /// <summary>Returns the key of the type named by a declaration or an unqualified use, or its text when unknown.</summary>
    public string TypeKey(SyntaxToken name) => Resolve(_types, name)?.Key ?? name.Text;

    /// <summary>
    /// Like <see cref="TypeKey(SyntaxToken)"/>, but a name that two imports declare is not an error and returns its text. For
    /// a name that can mean something else, such as a variable or a generic parameter.
    /// </summary>
    public string TypeKeyIfClear(SyntaxToken name) => Resolve(_types, name, isRequired: false)?.Key ?? name.Text;

    /// <summary>
    /// Returns the key of a type that reuses a built-in name and is declared in the module of the file that uses it,
    /// or null. Elsewhere the plain name keeps its built-in meaning.
    /// </summary>
    public string? ShadowingTypeKey(SyntaxToken name) =>
        _reusesReservedType && reservedType(name.Text)
            ? Find(_types, _modules.GetValueOrDefault(location(name.Span).FilePath), name.Text)?.Key
            : null;

    /// <summary>Returns the key of the constant named by a declaration or an unqualified use, or its text when unknown.</summary>
    public string ConstantKey(SyntaxToken name) => Resolve(_constants, name)?.Key ?? name.Text;

    /// <summary>Returns the key of <paramref name="name"/> in <paramref name="module"/>, or null when it is not declared there.</summary>
    public string? TypeKey(string module, SyntaxToken name) => Find(_types, module, name.Text)?.Key;

    /// <summary>Returns the key of a constant declared by <paramref name="module"/>, or null.</summary>
    public string? ConstantKey(string module, SyntaxToken name) => Find(_constants, module, name.Text)?.Key;

    /// <summary>Returns the key of the type that <c>Type(...)</c> or <c>alias.Type(...)</c> would construct, or null.</summary>
    public string? ConstructorKey(ExpressionSyntax callee) => callee switch
    {
        NameExpressionSyntax name => TypeKey(name.Identifier),
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } member when ResolveAlias(alias.Identifier) is { } module =>
            TypeKey(module, member.Member),
        _ => null
    };

    /// <summary>Returns <c>module.Name</c> for a type whose name has another meaning in Vela, otherwise its name.</summary>
    public string DisplayName(SyntaxToken declaration) =>
        (_types.GetValueOrDefault(declaration.Text)?.Next is not null || reservedType(declaration.Text))
            && _modules.TryGetValue(location(declaration.Span).FilePath, out var module)
            ? $"{module}.{declaration.Text}"
            : declaration.Text;

    private static NamedDeclaration? Find(Dictionary<string, NamedDeclaration> table, string? module, string name)
    {
        var item = table.GetValueOrDefault(name);
        while (item is not null && item.Declaration.Module != module)
        {
            item = item.Next;
        }

        return item;
    }

    /// <summary>
    /// Resolves an unqualified name: its own module first, then the accessible imported modules, then files
    /// without a module. Two accessible imports are ambiguous. Otherwise any declaration is returned so that the
    /// access check can explain which import or modifier is missing.
    /// </summary>
    private NamedDeclaration? Resolve(Dictionary<string, NamedDeclaration> table, SyntaxToken name, bool isRequired = true)
    {
        if (!table.TryGetValue(name.Text, out var first) || first.Next is null)
        {
            return first;
        }

        var file = location(name.Span).FilePath;
        if (Find(table, _modules.GetValueOrDefault(file), name.Text) is { } own)
        {
            return own;
        }

        NamedDeclaration? found = null;
        for (var item = first; item is not null; item = item.Next)
        {
            if (item.Declaration.Module is not { } module || !_imports.Contains((file, module)) || IsRestricted(name, file, item.Declaration))
            {
                continue;
            }

            if (found is not null)
            {
                if (!isRequired)
                {
                    return null;
                }

                ReportAmbiguous(table, name, file);
                return found;
            }

            found = item;
        }

        return found ?? Find(table, null, name.Text) ?? first;
    }

    private void ReportAmbiguous(Dictionary<string, NamedDeclaration> table, SyntaxToken name, string file)
    {
        if (IsReported(name))
        {
            return;
        }

        var options = new List<string>();
        foreach (var ((importer, alias), module) in _aliases)
        {
            if (importer == file && Find(table, module, name.Text) is { } item && !IsRestricted(name, file, item.Declaration))
            {
                options.Add($"'{alias}.{name.Text}'");
            }
        }

        options.Sort(StringComparer.Ordinal);
        Report("VEL3050", name, $"'{name.Text}' is declared by several imported modules.", $"Use {string.Join(" or ", options)}.");
    }

    public void CheckFunction(SyntaxToken use, string key)
    {
        if (_functions.TryGetValue(key, out var declaration))
        {
            CheckAccess(use, declaration);
        }
    }

    public void CheckType(SyntaxToken use, string key) => CheckNamed(_types, use, key);

    public void CheckConstant(SyntaxToken use, string key) => CheckNamed(_constants, use, key);

    private void CheckNamed(Dictionary<string, NamedDeclaration> table, SyntaxToken use, string key)
    {
        for (var item = table.GetValueOrDefault(use.Text); item is not null; item = item.Next)
        {
            if (item.Key == key)
            {
                CheckAccess(use, item.Declaration);
                return;
            }
        }
    }

    public void CheckMember(SyntaxToken use, SyntaxToken? visibility, VelaType owner, string? caller)
    {
        if (visibility is null || visibility.Text == "public")
        {
            return;
        }

        var allowed = visibility.Text == "private" ? caller == owner.Name : package?.Invoke(use.Span) == package?.Invoke(visibility.Span);
        if (!allowed && !IsReported(use))
        {
            Report("VEL3043", use, $"'{owner.DisplayName}.{use.Text}' is {visibility.Text}.");
        }
    }

    /// <summary>Whether there is a message about a use. The emitter forgets the messages of the code that it gives up.</summary>
    private bool IsReported(SyntaxToken use) =>
        _reported.TryGetValue(use.Span, out var position) && position < diagnostics.Items.Count && diagnostics.Items[position].Span == use.Span;

    private void Report(string code, SyntaxToken use, string message, string? help = null)
    {
        _reported[use.Span] = diagnostics.Items.Count;
        diagnostics.ReportError(code, use.Span, message, help);
    }

    private void CheckAccess(SyntaxToken use, Declaration declaration)
    {
        var file = location(use.Span).FilePath;
        if (file == declaration.File)
        {
            return;
        }

        var imported = declaration.Module is null || _modules.GetValueOrDefault(file) == declaration.Module
            || _imports.Contains((file, declaration.Module));
        var restricted = IsRestricted(use, file, declaration);
        if ((!imported || restricted) && !IsReported(use))
        {
            Report("VEL3043", use, $"'{use.Text}' is not accessible from this file.",
                restricted ? "Check the declaration's visibility." : $"Import '{declaration.Module}' into this file.");
        }
    }

    private bool IsRestricted(SyntaxToken use, string file, Declaration declaration) => file != declaration.File
        && (declaration.Visibility == "private"
            || (declaration.Visibility == "internal" || (declaration.Module is not null && declaration.Visibility != "public"))
                && declaration.Package != package?.Invoke(use.Span));
}
