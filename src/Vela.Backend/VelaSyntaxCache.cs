using Vela.Core.Parsing;
using Vela.Core.Source;

namespace Vela.Backend;

/// <summary>Reuses immutable syntax for one watch session. Symbols are always rebound.</summary>
public sealed class VelaSyntaxCache
{
    // Keep only the last compilation. An offset change invalidates all absolute spans in that unit.
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    internal ParseResult? Find(SourceText source, int start) =>
        _entries.TryGetValue(source.FilePath, out var entry) && entry.Start == start && entry.Text == source.Text
            ? entry.Result : null;

    internal void Remember(SourceText source, int start, ParseResult result) =>
        _entries[source.FilePath] = new Entry(source.Text, start, result);

    internal void Replace(VelaSyntaxCache next) => _entries = next._entries;

    private sealed record Entry(string Text, int Start, ParseResult Result);
}
