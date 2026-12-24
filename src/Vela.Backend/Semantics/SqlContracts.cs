using System.Globalization;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

/// <summary>Checked SQL has a deliberately closed grammar. No database is opened during compilation.</summary>
internal sealed class SqlContracts
{
    private readonly Dictionary<string, Dictionary<string, string>> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _scope = new(StringComparer.Ordinal);
    private readonly HashSet<int> _bound = [];
    private readonly string[] _parameters;
    private readonly Dictionary<string, string> _result;
    private string[] _tokens = [];
    private int _index;

    internal SqlContracts(IEnumerable<RecordDeclarationSyntax> records, RecordFieldSyntax[] parameters, RecordFieldSyntax[] result)
    {
        _parameters = parameters.Select(FieldType).ToArray();
        _result = Fields(result);
        foreach (var record in records)
        {
            if (TableName(record) is not { } table)
            {
                continue;
            }

            var fields = record.Members.OfType<RecordFieldSyntax>().ToArray();
            if (!Identifier(table) || record.GenericParameters.Count != 0 || fields.Length == 0 ||
                fields.Any(f => f.Visibility?.Text is "private" or "internal") || !_tables.TryAdd(table, Fields(fields)))
            {
                throw new FormatException($"Invalid or duplicate table declaration '{table}'.");
            }
        }
    }

    internal static string? TableName(RecordDeclarationSyntax record) =>
        (record.Attributes ?? []).FirstOrDefault(a => a.Name.Text == "table")?.Arguments
            is [LiteralExpressionSyntax { LiteralToken.Value: string table }] ? table : null;

