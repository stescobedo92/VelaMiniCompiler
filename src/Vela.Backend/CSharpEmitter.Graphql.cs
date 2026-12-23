using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Core.Syntax;
using Vela.Core.Lexing;
using Vela.Core.Source;

namespace Vela.Backend;

/// <summary>
/// Typed GraphQL fields. Every Vela type that a schema uses becomes a static descriptor with delegates that read its
/// fields, so the server needs neither reflection nor code generated while it runs.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string GraphqlNamespace = "global::Vela.Http.Graphql.";
    private const string GraphqlHolder = "__VelaGraphql";

    // Static fields run in textual order, so a descriptor appears after the ones its constructor reads.
    private readonly List<string> _graphqlDescriptors = [];
    private readonly Dictionary<string, string> _graphqlReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VelaType> _graphqlNames = new(StringComparer.Ordinal);

    private ExpressionResult EmitGraphqlCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var types = call.TypeArguments.Count;
        if (types != 0 && operation.Text is not ("query" or "mutation" or "subscription" or "field" or "batch"))
        {
            Report("VEL3006", call.Span, $"Core module function '{operation.Text}' does not accept type arguments.");
        }

        return operation.Text switch
        {
            "create_schema" => EmitCoreFunction(call, operation, arguments, VelaType.GraphqlSchema, [], _ => "VelaGraphql.CreateSchema()"),
            "query" when types == 0 => EmitGraphqlFieldCallback(call, arguments, "query", CreateFunctionType([], VelaType.Text), "Query"),
            "query_args" => EmitGraphqlFieldCallback(call, arguments, "query_args", CreateFunctionType([VelaType.Text], VelaType.Text), "QueryArgs"),
            "mutation" when types == 0 => EmitGraphqlFieldCallback(call, arguments, "mutation", CreateFunctionType([VelaType.Text], VelaType.Text), "Mutation"),
            "query" or "mutation" or "subscription" or "field" or "batch" => EmitGraphqlField(call, operation, arguments),
            "mount" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.GraphqlSchema], values => $"VelaGraphql.Mount({values[0]}, {values[1]}, {values[2]})"),
            "limits" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GraphqlSchema, VelaType.Int, VelaType.Int, VelaType.Int], values => $"{values[0]}.Limit({values[1]}, {values[2]}, {values[3]})"),
            "introspection" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GraphqlSchema, VelaType.Bool], values => $"{values[0]}.Introspection({values[1]})"),
            "on_error" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GraphqlSchema, CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Unit)], values => $"{values[0]}.OnError({values[1]})"),
            "sdl" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GraphqlSchema], values => $"{values[0]}.Sdl()"),
            "execute" when arguments.Length == 3 => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GraphqlSchema, VelaType.Text, VelaType.Text], values => $"{values[0]}.Execute({values[1]}, {values[2]})"),
            "execute" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GraphqlSchema, VelaType.Text], values => $"{values[0]}.Execute({values[1]})"),
            _ => ReportUnknownCoreOperation(operation, "vela.core.graphql")
        };
    }

    /// <summary>
    /// Emits <c>gql.query&lt;[Args,] Result&gt;(schema, name, handler[, description])</c> and its variants. <c>field</c> and
    /// <c>batch</c> take the parent record first.
    /// </summary>
    private ExpressionResult EmitGraphqlField(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var kind = operation.Text;
        var hasParent = kind is "field" or "batch";
        var minimum = hasParent ? 2 : 1;
        if (call.TypeArguments.Count < minimum || call.TypeArguments.Count > minimum + 1)
        {
            var prefix = hasParent ? "Parent, " : "";
            Report("VEL3006", call.Span, $"Expected graphql.{kind}<{prefix}Result> or graphql.{kind}<{prefix}Arguments, Result>.");
            return new ExpressionResult(VelaType.Unit, "");
        }

        var types = call.TypeArguments.Select(type => ResolveType(type, CurrentGenericNames, type.Span)).ToArray();
        if (types.Any(static type => type.IsUnknown))
        {
            return new ExpressionResult(VelaType.Unit, "");
        }

        // The descriptors are shared by the whole program.
        _sharedUses++;
        var parent = hasParent ? types[0] : null;
        var input = types.Length > minimum ? types[^2] : null;
        var result = types[^1];
        var parentCode = "";
        if (parent is not null)
        {
            if (!_records.ContainsKey(parent.Name))
            {
                Report("VEL3051", call.TypeArguments[0].Span, $"Fields can be added only to a record, not to '{parent}'.");
                return new ExpressionResult(VelaType.Unit, "");
            }

            parentCode = GraphqlOutput(parent, call.TypeArguments[0].Span);
        }

        if (input is not null && !_records.ContainsKey(input.Name))
        {
            Report("VEL3051", call.TypeArguments[^2].Span, $"The arguments of a GraphQL field are the fields of a record, not '{input}'.",
                "Declare a record with one field for each argument.");
            return new ExpressionResult(VelaType.Unit, "");
        }

        var inputCode = input is null ? "null" : GraphqlInput(input, call.TypeArguments[^2].Span);
        var outputCode = GraphqlOutput(result, call.TypeArguments[^1].Span);
        if (call.Arguments.Count > 1 && call.Arguments[1].Expression is LiteralExpressionSyntax { LiteralToken.Value: string name })
        {
            CheckGraphqlName(name, call.Arguments[1].Span);
        }

        // What the handler returns when neither Result nor Future wraps it.
        var value = kind switch
        {
            "batch" => new VelaType("List", [result]),
            "subscription" => new VelaType("Channel", [result]),
            _ => result
        };
        var parameters = new List<VelaType>();
        if (parent is not null)
        {
            parameters.Add(kind == "batch" ? new VelaType("List", [parent]) : parent);
        }

        if (input is not null)
        {
            parameters.Add(input);
        }

        var handler = arguments.Length > 2 ? arguments[2].Type : VelaType.Unknown;
        var body = handler.IsUnknown ? "default" : GraphqlHandlerCall(call, kind, handler, parameters, value);
        var handlerCode = CSharpType(handler);
        var inputType = input is null ? GraphqlNamespace + "GraphqlNoArguments" : CSharpType(input);
        var rootOrParent = parent is null ? GraphqlNamespace + "GraphqlRoot" : CSharpType(parent);
        var generics = kind == "subscription"
            ? $"GraphqlSubscription<{handlerCode}, {inputType}, {CSharpType(result)}>"
            : $"{(kind == "batch" ? "GraphqlBatch" : "GraphqlResolver")}<{rootOrParent}, {handlerCode}, {inputType}, {CSharpType(result)}>";
        var method = kind switch { "query" => "AddQuery(", "mutation" => "AddMutation(", "subscription" => "AddSubscription(", _ => $"AddField({parentCode}, " };

        VelaType[] expected = arguments.Length > 3
            ? [VelaType.GraphqlSchema, VelaType.Text, handler, VelaType.Text]
            : [VelaType.GraphqlSchema, VelaType.Text, handler];
        return EmitCoreFunction(call, operation, arguments, VelaType.Unit, expected, values =>
            $"{values[0]}.{method}new {GraphqlNamespace}{generics}({values[1]}, {outputCode}, {inputCode}, {values[2]}, {body}{(values.Length > 3 ? ", " + values[3] : "")}))");
    }

    /// <summary>Checks the handler and returns a lambda that calls it and gives every result the same shape.</summary>
    private string GraphqlHandlerCall(CallExpressionSyntax call, string kind, VelaType handler, List<VelaType> parameters, VelaType value)
    {
        var actual = handler.Name == "Fn" ? handler.TypeArguments : [];
        var takesRequest = actual.Count == parameters.Count + 2 && actual[^2].IsSameAs(VelaType.HttpRequest);
        var isValid = actual.Count == parameters.Count + 1 || takesRequest;
        for (var index = 0; isValid && index < parameters.Count; index++)
        {
            isValid = actual[index].IsSameAs(parameters[index]);
        }

        var returned = isValid ? actual[^1] : VelaType.Unknown;
        var isAsync = returned.IsFuture;
        returned = isAsync ? returned.TypeArguments[0] : returned;
        var isResult = returned.Name == "Result" && returned.TypeArguments is [_, var error] && error.IsSameAs(VelaType.Text);
        returned = isResult ? returned.TypeArguments[0] : returned;
        if (!isValid || !returned.IsSameAs(value))
        {
            Report("VEL3002", call.Arguments[2].Span,
                $"The handler of 'graphql.{kind}' must be fn({string.Join(", ", parameters)}) -> {value}, but received '{handler}'.",
                $"It can also take an HttpRequest as its last parameter, and return Result<{value}, Text> or a Future.");
            return "default";
        }

        var passed = new List<string>();
        if (kind is "field" or "batch")
        {
            passed.Add("__p");
        }

        if (parameters.Count > passed.Count)
        {
            passed.Add("__a");
        }

        if (takesRequest)
        {
            passed.Add("__c.Request");
        }

        var invocation = $"__h({string.Join(", ", passed)})";
        var ok = $"Result.Ok<{CSharpType(value)}, string>";
        return (isAsync, isResult) switch
        {
            (true, false) => $"static async (__h, __p, __a, __c) => {ok}(await {invocation})",
            (false, false) => $"static (__h, __p, __a, __c) => new({ok}({invocation}))",
            _ => $"static (__h, __p, __a, __c) => new({invocation})"
        };
    }

    /// <summary>Returns the descriptor that writes values of <paramref name="type"/>.</summary>
    private string GraphqlOutput(VelaType type, TextSpan span)
    {
        if (IsGraphqlScalar(type))
        {
            return $"{GraphqlNamespace}GraphqlScalars.{type.Name}";
        }

        var code = CSharpType(type);
        if (_graphqlReferences.TryGetValue(code, out var known))
        {
            return known;
        }

        if (type.Name is "List" or "Option" && type.TypeArguments is [var item])
        {
            var inner = GraphqlOutput(item, span);
            return AddGraphqlDescriptor(code, $"Graphql{type.Name}<{CSharpType(item)}>", inner);
        }

        if (HasMoreLevels(type, MaximumTypeLevels))
        {
            return ReportEndlessGraphqlType(type, span);
        }

        if (_records.TryGetValue(type.Name, out var record))
        {
            var fields = GraphqlFields(type, record, span);
            var name = GraphqlName(type, record.Syntax.Identifier, "", span);
            return AddGraphqlDescriptor(code, $"GraphqlObject<{code}>", () => $"{name}, {GraphqlDescription(record.Syntax.Documentation)}, static () => [" +
                string.Join(", ", fields.Select(field =>
                    $"new {GraphqlNamespace}GraphqlProperty<{code}, {CSharpType(field.Type)}>({QuoteString(field.Syntax.Identifier.Text)}, " +
                    $"{GraphqlOutput(field.Type, field.Syntax.Type.Span)}, static __v => __v.{EscapeIdentifier(field.Syntax.Identifier.Text)}, " +
                    $"{GraphqlDescription(field.Syntax.Documentation)}, {GraphqlDeprecation(field.Syntax.Attributes)})")) + "]");
        }

        if (!_enums.TryGetValue(type.Name, out var symbol))
        {
            return ReportGraphqlType(type, span);
        }

        if (!symbol.IsAlgebraic)
        {
            var name = GraphqlName(type, symbol.Syntax.Identifier, "", span);
            foreach (var member in symbol.Syntax.Members)
            {
                CheckGraphqlName(member.Identifier.Text, span);
            }

            return AddGraphqlDescriptor(code, $"GraphqlEnum<{code}>", $"{name}, {GraphqlDescription(symbol.Syntax.Documentation)}, [" +
                string.Join(", ", symbol.Syntax.Members.Select(static member =>
                    $"new({QuoteString(member.Identifier.Text)}, {GraphqlDescription(member.Documentation)}, {GraphqlDeprecation(member.Attributes)})")) +
                "], static __v => (int)__v");
        }

        // GraphQL has no unions of scalars or of the same record twice.
        var variants = symbol.Syntax.Members.Select(member => GetAlgebraicLayout(symbol).Variants[member.Identifier.Text]).ToArray();
        if (variants.Any(variant => variant.FieldTypes is not [var member] || !_records.ContainsKey(member.Name)) ||
            variants.Select(static variant => CSharpType(variant.FieldTypes[0])).Distinct(StringComparer.Ordinal).Count() != variants.Length)
        {
            Report("VEL3051", span, $"'{type}' cannot be a GraphQL union.", "Give every variant exactly one field, each with a different record.");
            return "default!";
        }

        var unionName = GraphqlName(type, symbol.Syntax.Identifier, "", span);
        return AddGraphqlDescriptor(code, $"GraphqlUnion<{code}>", () => $"{unionName}, {GraphqlDescription(symbol.Syntax.Documentation)}, static () => [" +
            string.Join(", ", variants.Select(variant =>
                $"new {GraphqlNamespace}GraphqlVariant<{code}, {CSharpType(variant.FieldTypes[0])}>({GraphqlOutput(variant.FieldTypes[0], span)}, static __v => __v.{variant.SlotNames[0]})")) +
            "], static __v => (int)__v.__velaCase");
    }

    /// <summary>Returns the descriptor that reads values of <paramref name="type"/> from arguments and variables.</summary>
    private string GraphqlInput(VelaType type, TextSpan span)
    {
        if (IsGraphqlScalar(type))
        {
            return $"{GraphqlNamespace}GraphqlScalars.{type.Name}Input";
        }

        var code = CSharpType(type);
        var key = "in " + code;
        if (_graphqlReferences.TryGetValue(key, out var known))
        {
            return known;
        }

        if (type.Name is "List" or "Option" && type.TypeArguments is [var item])
        {
            var inner = GraphqlInput(item, span);
            return AddGraphqlDescriptor(key, $"Graphql{type.Name}Input<{CSharpType(item)}>", inner);
        }

        if (HasMoreLevels(type, MaximumTypeLevels))
        {
            return ReportEndlessGraphqlType(type, span);
        }

        if (_enums.TryGetValue(type.Name, out var symbol) && !symbol.IsAlgebraic)
        {
            var output = GraphqlOutput(type, span);
            return AddGraphqlDescriptor(key, $"GraphqlEnumInput<{code}>", $"{output}, static __i => ({code})__i");
        }

        if (!_records.TryGetValue(type.Name, out var record))
        {
            return ReportGraphqlType(type, span);
        }

        if (RequiresItself(type, type, []))
        {
            Report("VEL3051", span, $"No value of '{type}' can be written, because it always contains another one.", "Make the recursive field optional or a list.");
            return "default!";
        }

        var fields = GraphqlFields(type, record, span);
        var suffix = record.Syntax.Identifier.Text.EndsWith("Input", StringComparison.Ordinal) ? "" : "Input";
        var name = GraphqlName(type, record.Syntax.Identifier, suffix, span);
        return AddGraphqlDescriptor(key, $"GraphqlInputObject<{code}>", () =>
        {
            var types = fields.Select(field => GraphqlInput(field.Type, field.Syntax.Type.Span)).ToArray();
            var descriptions = fields.Select((field, index) =>
            {
                var isRequired = field.Syntax.Attributes?.Any(static attribute => attribute.Name.Text == "required") == true;
                var maximum = field.Syntax.Attributes?.FirstOrDefault(static attribute => attribute.Name.Text == "max_length") is { } attribute ? MaxLength(attribute) : null;
                return $"new({QuoteString(field.Syntax.Identifier.Text)}, {types[index]}.Type, {GraphqlDescription(field.Syntax.Documentation)}, {GraphqlDeprecation(field.Syntax.Attributes)}" +
                    (isRequired ? ", IsRequiredText: true" : "") +
                    (maximum is { } length ? ", MaximumLength: " + length.ToString(CultureInfo.InvariantCulture) : "") + ")";
            });
            var values = types.Select(static (input, index) => $"__r.Read({index.ToString(CultureInfo.InvariantCulture)}, {input})");
            return $"{name}, {GraphqlDescription(record.Syntax.Documentation)}, static () => [{string.Join(", ", descriptions)}], static __r => new {code}({string.Join(", ", values)})";
        });
    }

    private (RecordFieldSyntax Syntax, VelaType Type)[] GraphqlFields(VelaType type, RecordSymbol record, TextSpan span)
    {
        var fields = ContractFields(type, record, span);
        if (fields.Length == 0)
        {
            Report("VEL3051", span, $"The record '{type}' has no fields, and a GraphQL type needs at least one.");
        }

        foreach (var (field, _) in fields)
        {
            CheckGraphqlName(field.Identifier.Text, span);
        }

        return fields;
    }

    /// <summary>Returns the fields of a record that a client sees, with the type arguments of <paramref name="type"/>.</summary>
    private (RecordFieldSyntax Syntax, VelaType Type)[] ContractFields(VelaType type, RecordSymbol record, TextSpan span)
    {
        var substitutions = CreateGenericSubstitutions(record.GenericNames, [.. type.TypeArguments]);
        var fields = record.Syntax.Members.OfType<RecordFieldSyntax>()
            .Select(field => (field, ResolveType(field.Type, record.GenericNames, field.Type.Span).Substitute(substitutions))).ToArray();
        foreach (var (field, _) in fields)
        {
            if (field.Visibility?.Text is "private" or "internal")
            {
                Report("VEL3045", span, $"A public data contract cannot expose '{type}.{field.Identifier.Text}'.");
            }
        }

        return fields;
    }

    /// <summary>Returns whether a type has more than some levels of type arguments. A list of a list has two.</summary>
    private static bool HasMoreLevels(VelaType type, int levels) =>
        type.TypeArguments.Any(argument => levels == 0 || HasMoreLevels(argument, levels - 1));

    /// <summary>Returns whether a value of <paramref name="type"/> always contains one of <paramref name="target"/>.</summary>
    private bool RequiresItself(VelaType type, VelaType target, HashSet<string> visited)
    {
        if (!_records.TryGetValue(type.Name, out var record) || !visited.Add(CSharpType(type)))
        {
            return false;
        }

        if (HasMoreLevels(type, MaximumTypeLevels))
        {
            // Each value contains one of a larger type, which never ends.
            return true;
        }

        var substitutions = CreateGenericSubstitutions(record.GenericNames, [.. type.TypeArguments]);
        return record.Syntax.Members.OfType<RecordFieldSyntax>().Any(field =>
        {
            var fieldType = ResolveType(field.Type, record.GenericNames, field.Type.Span).Substitute(substitutions);
            return fieldType.IsSameAs(target) || RequiresItself(fieldType, target, visited);
        });
    }

    private string AddGraphqlDescriptor(string key, string type, string arguments) => AddGraphqlDescriptor(key, type, () => arguments);

    /// <summary>Reserves the position before <paramref name="arguments"/> runs, because it can need this same descriptor.</summary>
    private string AddGraphqlDescriptor(string key, string type, Func<string> arguments)
    {
        // The type inside a list or an option can contain that same list or option.
        if (_graphqlReferences.TryGetValue(key, out var known))
        {
            return known;
        }

        var index = _graphqlDescriptors.Count;
        var name = "T" + index.ToString(CultureInfo.InvariantCulture);
        _graphqlDescriptors.Add("");
        _graphqlReferences.Add(key, $"{GraphqlHolder}.{name}");
        _graphqlDescriptors[index] = $"internal static readonly {GraphqlNamespace}{type} {name} = new({arguments()});";
        return $"{GraphqlHolder}.{name}";
    }

    /// <summary>Returns the name of a type in the schema, and reports a name that another type has.</summary>
    private string GraphqlName(VelaType type, SyntaxToken identifier, string suffix, TextSpan span)
    {
        var name = SimpleTypeName(type) + suffix;
        CheckGraphqlName(name, span);
        if (!_graphqlNames.TryAdd(name, type) && !_graphqlNames[name].IsSameAs(type) ||
            name is "Query" or "Mutation" or "Subscription" or "Int" or "Float" or "String" or "Boolean" or "ID" or "Long" or "UInt" or "Decimal" or "Date" or "Bytes" or "JSON")
        {
            Report("VEL3051", span, $"The GraphQL schema already has a type named '{name}'.", $"Rename '{identifier.Text}', or return another record.");
        }

        return QuoteString(name);
    }

    /// <summary>Names a type without its module. <c>Page&lt;Order&gt;</c> becomes <c>PageOfOrder</c>.</summary>
    private string SimpleTypeName(VelaType type)
    {
        var simple = _records.TryGetValue(type.Name, out var record) ? record.Syntax.Identifier.Text
            : _enums.TryGetValue(type.Name, out var symbol) ? symbol.Syntax.Identifier.Text : type.Name;
        return type.TypeArguments.Count == 0 ? simple : $"{simple}Of{string.Join("And", type.TypeArguments.Select(SimpleTypeName))}";
    }

    private void CheckGraphqlName(string name, TextSpan span)
    {
        if (!GraphqlNamePattern().IsMatch(name))
        {
            Report("VEL3051", span, $"'{name}' is not a valid GraphQL name.", "Use ASCII letters, digits, and '_', without two underscores at the start.");
        }
    }

    private string ReportEndlessGraphqlType(VelaType type, TextSpan span)
    {
        Report("VEL3051", span, $"The generic type '{type.Name}' contains itself with a larger type each time, so its schema never ends.", "Use the same type arguments in the recursive field.");
        return "default!";
    }

    private string ReportGraphqlType(VelaType type, TextSpan span)
    {
        if (!type.IsUnknown)
        {
            Report("VEL3051", span, $"GraphQL has no type for '{type}'.", "Use scalars, enums, records, List, and Option.");
        }

        return "default!";
    }

    private static bool IsGraphqlScalar(VelaType type) =>
        type.Name is "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal" or "Bool" or "Text" or "Uuid" or "Date" or "Bytes";

    private static string GraphqlDescription(DocumentationCommentSyntax? documentation) =>
        documentation?.Text is { Length: > 0 } text ? QuoteString(text) : "null";

    private static string GraphqlDeprecation(IReadOnlyList<AttributeSyntax>? attributes) =>
        attributes?.FirstOrDefault(static attribute => attribute.Name.Text == "deprecated") is { } deprecated
            ? deprecated.Arguments is [LiteralExpressionSyntax { LiteralToken.Value: string reason }] ? QuoteString(reason) : "\"\""
            : "null";

    private void EmitGraphqlTypes()
    {
        if (_graphqlDescriptors.Count == 0)
        {
            return;
        }

        _writer.WriteLine($"internal static class {GraphqlHolder}");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var descriptor in _graphqlDescriptors)
        {
            _writer.WriteLine(descriptor);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    [GeneratedRegex(@"\A(?!__)[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex GraphqlNamePattern();
}
