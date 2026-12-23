using System.Text;

namespace Vela.Registry.Server;

/// <summary>Translates the query language (free text, <c>id:</c>, <c>tag:</c>, <c>owner:</c>, <c>author:</c>) into indexed SQL.</summary>
internal sealed class SearchFilter
{
    private const int MaxTerms = 8;
    private readonly List<(string Name, object? Value)> _parameters = [];
    private readonly StringBuilder _where = new();
    private string? _ranking;
    private string? _exactName;

    private SearchFilter()
    {
    }

    /// <summary>Gets the condition over <c>packages p</c>.</summary>
    public string Where => _where.ToString();

    public (string Name, object? Value)[] Parameters => [.. _parameters];

    /// <summary>Returns the filter, or <see langword="null"/> when the query cannot match anything.</summary>
    public static SearchFilter? Create(string? query, string? kind, string? target, bool prerelease)
    {
        var filter = new SearchFilter();
        filter._where.Append(prerelease ? "p.latest_id IS NOT NULL" : "p.stable_id IS NOT NULL");
        if (!string.IsNullOrWhiteSpace(kind))
        {
            filter.And("p.kind = {0}", kind.Trim().ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(target))
        {
            filter.And(
                "(EXISTS (SELECT 1 FROM package_targets t WHERE t.package_id = p.id AND t.target = {0}) "
                + "OR NOT EXISTS (SELECT 1 FROM package_targets t WHERE t.package_id = p.id))",
                target.Trim().ToLowerInvariant());
        }

        var words = new List<string>();
        foreach (var (field, value) in Split(query).Take(MaxTerms))
        {
            var lower = value.ToLowerInvariant();
            switch (field)
            {
                case "id":
                    filter.And(lower.Length >= 3
                        ? "p.id IN (SELECT rowid FROM package_names WHERE package_names MATCH {0})"
                        : "instr(p.name, {0}) > 0", lower.Length >= 3 ? Quote(lower) : lower);
                    break;
                case "tag":
                    filter.And("p.id IN (SELECT package_id FROM package_tags WHERE tag = {0})", lower);
                    break;
                case "owner":
                    filter.And("p.id IN (SELECT o.package_id FROM owners o JOIN users u ON u.id = o.user_id WHERE u.handle = {0})", lower);
                    break;
                case "author":
                    if (!value.Any(char.IsLetterOrDigit))
                    {
                        return null;
                    }

                    filter.And("p.id IN (SELECT rowid FROM package_search WHERE package_search MATCH {0})", "authors : " + Quote(value));
                    break;
                default:
                    if (!value.Any(char.IsLetterOrDigit))
                    {
                        return null;
                    }

                    // A word matches as a prefix in any field, or anywhere inside the name through the trigram index.
                    var match = Quote(value) + "*";
                    words.Add(match);
                    if (lower.Length >= 3)
                    {
                        filter.And(
                            "p.id IN (SELECT rowid FROM package_search WHERE package_search MATCH {0} "
                            + "UNION SELECT rowid FROM package_names WHERE package_names MATCH {1})", match, Quote(lower));
                    }
                    else
                    {
                        filter.And("p.id IN (SELECT rowid FROM package_search WHERE package_search MATCH {0})", match);
                    }

                    filter._exactName = words.Count == 1 ? lower : null;
                    break;
            }
        }

        filter._ranking = words.Count == 0 ? null : string.Join(" OR ", words);
        return filter;
    }

    /// <summary>Text relevance weighs the name most and is raised slowly by downloads; exact and prefix names come first.</summary>
    public string OrderBy(PackageSort sort) => sort switch
    {
        PackageSort.Updated => "p.updated_at DESC, p.name",
        PackageSort.Created => "p.created_at DESC, p.name",
        PackageSort.Relevance when _ranking is not null =>
            "p.name = $exact DESC, substr(p.name, 1, length($exact)) = $exact DESC, "
            + "coalesce(ranked.score, 0) * (1 + 0.2 * log10(1 + p.downloads)), p.downloads DESC, p.name",
        _ => "p.downloads DESC, p.name"
    };

    /// <summary>Gets the text scores as a common table expression, or nothing when the order does not need them.</summary>
    /// <remarks>It must be materialized: joined directly, SQLite searches the text again for every candidate package.</remarks>
    public string With(PackageSort sort) => sort == PackageSort.Relevance && _ranking is not null
        ? "WITH ranked AS MATERIALIZED (SELECT rowid AS id, bm25(package_search, 10, 6, 5, 2, 2, 3, 1) AS score FROM package_search "
            + "WHERE package_search MATCH $ranking)"
        : string.Empty;

    public string Joins(PackageSort sort) => sort == PackageSort.Relevance && _ranking is not null
        ? "LEFT JOIN ranked ON ranked.id = p.id"
        : string.Empty;

    public (string Name, object? Value)[] OrderParameters(PackageSort sort) => sort == PackageSort.Relevance && _ranking is not null
        ? [("$ranking", _ranking), ("$exact", _exactName ?? " ")]
        : [];

    /// <summary>Quotes text as one FTS5 string, so no operator of the match syntax is reachable from a query.</summary>
    public static string Quote(string text) => "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private void And(string condition, params ReadOnlySpan<string> values)
    {
        _where.Append(" AND ");
        for (var index = 0; index < values.Length; index++)
        {
            var name = "$f" + _parameters.Count;
            condition = condition.Replace("{" + index + "}", name, StringComparison.Ordinal);
            _parameters.Add((name, values[index]));
        }

        _where.Append(condition);
    }

    private static IEnumerable<(string Field, string Value)> Split(string? query)
    {
        var text = query is { Length: > 256 } ? query[..256] : query ?? string.Empty;
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            var field = string.Empty;
            foreach (var candidate in (ReadOnlySpan<string>)["id:", "tag:", "owner:", "author:"])
            {
                if (text.AsSpan(index).StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    field = candidate[..^1];
                    index += candidate.Length;
                    break;
                }
            }

            int end;
            if (index < text.Length && text[index] == '"')
            {
                end = text.IndexOf('"', ++index);
                end = end < 0 ? text.Length : end;
            }
            else
            {
                end = index;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }
            }

            var value = text[index..end].Trim().Replace("\0", string.Empty, StringComparison.Ordinal);
            index = end + 1;
            if (value.Length != 0)
            {
                yield return (field, value);
            }
        }
    }
}