    private static Dictionary<string, string> Fields(IEnumerable<RecordFieldSyntax> members)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in members)
        {
            if (!Identifier(f.Identifier.Text) || !fields.TryAdd(f.Identifier.Text, FieldType(f)))
            {
                throw new FormatException($"Invalid or duplicate SQL column '{f.Identifier.Text}'.");
            }
        }

        return fields;
    }

    private static string FieldType(RecordFieldSyntax f) =>
        ScalarType(f.Type) ?? throw new FormatException($"Unsupported SQL field '{f.Identifier.Text}'.");

    /// <summary>Returns the name of a type that a column can have, with a question mark when the column can be null.</summary>
    internal static string? ScalarType(TypeSyntax type) => type switch
    {
        NamedTypeSyntax { Qualifier: null, Identifier.Text: "Option", QuestionToken: null, TypeArguments: [NamedTypeSyntax { QuestionToken: null } content] }
            when ScalarType(content) is { } name && !IsNullable(name) => name + "?",
        NamedTypeSyntax
        {
            Qualifier: null, TypeArguments.Count: 0, Identifier.Text: "Bool" or "Int" or "UInt" or "Long" or
            "Float" or "Double" or "Decimal" or "Text" or "Uuid" or "Date" or "Instant" or "Bytes"
        } scalar => scalar.Identifier.Text + (scalar.QuestionToken is null ? "" : "?"),
        _ => null
    };

    internal static bool IsNullable(string type) => type.EndsWith('?');

    private static string WithoutNull(string type) => type.TrimEnd('?');

    internal static bool Identifier(string text) => text.Length is > 0 and <= 63 &&
        (char.IsAsciiLetter(text[0]) || text[0] == '_') && text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    internal SortedSet<string> UsedTables { get; } = new(StringComparer.Ordinal);

    internal string Create(string table, bool postgres, bool sqlite)
    {
        var columns = Columns(table, postgres, sqlite).Select(f => $"{Quote(f.Name)} {f.Type}{(f.IsOptional ? "" : " NOT NULL")}");
        return $"CREATE TABLE IF NOT EXISTS {Quote(table)} ({string.Join(", ", columns)})";
    }

    internal IEnumerable<(string Name, string Type, bool IsOptional)> Columns(string table, bool postgres, bool sqlite)
    {
        if (!_tables.TryGetValue(table, out var fields))
        {
            throw new FormatException($"Missing @table declaration for '{table}'.");
        }

        return fields.Select(f => (f.Key, SqlType(WithoutNull(f.Value)), IsNullable(f.Value)));

        string SqlType(string type) => type switch
        {
            "Int" => "INTEGER", "Bool" => "BOOLEAN", "UInt" or "Long" => "BIGINT",
            "Float" => "REAL", "Double" => "DOUBLE PRECISION", "Text" => "TEXT",
            "Decimal" when sqlite => "TEXT", "Decimal" when postgres => "NUMERIC",
            "Uuid" => sqlite ? "TEXT" : "UUID", "Date" => sqlite ? "TEXT" : "DATE",
            "Instant" => sqlite ? "TEXT" : "TIMESTAMPTZ",
            "Bytes" => postgres ? "BYTEA" : "BLOB",
            _ => throw new FormatException($"Use an explicit migration for {type} with this provider.")
        };
    }

    internal void Validate(string sql, bool write)
    {
        _tokens = Tokenize(sql).ToArray();
        if (write)
        {
            Mutation();
        }
        else
        {
            Select();
        }

        Take(";");
        if (_index != _tokens.Length)
        {
            throw new FormatException($"Unexpected SQL token '{Peek}'.");
        }

        if (_bound.Count != _parameters.Length)
        {
            throw new FormatException("Every parameter field must be bound by a positional placeholder.");
        }
    }

    private void Select()
    {
        Expect("SELECT");
        var projection = new List<(string Column, string Name, bool Count)>();
        do
        {
            var count = Is("COUNT") && _index + 1 < _tokens.Length && _tokens[_index + 1] == "(";
            string column;
            if (count)
            {
                _index++;
                Expect("(");
                Expect("*");
                Expect(")");
                column = "count";
            }
            else
            {
                column = Reference();
            }

            projection.Add((column, Take("AS") ? Name() : column[(column.LastIndexOf('.') + 1)..], count));
        } while (Take(","));

        Expect("FROM");
        Table();
        while (Take("JOIN"))
        {
            var joined = Table();
            Expect("ON");
            var left = Reference();
            Expect("=");
            var right = Reference();
            if (WithoutNull(Column(left)) != WithoutNull(Column(right)) ||
                left.StartsWith(joined + ".", StringComparison.Ordinal) == right.StartsWith(joined + ".", StringComparison.Ordinal))
            {
                throw new FormatException("A join must match compatible columns on different tables.");
            }
        }

        Where();
        var grouped = new HashSet<string>(StringComparer.Ordinal);
        if (Take("GROUP"))
        {
            Expect("BY");
            do
            {
                var name = Reference();
                _ = Column(name);
                grouped.Add(name);
            } while (Take(","));
        }

        var aggregate = grouped.Count > 0 || projection.Any(p => p.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in projection)
        {
            var type = item.Count ? "Long" : Column(item.Column);
            if (aggregate && !item.Count && !grouped.Contains(item.Column))
            {
                throw new FormatException($"Missing GROUP BY for '{item.Column}'.");
            }

            if (!seen.Add(item.Name) || !_result.TryGetValue(item.Name, out var expected) || (type != expected && type + "?" != expected))
            {
                throw new FormatException($"Projection '{item.Name}' ({type}) does not match the result record.");
            }
        }

        if (seen.Count != _result.Count)
        {
            throw new FormatException("The projection does not supply every field of the result record.");
        }

        if (Take("ORDER"))
        {
            Expect("BY");
            do
            {
                var name = Reference();
                if (!seen.Contains(name))
                {
                    _ = Column(name);
                    if (aggregate && !grouped.Contains(name))
                    {
                        throw new FormatException($"Unknown aggregate ordering '{name}'.");
                    }
                }

                if (!Take("ASC"))
                {
                    Take("DESC");
                }
            } while (Take(","));
        }

        if (Take("LIMIT"))
        {
            Parameter("Int");
            if (Take("OFFSET"))
            {
                Parameter("Int");
            }
        }
    }

    private void Mutation()
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        if (Take("INSERT"))
        {
            Expect("INTO");
            Table();
            Expect("(");
            var types = new List<string>();
            do
            {
                types.Add(UniqueColumn());
            } while (Take(","));
            Expect(")");
            Expect("VALUES");
            Expect("(");
            for (var i = 0; i < types.Count; i++)
            {
                if (i != 0)
                {
                    Expect(",");
                }

                Parameter(types[i]);
            }

            Expect(")");
            return;
        }

        if (Take("UPDATE"))
        {
            Table();
            Expect("SET");
            do
            {
                var type = UniqueColumn();
                Expect("=");
                Parameter(type);
            } while (Take(","));
        }
        else
        {
            Expect("DELETE");
            Expect("FROM");
            Table();
        }

        if (!Where())
        {
            throw new FormatException("Checked UPDATE and DELETE require a WHERE clause.");
        }

        string UniqueColumn()
        {
            var column = Name();
            return columns.Add(column) ? Column(column) : throw new FormatException($"Repeated column '{column}'.");
        }
    }

    private bool Where()
    {
        if (!Take("WHERE"))
        {
            return false;
        }

        do
        {
            var reference = Reference();
            var type = Column(reference);
            if (Take("IS"))
            {
                Take("NOT");
                Expect("NULL");
                if (!IsNullable(type))
                {
                    throw new FormatException($"The column '{reference}' is never null.");
                }

                continue;
            }

            if (Peek is not ("=" or "<" or ">" or "<>" or ">=" or "<=" or "!="))
            {
                throw new FormatException("Expected a comparison operator.");
            }

            // A comparison with null is never true, so its value cannot be optional.
            _index++;
            Parameter(WithoutNull(type));
        } while (Take("AND"));
        return true;
    }

    private string Table()
    {
        var table = Name();
        var alias = Take("AS") ? Name() : table;
        if (!_tables.TryGetValue(table, out var fields) || !_scope.TryAdd(alias, fields))
        {
            throw new FormatException($"Unknown table or duplicate alias '{table}'.");
        }

        UsedTables.Add(table);
        return alias;
    }

    private string Column(string reference)
    {
        var dot = reference.IndexOf('.');
        if (dot >= 0 && _scope.TryGetValue(reference[..dot], out var fields) &&
            fields.TryGetValue(reference[(dot + 1)..], out var qualified))
        {
            return qualified;
        }

        var matches = _scope.Values.Where(t => t.ContainsKey(reference)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0][reference]
            : throw new FormatException($"Unknown or ambiguous column '{reference}'.");
    }

    private void Parameter(string type)
    {
        var text = Peek;
        if (!text.StartsWith('$') || !int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var position)
            || position <= 0 || position > _parameters.Length || text[1] == '0'
            || (_parameters[position - 1] != type && _parameters[position - 1] + "?" != type))
        {
            throw new FormatException($"Expected a positional parameter of type {type}, got '{text}'.");
        }

        _bound.Add(position);
        _index++;
    }

    private static string Quote(string name) => $"\"{name}\"";
    private string Peek => _index < _tokens.Length ? _tokens[_index] : "";
    private bool Is(string token) => Peek.Equals(token, StringComparison.OrdinalIgnoreCase);
    private bool Take(string token)
    {
        if (!Is(token))
        {
            return false;
        }

        _index++;
        return true;
    }

    private void Expect(string token)
    {
        if (!Take(token))
        {
            throw new FormatException($"Expected '{token}' in checked SQL, got '{Peek}'.");
        }
    }

    private string Reference()
    {
        var name = Name();
        return Take(".") ? name + "." + Name() : name;
    }

    private string Name()
    {
        var token = Peek;
        var name = token.StartsWith('"') ? token[1..^1] : token;
        if (!Identifier(name))
        {
            throw new FormatException($"Invalid SQL identifier '{token}'.");
        }

        _index++;
        return name;
    }

    private static IEnumerable<string> Tokenize(string sql)
    {
        var i = 0;
        while (i < sql.Length)
        {
            var start = i++;
            var c = sql[start];
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (c == '"')
            {
                var end = sql.IndexOf('"', i);
                if (end < 0)
                {
                    throw new FormatException("Unclosed SQL identifier.");
                }

                i = end + 1;
            }
            else if (char.IsAsciiLetterOrDigit(c) || c is '_' or '$')
            {
                while (i < sql.Length && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] == '_'))
                {
                    i++;
                }
            }
            else if (i < sql.Length && (c is '!' or '<' or '>' && sql[i] == '=' || c == '<' && sql[i] == '>'))
            {
                i++;
            }

            yield return sql[start..i];
        }
    }
}
