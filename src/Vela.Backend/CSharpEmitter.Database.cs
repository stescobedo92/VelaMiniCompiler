using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitTypedQuery(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, VelaType database)
    {
        try
        {
            return EmitValidatedQuery(call, operation, arguments, database);
        }
        catch (FormatException error)
        {
            Report("VEL3047", call.Span, error.Message);
            return new(VelaType.Unknown, "default");
        }
    }

    private ExpressionResult EmitValidatedQuery(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, VelaType database)
    {
        var async = operation.Text.EndsWith("_async", StringComparison.Ordinal);
        var name = async ? operation.Text[..^6] : operation.Text;
        var execute = name is "execute_typed" or "execute_checked";
        var builder = name is "select_where" or "select_range" or "select_join" or "group_count";
        var create = name is "create_table" or "matches_table";
        var noParameters = name == "query_checked" && arguments.Length == (async ? 3 : 2);
        if ((!noParameters && arguments.Length != (create ? 1 : async ? 4 : 3)) || call.TypeArguments.Count != (execute ? 0 : 1))
        {
            Report("VEL3006", call.Span, "Expected a database, SQL or table, parameters and cancellation for async calls. create_table<T> only takes a database.");
            return new(VelaType.Unknown, "default");
        }

        // SQL text names a table, and the record behind it is found by its @table attribute.
        _sharedUses++;
        var declarations = _records.Values.Select(r => r.Syntax);
        var result = execute ? VelaType.Int : ResolveWrittenType(call.TypeArguments[0], call.Span);
        var columns = execute ? [] : ScalarFields(result);
        if (!execute && columns.Length == 0)
        {
            return new(VelaType.Unknown, "default");
        }

        var pg = database == VelaType.PostgresDatabase;
        var sqlite = database == VelaType.SqliteDatabase;
        string Describe(SqlContracts contract, string table)
        {
            var metadata = contract.Columns(table, pg, sqlite).Select(c => $"new VelaColumn({QuoteString(c.Name)}, {QuoteString(c.Type)}{(c.IsOptional ? ", IsOptional: true" : "")})");
            return CountContract($"new VelaTable({QuoteString(table)}, [{string.Join(", ", metadata)}])", call.Span);
        }

        if (create)
        {
            var table = SqlContracts.TableName(_records[result.Name].Syntax)
                ?? throw new FormatException("create_table requires a record annotated with @table.");
            var schema = new SqlContracts(declarations, [], []);
            var description = Describe(schema, table);
            if (name == "matches_table")
            {
                return EmitCoreFunction(call, operation, arguments, VelaType.Bool, [database], v => $"{v[0]}.Matches({description})");
            }

            var sql = schema.Create(table, pg, sqlite);
            return EmitCoreFunction(call, operation, arguments, VelaType.Int, [database],
                v => $"{v[0]}.CreateChecked({QuoteString(sql)}, {description})");
        }

        var parameters = noParameters ? VelaType.Unit : arguments[2].Type;
        var fields = Array.Empty<RecordFieldSyntax>();
        var check = name is "query_checked" or "execute_checked" or "group_count" or "select_join" or "select_range" ||
            builder && call.Arguments[1].Expression is LiteralExpressionSyntax { LiteralToken.Value: string tableName } &&
            declarations.Any(r => SqlContracts.TableName(r) == tableName);
        if (!noParameters && (builder || check || parameters is not { Name: "List", TypeArguments: [{ Name: "Text" }] }))
        {
            fields = ScalarFields(parameters);
            if (fields.Length == 0)
            {
                return new(VelaType.Unknown, "default");
            }

            if (builder && Array.Find(fields, static field => SqlContracts.IsNullable(SqlContracts.ScalarType(field.Type)!)) is { } filter)
            {
                Report("VEL3045", call.Arguments[2].Span, $"The filter '{filter.Identifier.Text}' cannot be optional, because a comparison with null is never true.",
                    "Write the query with IS NULL, or use another record for the filter.");
                return new(VelaType.Unknown, "default");
            }
        }

        string? query = null;
        var tables = "";
        if (builder || check)
        {
            if (call.Arguments[1].Expression is not LiteralExpressionSyntax { LiteralToken.Value: string literal })
            {
                throw new FormatException("A checked query or table requires a string literal.");
            }

            if (builder && name == "select_where" && !SqlContracts.Identifier(literal))
            {
                Report("VEL3045", call.Arguments[1].Span, "select_where requires a literal table identifier.");
                return new(VelaType.Unknown, "default");
            }

            var sql = builder ? SqlBuilder.Build(name, literal, fields, columns) : literal;
            if (check)
            {
                var schema = new SqlContracts(declarations, fields, columns);
                schema.Validate(sql, execute);
                tables = $", [{string.Join(", ", schema.UsedTables.Select(table => Describe(schema, table)))}]";
            }

            query = QuoteString(sql);
        }

        var binding = CountContract(string.Join(", ", fields.Select(field =>
        {
            var access = $"p.{EscapeIdentifier(field.Identifier.Text)}";
            var scalar = SqlContracts.ScalarType(field.Type)!;
            var isOptional = SqlContracts.IsNullable(scalar);
            var content = isOptional ? access + ".Value" : access;
            var value = scalar.TrimEnd('?') switch
            {
                "UInt" => "(long)" + content,
                "Bytes" => content + ".ToArray()",
                "Instant" => content + (pg ? ".ToUtc()" : ".ToSortableText()"),
                _ => content
            };
            return isOptional ? $"{access}.HasValue ? (object){value} : global::System.DBNull.Value" : value;
        })), call.Span);
        string Bind(string expression) => fields.Length == 0 ? expression
            : $"VelaRow.Bind({expression}, static p => new object[] {{ {binding} }})";

        IReadOnlyList<VelaType> signature = (noParameters, async) switch
        {
            (true, false) => [database, VelaType.Text],
            (true, true) => [database, VelaType.Text, VelaType.Cancellation],
            (false, true) => [database, VelaType.Text, parameters, VelaType.Cancellation],
            _ => [database, VelaType.Text, parameters]
        };
        VelaType ReturnType(VelaType type) => async ? new VelaType("Future", [type]) : type;
        if (execute)
        {
            var command = check ? "ExecuteChecked" : "ExecuteTyped";
            return EmitCoreFunction(call, operation, arguments, ReturnType(VelaType.Int), signature, v => async
                ? $"{v[0]}.{command}Async({query ?? v[1]}, {Bind(v[2])}{tables}, {v[3]}.Token)"
                : $"{v[0]}.{command}({query ?? v[1]}, {Bind(v[2])}{tables})");
        }

        var read = check ? "ReadChecked" : "ReadRows";
        var single = name == "query_one";
        var type = CSharpType(result);
        var names = string.Join(", ", columns.Select(field => QuoteString(field.Identifier.Text)));
        var reads = string.Join(", ", columns.Select((field, i) =>
            ResolveType(field.Type, [], field.Span) is { Name: "Option", TypeArguments: [var content] }
                ? $"r.ReadOptional<{CSharpType(content)}>({i.ToString(CultureInfo.InvariantCulture)})"
                : $"r.Read<{CSharpType(ResolveType(field.Type, [], field.Span))}>({i.ToString(CultureInfo.InvariantCulture)})"));
        var validate = RowCheck(columns);
        var method = single ? "One" : async ? "ManyAsync" : "Many";
        var args = $"reader, new string[] {{ {names} }}, static r => new {type}({reads}), static dto => {validate}";
        var map = CountContract(
            async ? $"static (reader, token) => VelaRow.{method}<{type}>({args}, token)" : $"static reader => VelaRow.{method}<{type}>({args})",
            call.Span);
        return EmitCoreFunction(call, operation, arguments, ReturnType(new VelaType(single ? "Option" : "List", [result])), signature,
            v =>
            {
                var values = noParameters ? "global::System.Array.Empty<object>()" : Bind(v[2]);
                return async ? $"{v[0]}.{read}Async({query ?? v[1]}, {values}{tables}, {map}, {v[^1]}.Token)"
                    : $"{v[0]}.{read}({query ?? v[1]}, {values}{tables}, {map})";
            });

        static string RowCheck(RecordFieldSyntax[] fields)
        {
            var checks = new List<string>();
            foreach (var field in fields)
            {
                var access = "dto." + EscapeIdentifier(field.Identifier.Text);
                var absent = "";
                if (SqlContracts.IsNullable(SqlContracts.ScalarType(field.Type)!))
                {
                    (absent, access) = ($"{access}.IsNone || ", access + ".Value");
                }

                foreach (var attribute in field.Attributes ?? [])
                {
                    if (attribute.Name.Text == "required")
                    {
                        checks.Add($"({absent}!string.IsNullOrWhiteSpace({access}))");
                    }
                    else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is int maximum)
                    {
                        checks.Add($"({absent}{access}.Length <= {maximum.ToString(CultureInfo.InvariantCulture)})");
                    }
                }
            }

            return checks.Count == 0 ? "true" : string.Join(" && ", checks);
        }

        RecordFieldSyntax[] ScalarFields(VelaType type)
        {
            if (_records.TryGetValue(type.Name, out var record) && record.GenericNames.Length == 0)
            {
                var members = record.Syntax.Members.OfType<RecordFieldSyntax>().ToArray();
                if (members.Length != 0 && members.All(static f => f.Visibility?.Text is not ("private" or "internal")
                    && SqlContracts.ScalarType(f.Type) is not null))
                {
                    return members;
                }
            }

            Report("VEL3045", call.Span, $"Expected a non-empty record of supported SQL scalar fields, received {type}.");
            return [];
        }
    }
}
