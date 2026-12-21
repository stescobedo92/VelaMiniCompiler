using System.Globalization;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>Generate only quoted identifiers and positional placeholders. Values stay in the provider parameter list.</summary>
internal static class SqlBuilder
{
    internal static string Build(string operation, string source, RecordFieldSyntax[] fields, RecordFieldSyntax[] columns)
    {
        var join = operation == "select_join";
        var range = operation == "select_range";
        var group = operation == "group_count";
        var tables = source.Split('=', StringSplitOptions.TrimEntries);
        var parts = tables.SelectMany(t => t.Split('.')).ToArray();
        if (tables.Length != (join ? 2 : 1) || parts.Length != (join ? 4 : group ? 2 : 1) ||
            !parts.All(SqlContracts.Identifier) || join && tables.Any(t => t.Count(c => c == '.') != 1))
        {
            throw new FormatException("Use a table identifier, 'table.column' for grouping or 'table.key = other.key' for a join.");
        }

        var from = Quote(parts[0]);
        if (join)
        {
            from += $" AS l JOIN {Quote(parts[2])} AS r ON l.{Quote(parts[1])} = r.{Quote(parts[3])}";
        }

        var projection = group ? $"{Quote(parts[1])}, COUNT(*) AS \"count\""
            : string.Join(", ", columns.Select(f => Column(f.Identifier.Text, true)));
        var predicates = string.Join(" AND ", fields.Select((field, i) =>
        {
            var name = field.Identifier.Text;
            var comparison = "=";
            if (range && (name.StartsWith("min_", StringComparison.Ordinal) || name.StartsWith("max_", StringComparison.Ordinal)))
            {
                comparison = name.StartsWith("min_", StringComparison.Ordinal) ? ">=" : "<=";
                name = name[4..];
            }

            return $"{Column(name, false)} {comparison} $" + (i + 1).ToString(CultureInfo.InvariantCulture);
        }));

        var suffix = group ? $" GROUP BY {Quote(parts[1])}" : "";
        return $"SELECT {projection} FROM {from} WHERE {predicates}{suffix}";

        string Column(string name, bool project)
        {
            if (!join)
            {
                return Quote(name);
            }

            var side = name.StartsWith("left_", StringComparison.Ordinal) ? "l" :
                name.StartsWith("right_", StringComparison.Ordinal) ? "r" :
                throw new FormatException("Join fields require a 'left_' or 'right_' prefix.");
            var field = name[(name.IndexOf('_') + 1)..];
            return $"{side}.{Quote(field)}" + (project ? " AS " + Quote(name) : "");
        }

        static string Quote(string name) => SqlContracts.Identifier(name)
            ? $"\"{name}\"" : throw new FormatException($"Invalid SQL identifier '{name}'.");
    }
}
