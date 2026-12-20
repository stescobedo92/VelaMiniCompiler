using System.Globalization;
using System.Text.Json.Nodes;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private readonly SortedSet<string> _jsonRecords = new(StringComparer.Ordinal);

    private ExpressionResult EmitRecordJson(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var read = operation.Text == "deserialize";
        if (read && call.TypeArguments.Count != 1 || arguments.Length != 1)
        {
            Report("VEL3006", call.Span, "Expected json.serialize(record) or json.deserialize<Record>(text).");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var type = read ? ResolveType(call.TypeArguments[0], CurrentGenericNames, call.Span) : arguments[0].Type;
        var contract = JsonContract(type, call.Span);
        _jsonRecords.Add(CSharpType(type));
        if (!read)
        {
            return EmitCoreFunction(call, operation, arguments, VelaType.Text, [type],
                values => $"VelaJson.Serialize({values[0]}, __VelaJsonContext.Default)");
        }

        return EmitCoreFunction(call, operation, arguments, new VelaType("Option", [type]), [VelaType.Text],
            values => $"VelaJson.Deserialize<{CSharpType(type)}>({values[0]}, __VelaJsonContext.Default, static dto => {contract.Validate})");
    }

    private ExpressionResult EmitQueryOne(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, VelaType database)
    {
        if (call.TypeArguments.Count != 1)
        {
            Report("VEL3006", call.Span, "Expected db.query_one<Record>(database, sql, parameters).");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var type = ResolveType(call.TypeArguments[0], CurrentGenericNames, call.Span);
        var contract = JsonContract(type, call.Span);
        _jsonRecords.Add(CSharpType(type));
        return EmitCoreFunction(call, operation, arguments, new VelaType("Option", [type]),
            [database, VelaType.Text, new VelaType("List", [VelaType.Text])],
            values => $"VelaJson.SingleRow<{CSharpType(type)}>({values[0]}.QueryParams({values[1]}, {values[2]}), __VelaJsonContext.Default, static dto => {contract.Validate})");
    }

    private ExpressionResult EmitHttpContract(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (call.TypeArguments.Count is < 1 or > 2)
        {
            Report("VEL3006", call.Span, "Expected http.contract<Response> or http.contract<Request, Response>.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var schemas = call.TypeArguments.Select(type =>
        {
            var resolved = ResolveType(type, CurrentGenericNames, type.Span);
            if (resolved is { Name: "List", TypeArguments: [var item] })
            {
                var schema = new JsonObject { ["type"] = "array", ["items"] = JsonNode.Parse(JsonContract(item, type.Span).Schema) };
                return QuoteString(schema.ToJsonString());
            }

            return QuoteString(JsonContract(resolved, type.Span).Schema);
        }).ToArray();
        var request = schemas.Length == 2 ? schemas[0] : "null";
        return EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Int],
            values => $"{values[0]}.Contract({values[1]}, {values[2]}, {values[3]}, {request}, {schemas[^1]})");
    }

    private (string Schema, string Validate) JsonContract(VelaType type, TextSpan span)
    {
        if (!_records.TryGetValue(type.Name, out var record) || record.GenericNames.Length != 0)
        {
            Report("VEL3045", span, $"JSON contracts require a non-generic record, received {type}.");
            return ("{}", "false");
        }

        var properties = new JsonObject();
        var required = new JsonArray();
        var checks = new List<string>();
        foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
        {
            var fieldType = ResolveType(field.Type, record.GenericNames, field.Type.Span);
            var name = field.Identifier.Text;
            var access = $"dto.{EscapeIdentifier(name)}";
            var schema = new JsonObject();
            switch (fieldType.Name)
            {
                case "Text":
                    schema["type"] = "string";
                    checks.Add($"{access} is not null");
                    foreach (var attribute in field.Attributes ?? [])
                    {
                        if (attribute.Name.Text == "required")
                        {
                            schema["minLength"] = 1;
                            schema["pattern"] = @"\S";
                            checks.Add($"!string.IsNullOrWhiteSpace({access})");
                        }
                        else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is int max)
                        {
                            schema["maxLength"] = max;
                            checks.Add($"{access}.Length <= {max.ToString(CultureInfo.InvariantCulture)}");
                        }
                    }

                    break;
                case "Bool":
                    schema["type"] = "boolean";
                    break;
                case "Int":
                case "UInt":
                case "Long":
                    schema["type"] = "integer";
                    schema["format"] = fieldType.Name == "Int" ? "int32" : "int64";
                    if (fieldType.Name == "UInt")
                    {
                        schema["minimum"] = 0;
                        schema["maximum"] = (long)uint.MaxValue;
                    }

                    break;
                case "Float":
                case "Double":
                case "Decimal":
                    schema["type"] = "number";
                    break;
                default:
                    Report("VEL3045", field.Type.Span, $"Field '{name}' has unsupported JSON type {fieldType}.",
                        "Use scalar Text, Bool or numeric record fields.");
                    break;
            }

            properties[name] = schema;
            required.Add((JsonNode?)JsonValue.Create(name));
        }

        var result = new JsonObject
        {
            ["title"] = type.Name, ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false
        };
        if (required.Count != 0)
        {
            result["required"] = required;
        }

        return (result.ToJsonString(), checks.Count == 0 ? "true" : string.Join(" && ", checks));
    }

    private static int? MaxLength(AttributeSyntax attribute) =>
        attribute.Arguments is [LiteralExpressionSyntax value] &&
        int.TryParse(value.LiteralToken.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    private void EmitJsonContext()
    {
        if (_jsonRecords.Count == 0)
        {
            return;
        }

        _writer.WriteLine("[global::System.Text.Json.Serialization.JsonSourceGenerationOptions(" +
            "UnmappedMemberHandling = global::System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow, " +
            "AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]");
        foreach (var type in _jsonRecords)
        {
            _writer.WriteLine($"[global::System.Text.Json.Serialization.JsonSerializable(typeof({type}))]");
        }

        _writer.WriteLine("internal sealed partial class __VelaJsonContext : global::System.Text.Json.Serialization.JsonSerializerContext { }");
    }
}
