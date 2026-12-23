using System.Globalization;
using System.Text.Json.Nodes;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private readonly SortedSet<string> _jsonRecords = new(StringComparer.Ordinal);

    // Whether the last contract has a field name with other letters than those of ASCII. The generated code of .NET escapes
    // them, so that the type needs a context with other options, which is slower.
    private bool _jsonHasLetters;
    private bool _usesJsonLetters;

    private void AddJsonContract(string type)
    {
        _jsonRecords.Add(type);
        _sharedUses++;
    }

    private ExpressionResult EmitRecordJson(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var read = operation.Text == "deserialize";
        if (read && call.TypeArguments.Count != 1 || arguments.Length != 1)
        {
            Report("VEL3006", call.Span, "Expected json.serialize(record) or json.deserialize<Record>(text).");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var type = read ? ResolveWrittenType(call.TypeArguments[0], call.Span) : arguments[0].Type;
        var contract = JsonContract(type, call.Span);
        AddJsonContract(CSharpType(type));
        if (!read)
        {
            _usesJsonLetters |= _jsonHasLetters;
            var context = _jsonHasLetters ? "__VelaJsonLetters.Context" : "__VelaJsonContext.Default";
            return EmitCoreFunction(call, operation, arguments, VelaType.Text, [type],
                values => $"VelaJson.Serialize({values[0]}, {context}, {SourceLocationCode(call)})");
        }

        return EmitCoreFunction(call, operation, arguments, new VelaType("Option", [type]), [VelaType.Text],
            values => $"VelaJson.Deserialize<{CSharpType(type)}>({values[0]}, __VelaJsonContext.Default, static dto => {contract.Validate})");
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
            var resolved = ResolveWrittenType(type, type.Span);
            return QuoteString(JsonContract(resolved, type.Span).Schema);
        }).ToArray();
        var request = schemas.Length == 2 ? schemas[0] : "null";
        return EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Int],
            values => $"{values[0]}.Contract({values[1]}, {values[2]}, {values[3]}, {request}, {schemas[^1]})");
    }

    /// <summary>Emits <c>http.describe_query&lt;Type&gt;(server, method, path, name, description, required)</c>.</summary>
    private ExpressionResult EmitHttpQuery(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (call.TypeArguments.Count != 1)
        {
            Report("VEL3006", call.Span, "Expected http.describe_query<Type>, where Type is a scalar such as Text or Date.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var type = ResolveType(call.TypeArguments[0], CurrentGenericNames, call.TypeArguments[0].Span);
        var (name, format) = type.Name switch
        {
            "Text" => ("string", ""),
            "Uuid" => ("string", "uuid"),
            "Date" => ("string", "date"),
            "Bool" => ("boolean", ""),
            "Int" => ("integer", "int32"),
            "Long" or "UInt" => ("integer", "int64"),
            "Float" or "Double" or "Decimal" => ("number", ""),
            _ => ("", "")
        };
        if (name.Length == 0 && !type.IsUnknown)
        {
            Report("VEL3045", call.TypeArguments[0].Span, $"A query parameter is a scalar, such as Text, Int, Bool or Date, but received {type}.");
        }

        return EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Bool],
            values => $"{values[0]}.DescribeQuery({string.Join(", ", values[1..])}, {QuoteString(name)}, {QuoteString(format)})");
    }

    private (string Schema, string Validate) JsonContract(VelaType type, TextSpan span)
    {
        if (type.Name != "List" && !_records.ContainsKey(type.Name))
        {
            Report("VEL3045", span, $"Expected a record or list, received {type}.");
            return ("{}", "false");
        }

        _jsonHasLetters = false;
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var nodes = 0;
        var checks = new List<string>();
        var root = Visit(type, "dto", span, checks, 0);
        return (root.ToJsonString(new() { MaxDepth = 128 }), Condition(checks));

        static string Condition(List<string> parts) => parts.Count == 0 ? "true" : string.Join(" && ", parts);

        JsonObject Visit(VelaType current, string access, TextSpan site, List<string> predicates, int depth)
        {
            if (++nodes > 2048 || depth > 32)
            {
                if (nodes <= 2049)
                {
                    Report("VEL3045", site, "JSON contract exceeds the maximum size or nesting depth.");
                }

                return new();
            }

            switch (current.Name)
            {
                case "Text":
                    predicates.Add($"{access} is not null");
                    return new() { ["type"] = "string" };
                case "Uuid":
                    return new() { ["type"] = "string", ["format"] = "uuid" };
                case "Date":
                    return new() { ["type"] = "string", ["format"] = "date" };
                case "Instant":
                    return new() { ["type"] = "string", ["format"] = "date-time" };
                case "Secret":
                    predicates.Add($"{access} is not null");
                    return new() { ["type"] = "string", ["format"] = "password" };
                case "Bytes":
                    return new() { ["type"] = "string", ["format"] = "byte" };
                case "Bool":
                    return new() { ["type"] = "boolean" };
                case "Int":
                case "Long":
                    return new() { ["type"] = "integer", ["format"] = current.Name == "Int" ? "int32" : "int64" };
                case "UInt":
                    return new() { ["type"] = "integer", ["format"] = "int64", ["minimum"] = 0, ["maximum"] = (long)uint.MaxValue };
                case "Float":
                case "Double":
                case "Decimal":
                    return new() { ["type"] = "number" };
                case "List" when current.TypeArguments is [var item]:
                    predicates.Add($"{access} is not null");
                    var element = $"__item{depth}";
                    var conditions = new List<string>();
                    var itemSchema = Visit(item, element, site, conditions, depth + 1);
                    if (conditions.Count != 0)
                    {
                        predicates.Add($"global::System.Linq.Enumerable.All({access}, static {element} => {Condition(conditions)})");
                    }

                    return new() { ["type"] = "array", ["items"] = itemSchema };
            }

            if (!_records.TryGetValue(current.Name, out var record) || record.GenericNames.Length != 0 ||
                !visiting.Add(current.Name))
            {
                Report("VEL3045", site, $"Unsupported or recursive JSON type {current}.",
                    "Use acyclic records, lists and scalar fields.");
                return new();
            }

            predicates.Add($"{access} is not null");
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
            {
                if (field.Visibility?.Text is "private" or "internal")
                {
                    Report("VEL3045", span, $"A public data contract cannot expose '{current.DisplayName}.{field.Identifier.Text}'.");
                }

                var fieldType = ResolveType(field.Type, record.GenericNames, field.Type.Span);
                var name = field.Identifier.Text;
                _jsonHasLetters |= !System.Text.Ascii.IsValid(name);
                var fieldAccess = $"{access}.{EscapeIdentifier(name)}";
                var schema = Visit(fieldType, fieldAccess, field.Type.Span, predicates, depth + 1);
                foreach (var attribute in field.Attributes ?? [])
                {
                    if (attribute.Name.Text == "required")
                    {
                        schema["minLength"] = 1;
                        schema["pattern"] = @"\S";
                        predicates.Add($"!string.IsNullOrWhiteSpace({fieldAccess})");
                    }
                    else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is int max)
                    {
                        schema["maxLength"] = max;
                        predicates.Add($"{fieldAccess}.Length <= {max.ToString(CultureInfo.InvariantCulture)}");
                    }
                }

                properties[name] = schema;
                required.Add((JsonNode?)JsonValue.Create(name));
            }

            visiting.Remove(current.Name);
            var result = new JsonObject
            {
                ["title"] = current.DisplayName, ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false
            };
            if (required.Count != 0)
            {
                result["required"] = required;
            }

            return result;
        }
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
        if (_usesJsonLetters)
        {
            _writer.WriteLine("internal static class __VelaJsonLetters");
            _writer.WriteLine("{");
            _writer.WriteLine("    internal static readonly __VelaJsonContext Context = new(VelaJson.KeepLetters(__VelaJsonContext.Default.Options));");
            _writer.WriteLine("}");
        }
    }
}
