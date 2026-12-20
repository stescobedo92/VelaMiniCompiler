using System.Globalization;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitTypedQuery(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, VelaType database)
    {
        var execute = operation.Text == "execute_typed";
        var select = operation.Text == "select_where";
        if (arguments.Length != 3 || call.TypeArguments.Count != (execute ? 0 : 1))
        {
            Report("VEL3006", call.Span, "Expected a database, SQL or table, and parameters. Typed queries need a result record.");
            return new(VelaType.Unknown, "default");
        }

        var parameters = arguments[2].Type;
        var fields = Array.Empty<RecordFieldSyntax>();
        if (select || parameters is not { Name: "List", TypeArguments: [{ Name: "Text" }] })
        {
            fields = ScalarFields(parameters);
            if (fields.Length == 0)
            {
                return new(VelaType.Unknown, "default");
            }
        }

        var binding = string.Join(", ", fields.Select(field =>
        {
            var access = $"p.{EscapeIdentifier(field.Identifier.Text)}";
            return field.Type switch
            {
                NamedTypeSyntax { Identifier.Text: "UInt" } => "(long)" + access,
                NamedTypeSyntax { Identifier.Text: "Bytes" } => access + ".ToArray()",
                _ => access
            };
        }));
        string Bind(string expression) => fields.Length == 0 ? expression
            : $"VelaRow.Bind({expression}, static p => new object[] {{ {binding} }})";

        IReadOnlyList<VelaType> signature = [database, VelaType.Text, parameters];
        if (execute)
        {
            return EmitCoreFunction(call, operation, arguments, VelaType.Int, signature,
                v => $"{v[0]}.ExecuteTyped({v[1]}, {Bind(v[2])})");
        }

        var result = ResolveType(call.TypeArguments[0], CurrentGenericNames, call.Span);
        var columns = ScalarFields(result);
        if (columns.Length == 0)
        {
            return new(VelaType.Unknown, "default");
        }

        string? query = null;
        if (select)
        {
            if (call.Arguments[1].Expression is not LiteralExpressionSyntax { LiteralToken.Value: string table } ||
                table.Length == 0 || !table.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch == '_'))
            {
                Report("VEL3045", call.Arguments[1].Span, "select_where requires a literal table identifier.");
                return new(VelaType.Unknown, "default");
            }

            var projection = string.Join(", ", columns.Select(f => $"\"{f.Identifier.Text}\""));
            var predicates = string.Join(" AND ", fields.Select((f, i) => $"\"{f.Identifier.Text}\" = ${(i + 1).ToString(CultureInfo.InvariantCulture)}"));
            query = QuoteString($"SELECT {projection} FROM \"{table}\" WHERE {predicates}");
        }

        var single = operation.Text == "query_one";
        var type = CSharpType(result);
        var names = string.Join(", ", columns.Select(field => QuoteString(field.Identifier.Text)));
        var reads = string.Join(", ", columns.Select((field, i) =>
            $"r.Read<{CSharpType(ResolveType(field.Type, [], field.Span))}>({i.ToString(CultureInfo.InvariantCulture)})"));
        var validate = JsonContract(result, call.Span).Validate;
        var method = single ? "One" : "Many";
        var map = $"static reader => VelaRow.{method}<{type}>(reader, new string[] {{ {names} }}, static r => new {type}({reads}), static dto => {validate})";
        return EmitCoreFunction(call, operation, arguments, new VelaType(single ? "Option" : "List", [result]), signature,
            v => $"{v[0]}.ReadRows({query ?? v[1]}, {Bind(v[2])}, {map})");

        RecordFieldSyntax[] ScalarFields(VelaType type)
        {
            if (_records.TryGetValue(type.Name, out var record) && record.GenericNames.Length == 0)
            {
                var members = record.Syntax.Members.OfType<RecordFieldSyntax>().ToArray();
                if (members.Length != 0 && members.All(static f => f.Visibility?.Text is not ("private" or "internal") && f.Type is NamedTypeSyntax
                    { Identifier.Text: "Bool" or "Int" or "UInt" or "Long" or "Text" or "Float" or "Double" or "Decimal" or "Uuid" or "Date" or "Bytes", QuestionToken: null, TypeArguments.Count: 0 }))
                {
                    return members;
                }
            }

            Report("VEL3045", call.Span, $"Expected a non-empty record of supported SQL scalar fields, received {type}.");
            return [];
        }
    }
}
