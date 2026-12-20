using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>Resolves file-local imports and checks declaration access before generating C#.</summary>
internal sealed class VelaModuleIndex(
    Func<TextSpan, TextLocation> location, Func<TextSpan, string?>? package, DiagnosticBag diagnostics)
{
    private readonly Dictionary<string, string> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<(string File, string Alias), string> _aliases = [];
    private readonly Dictionary<string, Declaration> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declaration> _functions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<(string File, string Module)> _imports = [];
    private readonly HashSet<TextSpan> _reported = [];

    private sealed record Declaration(string File, string? Package, string? Module, string? Visibility);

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
                _types.TryAdd(identifier.Text, declaration);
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

    public static string Key(string? module, string name) =>
        module is null || name == "main" ? name : $"__m{module.Length}_{module.Replace("_", "_u", StringComparison.Ordinal).Replace(".", "_d", StringComparison.Ordinal)}_{name}";

    public void CheckFunction(SyntaxToken use, string key)
    {
        if (_functions.TryGetValue(key, out var declaration))
        {
            CheckAccess(use, declaration);
        }
    }

    public void CheckType(SyntaxToken use)
    {
        if (_types.TryGetValue(use.Text, out var declaration))
        {
            CheckAccess(use, declaration);
        }
    }

    public void CheckMember(SyntaxToken use, SyntaxToken? visibility, string owner, string? caller)
    {
        if (visibility is null || visibility.Text == "public")
        {
            return;
        }

        var allowed = visibility.Text == "private" ? caller == owner : package?.Invoke(use.Span) == package?.Invoke(visibility.Span);
        if (!allowed && _reported.Add(use.Span))
        {
            diagnostics.ReportError("VEL3043", use.Span, $"'{owner}.{use.Text}' is {visibility.Text}.");
        }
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
        var restricted = declaration.Visibility == "private"
            || (declaration.Visibility == "internal" || (declaration.Module is not null && declaration.Visibility != "public"))
                && declaration.Package != package?.Invoke(use.Span);
        if ((!imported || restricted) && _reported.Add(use.Span))
        {
            diagnostics.ReportError("VEL3043", use.Span, $"'{use.Text}' is not accessible from this file.",
                restricted ? "Check the declaration's visibility." : $"Import '{declaration.Module}' into this file.");
        }
    }
}
