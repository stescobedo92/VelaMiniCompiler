using Vela.Core.Lexing;
using Vela.Core.Parsing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Reuses parsed units and independent, side-effect-free function bodies for one watch session.</summary>
public sealed class VelaSyntaxCache
{
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<FunctionDeclarationSyntax, string> _bodies = new(ReferenceEqualityComparer.Instance);

    /// <summary>Number of function bodies reused in the last emission.</summary>
    public int ReusedFunctions { get; private set; }

    internal ParseResult? Find(SourceText source, int start, string? package) =>
        _entries.TryGetValue(source.FilePath, out var entry) && entry.Start == start && entry.Text == source.Text &&
        entry.Package == package ? entry.Result : null;

    internal void Remember(SourceText source, int start, string? package, ParseResult result) =>
        _entries[source.FilePath] = new Entry(source.Text, start, package, result);

    internal void Replace(VelaSyntaxCache next)
    {
        ReusedFunctions = 0;
        if (_bodies.Count != 0)
        {
            Invalidate(next._entries);
        }

        _entries = next._entries;
    }

    private void Invalidate(Dictionary<string, Entry> next)
    {
        // Over-approximate the dependency graph by identifier. Shadowing may cause extra work but
        // cannot hide a changed declaration. Changes to global imports, types or constants rebind all.
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var names = new Queue<string>();
        foreach (var file in _entries.Keys.Union(next.Keys, StringComparer.Ordinal))
        {
            var old = _entries.GetValueOrDefault(file);
            var current = next.GetValueOrDefault(file);
            if (ReferenceEquals(old?.Result, current?.Result))
            {
                continue;
            }

            affected.Add(file);
            foreach (var entry in new[] { old, current })
            {
                if (entry is null)
                {
                    continue;
                }

                foreach (var member in entry.Result.Root.Members)
                {
                    if (member is FunctionDeclarationSyntax function)
                    {
                        names.Enqueue(function.Identifier.Text);
                    }
                    else if (member is not IncludeDirectiveSyntax { IsModule: true })
                    {
                        _bodies.Clear();
                        return;
                    }
                }
            }
        }

        if (affected.Count == 0)
        {
            return;
        }

        var readers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (file, entry) in _entries)
        {
            if (affected.Contains(file))
            {
                continue;
            }

            foreach (var name in entry.Result.Lex!.Tokens.Where(t => t.Kind == TokenKind.Identifier)
                .Select(t => t.Text).Distinct(StringComparer.Ordinal))
            {
                if (!readers.TryGetValue(name, out var files))
                {
                    readers[name] = files = [];
                }

                files.Add(file);
            }
        }

        while (names.TryDequeue(out var name))
        {
            if (readers.Remove(name, out var files))
            {
                foreach (var file in files.Where(affected.Add))
                {
                    foreach (var function in _entries[file].Result.Root.Members.OfType<FunctionDeclarationSyntax>())
                    {
                        names.Enqueue(function.Identifier.Text);
                    }
                }
            }
        }

        foreach (var file in affected)
        {
            if (_entries.TryGetValue(file, out var entry))
            {
                foreach (var function in entry.Result.Root.Members.OfType<FunctionDeclarationSyntax>())
                {
                    _bodies.Remove(function);
                }
            }
        }
    }

    internal bool TryReuse(FunctionDeclarationSyntax function, out string? code)
    {
        if (!_bodies.TryGetValue(function, out code))
        {
            return false;
        }

        ReusedFunctions++;
        return true;
    }

    internal void Save(FunctionDeclarationSyntax function, string code) => _bodies[function] = code;

    private sealed record Entry(string Text, int Start, string? Package, ParseResult Result);
}
