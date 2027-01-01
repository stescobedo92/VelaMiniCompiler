using System.Globalization;
using System.Text.Json.Nodes;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private const string JsonApi = "global::System.Text.Json.";

    // Types can contain larger versions of themselves without end, such as Tree<List<T>> inside Tree<T>.
    private const int MaximumJsonDepth = 64;

    // The code that reads and writes each record and enum, by the name of its struct.
    private readonly SortedDictionary<string, string> _jsonFormats = new(StringComparer.Ordinal);

    private ExpressionResult EmitRecordJson(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, bool httpBody = false)
    {
        var isWrite = operation.Text == "serialize";
        if ((!isWrite && call.TypeArguments.Count != 1) || arguments.Length != 1)
        {
            Report("VEL3006", call.Span, isWrite ? "Expected json.serialize(value)." : $"Expected json.{operation.Text}<Type>(text).");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var type = isWrite ? arguments[0].Type : ResolveWrittenType(call.TypeArguments[0], call.Span);
        if (JsonTypes(type, call.Span) is not { } types)
        {
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var input = httpBody ? arguments[0].Type : VelaType.Text;
        var partial = operation.Text == "read_partial" ? "true" : "false";
        return operation.Text switch
        {
            "serialize" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [type],
                values => $"VelaJson.Serialize<{types}>({values[0]}, {SourceLocationCode(call)})"),
            "deserialize" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [type]), [input],
                values => httpBody ? $"{values[0]}.DeserializeJson<{types}>()" : $"VelaJson.Deserialize<{types}>({values[0]})"),
            _ => EmitCoreFunction(call, operation, arguments, new VelaType("Result", [type, VelaType.Text]), [input],
                values => httpBody ? $"{values[0]}.ReadJson<{types}>(isPartial: {partial})" : $"VelaJson.Read<{types}>({values[0]}, isPartial: {partial})")
        };
    }

    private string? JsonTypes(VelaType type, TextSpan site)
    {
        if (type.Name is not ("List" or "Array" or "HashMap") && !_records.ContainsKey(type.Name))
        {
            Report("VEL3045", site, $"Expected a record, a list or a map, received {type}.");
            return null;
        }

        return CountContract($"{CSharpType(type)}, {JsonFormat(type, site)}", site);
    }

    // Fuse only the direct core call. A text kept in a variable, a user function named serialize, and malformed
    // calls (including named or generic arguments) still go through their usual paths.
    private ExpressionResult? TryEmitJsonResponse(CallExpressionSyntax call, SyntaxToken operation, Scope scope)
    {
        if (call.Arguments is not [var first, { Expression: CallExpressionSyntax
            {
                Callee: MemberAccessExpressionSyntax { Member.Text: "serialize", Receiver: NameExpressionSyntax alias },
                TypeArguments.Count: 0, Arguments: [{ IsNamed: false } value]
            } json }]
            || !_coreModuleAliases.TryGetValue(alias.Identifier.Text, out var module) || module != "vela.core.json"
            || ResolveModule(alias, scope) is not null)
        {
            return null;
        }

        var arguments = EmitCoreArguments(call with { Arguments = [first, value] }, "vela.core.json", scope);
        var type = arguments[1].Type;
        if (JsonTypes(type, json.Span) is not { } types)
        {
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var created = operation.Text == "created";
        var method = created ? "CreatedJson" : "ResponseJson";
        return EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [created ? VelaType.Text : VelaType.Int, type],
            values => $"VelaHttpResults.{method}<{types}>({values[0]}, {values[1]}, {SourceLocationCode(json)})");
    }

    /// <summary>Returns the struct that reads and writes a type, and writes it when it is the first time.</summary>
    private string JsonFormat(VelaType type, TextSpan site, int depth = 0)
    {
        const string None = "VelaJsonText";
        if (_sizeError is not null)
        {
            return None;
        }

        if (depth > MaximumJsonDepth)
        {
            ReportEndlessType("VEL3045", type, site, "The type contains too many other ones for JSON.");
            return None;
        }

        switch (type.Name)
        {
            case "Text" or "Bool" or "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal" or "Uuid" or "Date" or "Instant"
                or "Bytes" or "Secret":
                return "VelaJson" + type.Name;
            case "Option" or "List" or "Array" when type.TypeArguments is [var item]:
                return $"VelaJson{type.Name}<{CSharpType(item)}, {JsonFormat(item, site, depth + 1)}>";
            case "HashMap" when type.TypeArguments is [{ Name: "Text" }, var mapped]:
                return $"VelaJsonMap<{CSharpType(mapped)}, {JsonFormat(mapped, site, depth + 1)}>";
        }

        _records.TryGetValue(type.Name, out var record);
        if (record is null && !(_enums.TryGetValue(type.Name, out var known) && !known.IsAlgebraic))
        {
            if (!type.IsUnknown)
            {
                Report("VEL3045", site, $"JSON cannot have a value of type {type}.",
                    "Use records, enums without data, lists, maps with Text keys, optional values and scalars.");
            }

            return None;
        }

        var name = JsonFormatName(CSharpType(type));
        _sharedUses++;
        if (_jsonFormats.TryAdd(name, string.Empty))
        {
            _jsonFormats[name] = record is null
                ? JsonEnumFormat(name, CSharpType(type), _enums[type.Name])
                : JsonRecordFormat(name, type, record, site, depth);
            CountContract(type, _jsonFormats[name].Length, site);
        }

        return name;
    }

    private static string JsonFormatName(string type)
    {
        var name = string.Concat(type.Select(static unit => char.IsLetterOrDigit(unit) || unit == '_' ? unit : '_'));
        if (name == type)
        {
            return "__VelaJson_" + name;
        }

        // Two types can give the same letters, such as the generic A<B_C> and A_B<C>.
        var hash = type.Aggregate(2166136261U, static (hash, unit) => unchecked((hash ^ unit) * 16777619U));
        return $"__VelaJson_{name}_{hash.ToString("x8", CultureInfo.InvariantCulture)}";
    }

    private static string JsonEnumFormat(string name, string type, EnumSymbol symbol) => $$"""
        internal readonly struct {{name}} : IVelaJson<{{type}}>
        {
            private static readonly {{JsonApi}}JsonEncodedText[] Names = VelaJson.Names({{string.Join(", ", symbol.Syntax.Members.Select(static member => QuoteString(member.Identifier.Text)))}});

            public static void Write({{JsonApi}}Utf8JsonWriter writer, {{type}} value) => writer.WriteStringValue(Names[(int)value]);

            public static bool Read(ref {{JsonApi}}Utf8JsonReader reader, ref VelaJsonInput input, out {{type}} value)
            {
                var isRead = VelaJson.ReadName(ref reader, ref input, Names, out var index);
                value = isRead ? ({{type}})index : default;
                return isRead;
            }
        }
        """;

    // One call for the name and the value has one check of the space that is left and not two.
    private static string JsonFieldWrite(string format, string name, string value) => format switch
    {
        "VelaJsonText" or "VelaJsonUuid" => $"writer.WriteString({name}, {value});",
        "VelaJsonBool" => $"writer.WriteBoolean({name}, {value});",
        "VelaJsonInt" or "VelaJsonUInt" or "VelaJsonLong" or "VelaJsonFloat" or "VelaJsonDouble" or "VelaJsonDecimal" => $"writer.WriteNumber({name}, {value});",
        _ => $"writer.WritePropertyName({name}); {format}.Write(writer, {value});"
    };

    private string JsonRecordFormat(string name, VelaType type, RecordSymbol record, TextSpan site, int depth)
    {
        const int BitsPerWord = 64;
        var substitutions = CreateGenericSubstitutions(record.GenericNames, [.. type.TypeArguments]);
        var code = CSharpType(type);
        var fields = new List<(string Name, string Member, string Type, string Format, bool IsRequired, string Check)>();
        foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
        {
            var text = field.Identifier.Text;
            if (field.Visibility?.Text is "private" or "internal")
            {
                Report("VEL3045", site, $"A public data contract cannot expose '{record.DisplayName}.{text}'.");
            }

            var fieldType = FieldType(field.Type, record.GenericNames, substitutions);
            var variable = "__field" + fields.Count.ToString(CultureInfo.InvariantCulture);
            var content = fieldType.IsOptional ? variable + ".Value" : variable;
            var check = string.Empty;
            foreach (var attribute in field.Attributes ?? [])
            {
                if (attribute.Name.Text == "required")
                {
                    check += Check($"string.IsNullOrWhiteSpace({content})", "it must not be empty");
                }
                else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is int maximum)
                {
                    var length = maximum.ToString(CultureInfo.InvariantCulture);
                    check += Check($"{content}.Length > {length}", $"it must have at most {length} characters");
                }
            }

            fields.Add((QuoteString(text), EscapeIdentifier(text), CSharpType(fieldType), JsonFormat(fieldType, field.Type.Span, depth + 1), !fieldType.IsOptional, check));

            string Check(string condition, string problem) =>
                $"\n                        if ({(fieldType.IsOptional ? variable + ".HasValue && " : "")}{condition}) {{ _ = input.Fail({QuoteString(problem)}); return input.In({QuoteString(text)}); }}";
        }

        var words = Enumerable.Range(0, (fields.Count + BitsPerWord - 1) / BitsPerWord).ToArray();
        string Lines(int spaces, IEnumerable<string> lines) => string.Join("\n" + new string(' ', spaces), lines);
        string Bit(int index) => $"1UL << {(index % BitsPerWord).ToString(CultureInfo.InvariantCulture)}";
        string Word(int index) => "__seen" + (index / BitsPerWord).ToString(CultureInfo.InvariantCulture);
        return $$"""
            internal readonly struct {{name}} : IVelaJson<{{code}}>
            {
                private static readonly {{JsonApi}}JsonEncodedText[] Names = VelaJson.Names({{string.Join(", ", fields.Select(static field => field.Name))}});

                public static void Write({{JsonApi}}Utf8JsonWriter writer, {{code}} value)
                {
                    VelaJson.RequireDepth(writer);
                    var names = Names;
                    writer.WriteStartObject();
                    {{Lines(8, fields.Select((field, index) => JsonFieldWrite(field.Format, $"names[{index.ToString(CultureInfo.InvariantCulture)}]", $"value.{field.Member}")))}}
                    writer.WriteEndObject();
                }

                public static bool Read(ref {{JsonApi}}Utf8JsonReader reader, ref VelaJsonInput input, out {{code}} value)
                {
                    value = default!;
                    if (reader.TokenType != {{JsonApi}}JsonTokenType.StartObject)
                    {
                        return input.Expected("an object");
                    }

                    {{Lines(8, fields.Select(static (field, index) => $"{field.Type} __field{index.ToString(CultureInfo.InvariantCulture)} = default!;"))}}
                    {{Lines(8, words.Select(static word => $"ulong __seen{word.ToString(CultureInfo.InvariantCulture)} = 0;"))}}
                    var names = Names;
                    var next = 0;
                    while (reader.Read() && reader.TokenType == {{JsonApi}}JsonTokenType.PropertyName)
                    {
                        var index = VelaJsonInput.Find(ref reader, names, next);
                        if (index < 0)
                        {
                            if (!input.Skip(ref reader)) { return false; }
                            continue;
                        }

                        _ = reader.Read();
                        switch (index)
                        {
                            {{Lines(16, fields.SelectMany((field, index) => new[]
                            {
                                $"case {index.ToString(CultureInfo.InvariantCulture)}:",
                                $"    if (({Word(index)} & ({Bit(index)})) != 0) {{ return input.Repeated({field.Name}); }}",
                                $"    if (!{field.Format}.Read(ref reader, ref input, out __field{index.ToString(CultureInfo.InvariantCulture)})) {{ return input.In({field.Name}); }}{field.Check}",
                                $"    {Word(index)} |= {Bit(index)};",
                                "    break;"
                            }))}}
                        }

                        next = index + 1;
                    }

                    {{Lines(8, fields.Select((field, index) => (field, index)).Where(static item => item.field.IsRequired)
                        .Select(item => $"if (({Word(item.index)} & ({Bit(item.index)})) == 0) {{ return input.Missing({item.field.Name}); }}"))}}
                    value = new {{code}}({{string.Join(", ", fields.Select(static (_, index) => "__field" + index.ToString(CultureInfo.InvariantCulture)))}});
                    return true;
                }
            }
            """;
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
            return CountContract(QuoteString(JsonSchema(resolved, type.Span)), type.Span);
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

    /// <summary>Returns the schema of a type for the OpenAPI document of a server, whose version is 3.0.3.</summary>
    private string JsonSchema(VelaType type, TextSpan span)
    {
        if (type.Name is not ("List" or "Array" or "HashMap") && !_records.ContainsKey(type.Name))
        {
            Report("VEL3045", span, $"Expected a record, a list or a map, received {type}.");
            return "{}";
        }

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var nodes = 0;
        return Visit(type, span, 0).ToJsonString(new() { MaxDepth = 128 });

        JsonObject Visit(VelaType current, TextSpan site, int depth)
        {
            if (++nodes > 2048 || depth > 32 || _sizeError is not null)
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
                    return new() { ["type"] = "string" };
                case "Uuid":
                    return new() { ["type"] = "string", ["format"] = "uuid" };
                case "Date":
                    return new() { ["type"] = "string", ["format"] = "date" };
                case "Instant":
                    return new() { ["type"] = "string", ["format"] = "date-time" };
                case "Secret":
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
                case "Option" when current.TypeArguments is [var content]:
                    var optional = Visit(content, site, depth + 1);
                    optional["nullable"] = true;

                    // An enum of a schema has every value that is allowed, and null is one of them.
                    (optional["enum"] as JsonArray)?.Add((JsonNode?)null);
                    return optional;
                case "HashMap" when current.TypeArguments is [{ Name: "Text" }, var mapped]:
                    return new() { ["type"] = "object", ["additionalProperties"] = Visit(mapped, site, depth + 1) };
                case "List" or "Array" when current.TypeArguments is [var item]:
                    return new() { ["type"] = "array", ["items"] = Visit(item, site, depth + 1) };
            }

            if (_enums.TryGetValue(current.Name, out var choice) && !choice.IsAlgebraic)
            {
                // Each field of the type has a node in memory for each member.
                CountContract(choice.Syntax.Members.Sum(static member => member.Identifier.Text.Length + 16), site);
                return new()
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray([.. choice.Syntax.Members.Select(static member => (JsonNode?)member.Identifier.Text)])
                };
            }

            if (!_records.TryGetValue(current.Name, out var record) || !visiting.Add(CSharpType(current)))
            {
                Report("VEL3045", site, $"Unsupported or recursive JSON type {current}.",
                    "Use records that do not contain themselves, enums without data, lists, maps with Text keys and scalars.");
                return new();
            }

            var substitutions = CreateGenericSubstitutions(record.GenericNames, [.. current.TypeArguments]);
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var field in record.Syntax.Members.OfType<RecordFieldSyntax>())
            {
                if (field.Visibility?.Text is "private" or "internal")
                {
                    Report("VEL3045", span, $"A public data contract cannot expose '{current.DisplayName}.{field.Identifier.Text}'.");
                }

                var fieldType = FieldType(field.Type, record.GenericNames, substitutions);
                var name = field.Identifier.Text;
                var schema = Visit(fieldType, field.Type.Span, depth + 1);
                foreach (var attribute in field.Attributes ?? [])
                {
                    if (attribute.Name.Text == "required")
                    {
                        schema["minLength"] = 1;
                        schema["pattern"] = @"\S";
                    }
                    else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is int max)
                    {
                        schema["maxLength"] = max;
                    }
                }

                properties[name] = schema;
                if (!fieldType.IsOptional)
                {
                    required.Add((JsonNode?)JsonValue.Create(name));
                }
            }

            visiting.Remove(CSharpType(current));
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

    private void EmitJsonFormats()
    {
        foreach (var line in _jsonFormats.Values.SelectMany(static code => code.ReplaceLineEndings("\n").Split('\n')))
        {
            _writer.WriteLine(line);
        }
    }
}
