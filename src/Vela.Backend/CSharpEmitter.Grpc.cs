using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Typed gRPC methods. Every message becomes a structure with the code that reads and writes its fields, and a text with
/// its definition in a <c>.proto</c> file, so the program needs neither <c>protoc</c> nor reflection.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string GrpcHolder = "__VelaGrpc";
    private const string ProtoNamespace = "global::Vela.Grpc.Protobuf.";
    private const string ProtoEmpty = $"{ProtoNamespace}ProtoMessage<{ProtoNamespace}ProtoEmpty, bool>, bool";
    private const int MaximumFieldNumber = 536_870_911;

    // Nobody writes a type with so many, but one that contains itself with a larger type has more in each step.
    private const int MaximumTypeLevels = 8;

    private static readonly string[] GrpcCodes =
    [
        "CANCELLED", "UNKNOWN", "INVALID_ARGUMENT", "DEADLINE_EXCEEDED", "NOT_FOUND", "ALREADY_EXISTS", "PERMISSION_DENIED", "RESOURCE_EXHAUSTED",
        "FAILED_PRECONDITION", "ABORTED", "OUT_OF_RANGE", "UNIMPLEMENTED", "INTERNAL", "UNAVAILABLE", "DATA_LOSS", "UNAUTHENTICATED"
    ];

    // The definitions go before the codecs that read them, and the codecs before the methods.
    private readonly List<string> _grpcTypes = [];
    private readonly List<string> _grpcDefinitions = [];
    private readonly List<string> _grpcCodecs = [];
    private readonly List<string> _grpcEndpoints = [];
    private readonly Dictionary<string, GrpcType> _grpcReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _grpcMembers = new(StringComparer.Ordinal);

    // Messages, enums, and the values of the enums share one scope in Protobuf.
    private readonly HashSet<string> _grpcNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextSpan> _grpcServices = new(StringComparer.Ordinal);

    private ExpressionResult EmitGrpcCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (call.TypeArguments.Count != 0 && operation.Text is not ("unary" or "server_stream" or "client_stream" or "duplex" or "call_async" or "read" or "open"))
        {
            Report("VEL3006", call.Span, $"Core module function '{operation.Text}' does not accept type arguments.");
        }

        var check = new VelaType("Option", [VelaType.GrpcError]);
        return operation.Text switch
        {
            "create_server" => EmitLocatedFunction(call, operation, arguments, VelaType.GrpcServer, [VelaType.Text, VelaType.Int], values => $"VelaGrpc.CreateServer({values[0]}, {values[1]})"),
            "map" => EmitGrpcMapCallback(call, arguments),
            "unary" or "server_stream" or "client_stream" or "duplex" => EmitGrpcMethod(call, operation, arguments),
            "before" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, CreateFunctionType([VelaType.GrpcCall], check)], values => $"{values[0]}.Before({values[1]})"),
            "before_async" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, CreateFunctionType([VelaType.GrpcCall], new VelaType("Future", [check]))], values => $"{values[0]}.BeforeAsync({values[1]})"),
            "use_tls" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, VelaType.Text, VelaType.Text], values => $"{values[0]}.UseTls({values[1]}, {values[2]})"),
            "set_max_message" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, VelaType.Int], values => $"{values[0]}.SetMaxMessageBytes({values[1]})"),
            "on_error" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Unit)], values => $"{values[0]}.OnError({values[1]})"),
            "health" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer], values => $"{values[0]}.Health()"),
            "set_health" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, VelaType.Text, VelaType.Bool], values => $"{values[0]}.SetHealth({values[1]}, {values[2]})"),
            "proto" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GrpcServer, VelaType.Text], values => $"{values[0]}.Proto({values[1]})"),
            "start" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.GrpcServer], values => $"VelaGrpc.Start({values[0]})"),
            "run" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.GrpcServer], values => $"VelaGrpc.Run({values[0]})"),
            "stop" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer], values => $"VelaGrpc.Stop({values[0]})"),
            "header" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GrpcCall, VelaType.Text], values => $"{values[0]}.Header({values[1]})"),
            "trailer" => EmitLocatedFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcCall, VelaType.Text, VelaType.Text], values => $"{values[0]}.Trailer({values[1]}, {values[2]})"),
            "error" => EmitGrpcError(call, operation, arguments),
            "connect" => EmitLocatedFunction(call, operation, arguments, VelaType.GrpcClient, [VelaType.Text], values => $"GrpcClient.Connect({values[0]})"),
            "connect_tls" => EmitLocatedFunction(call, operation, arguments, VelaType.GrpcClient, [VelaType.Text, VelaType.Text], values => $"GrpcClient.ConnectTls({values[0]}, {values[1]})"),
            "close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcClient], values => $"{values[0]}.Dispose()"),
            "call_async" or "read" or "open" => EmitGrpcClientCall(call, operation, arguments),
            "client_call" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Text, VelaType.Text], values => $"VelaGrpc.ClientCall({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
            _ => ReportUnknownCoreOperation(operation, "vela.core.grpc")
        };
    }

    private ExpressionResult EmitGrpcError(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (call.Arguments is [{ Expression: LiteralExpressionSyntax { LiteralToken.Value: string code } }, ..] && !GrpcCodes.Contains(code, StringComparer.Ordinal))
        {
            Report("VEL3052", call.Arguments[0].Span, $"'{code}' is not an error code of gRPC.", $"Use one of {string.Join(", ", GrpcCodes)}.");
        }

        return EmitLocatedFunction(call, operation, arguments, VelaType.GrpcError, [VelaType.Text, VelaType.Text], values => $"GrpcError.Create({values[0]}, {values[1]})");
    }

    /// <summary>Emits <c>grpc.unary&lt;Request, Response&gt;(server, method, handler)</c> and the methods with streams.</summary>
    private ExpressionResult EmitGrpcMethod(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var (kind, member) = operation.Text switch
        {
            "unary" => ("Unary", "Unary"),
            "server_stream" => ("ServerStream", "ServerStream"),
            "client_stream" => ("ClientStream", "ClientStream"),
            _ => ("Duplex", "Duplex")
        };
        if (GrpcEndpoint(call, operation, kind) is not var (request, response, endpoint))
        {
            return new ExpressionResult(VelaType.Unit, "");
        }

        var handler = arguments.Length > 2 ? arguments[2].Type : VelaType.Unknown;
        var body = handler.IsUnknown ? "default" : GrpcHandlerCall(call, operation.Text, handler, request, response);
        return EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GrpcServer, VelaType.Text, handler], values =>
            $"{values[0]}.{member}<{CSharpType(handler)}, {CSharpType(request)}, {CSharpType(response)}>({endpoint}, {values[2]}, {body})");
    }

    /// <summary>Checks the handler and returns a lambda that calls it and gives every result the same shape.</summary>
    private string GrpcHandlerCall(CallExpressionSyntax call, string kind, VelaType handler, VelaType request, VelaType response)
    {
        static VelaType Channel(VelaType type) => new("Channel", [type]);
        VelaType[] parameters = kind switch
        {
            "unary" => [request],
            "server_stream" => [request, Channel(response)],
            "client_stream" => [Channel(request)],
            _ => [Channel(request), Channel(response)]
        };
        var actual = handler.Name == "Fn" ? handler.TypeArguments : [];
        var takesCall = actual.Count == parameters.Length + 2 && actual[^2].IsSameAs(VelaType.GrpcCall);
        var isValid = actual.Count == parameters.Length + 1 || takesCall;
        for (var index = 0; isValid && index < parameters.Length; index++)
        {
            isValid = actual[index].IsSameAs(parameters[index]);
        }

        // A method that writes a stream returns nothing or an error. The others return their response.
        var writes = kind is "server_stream" or "duplex";
        var returned = isValid ? actual[^1] : VelaType.Unknown;
        var isAsync = returned.IsFuture;
        returned = isAsync ? returned.TypeArguments[0] : returned;
        var hasError = returned.Name == (writes ? "Option" : "Result") && returned.TypeArguments[^1].IsSameAs(VelaType.GrpcError);
        var value = !hasError ? returned : writes ? VelaType.Unit : returned.TypeArguments[0];
        if (!isValid || !value.IsSameAs(writes ? VelaType.Unit : response) || (!isAsync && kind != "unary"))
        {
            var expected = kind switch { "unary" => $"{response}", "client_stream" => $"Future<{response}>", _ => "Future<Void>" };
            var failure = writes ? "Future<Option<GrpcError>>" : kind == "unary" ? $"Result<{response}, GrpcError> or a Future" : $"Future<Result<{response}, GrpcError>>";
            Report("VEL3002", call.Arguments[2].Span,
                $"The handler of 'grpc.{kind}' must be fn({string.Join(", ", parameters.Select(static type => type.ToString()))}) -> {expected}, but received '{handler}'.",
                $"It can also take a GrpcCall as its last parameter, and return {failure}.");
            return "default";
        }

        var names = kind switch { "unary" => "__q", "server_stream" => "__q, __o", "client_stream" => "__q", _ => "__q, __o" };
        var invocation = $"__h({names}{(takesCall ? ", __c" : "")})";
        var lambda = $"(__h, {names}, __c) =>";
        if (hasError)
        {
            return kind == "unary" ? $"static {lambda} new({invocation})" : $"static {lambda} {invocation}";
        }

        var ok = $"Result.Ok<{CSharpType(response)}, GrpcError>";
        return (writes, isAsync) switch
        {
            (true, _) => $"static async {lambda} {{ await {invocation}; return Option.None<GrpcError>(); }}",
            (false, true) => $"static async {lambda} {ok}(await {invocation})",
            _ => $"static {lambda} new({ok}({invocation}))"
        };
    }

    /// <summary>Emits a call of a client. The time limit and the headers can have a name.</summary>
    private ExpressionResult EmitGrpcClientCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var (kind, member) = operation.Text switch { "call_async" => ("Unary", "CallAsync"), "read" => ("ServerStream", "Read"), _ => ("Duplex", "Open") };
        if (GrpcEndpoint(call, operation, kind) is not var (request, response, endpoint))
        {
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var parameters = new List<CoreParameter> { new("client", VelaType.GrpcClient, null), new("method", VelaType.Text, null) };
        if (kind != "Duplex")
        {
            parameters.Add(new("request", request, null));
        }

        // A stream can stay open for days, but a call that never ends is a mistake.
        parameters.Add(new("timeout_ms", VelaType.Int, kind == "Unary" ? "30000" : "0"));
        parameters.Add(new("headers", new VelaType("HashMap", [VelaType.Text, VelaType.Text]), "null"));
        var values = BindNamedCoreArguments(call, operation, arguments, parameters);
        var result = kind == "Unary"
            ? new VelaType("Future", [new VelaType("Result", [response, VelaType.GrpcError])])
            : new VelaType("GrpcStream", [request, response]);
        return new ExpressionResult(result, $"{values[0]}.{member}({endpoint}, {string.Join(", ", values.Skip(2))})");
    }

    private ExpressionResult EmitGrpcStreamMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var (request, response) = (receiver.Type.TypeArguments[0], receiver.Type.TypeArguments[1]);
        return member.Text switch
        {
            "send_async" => EmitCollectionOperation(call, receiver, member, "SendAsync", new VelaType("Future", [VelaType.Bool]), arguments, [request]),
            "finish_async" => EmitCollectionOperation(call, receiver, member, "FinishAsync", new VelaType("Future", [VelaType.Unit]), arguments, []),
            "next_async" => EmitCollectionOperation(call, receiver, member, "NextAsync",
                new VelaType("Future", [new VelaType("Result", [new VelaType("Option", [response]), VelaType.GrpcError])]), arguments, []),
            "cancel" => EmitCollectionOperation(call, receiver, member, "Dispose", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    /// <summary>Returns the messages of a method and the field that describes it, or nothing after reporting a mistake.</summary>
    private (VelaType Request, VelaType Response, string Endpoint)? GrpcEndpoint(CallExpressionSyntax call, SyntaxToken operation, string kind)
    {
        if (call.TypeArguments.Count != 2)
        {
            Report("VEL3006", call.Span, $"Expected grpc.{operation.Text}<Request, Response>.");
            return null;
        }

        var types = call.TypeArguments.Select(type => ResolveWrittenType(type, type.Span)).ToArray();
        if (types.Any(static type => type.IsUnknown))
        {
            return null;
        }

        // The messages and the methods are shared by the whole program.
        _sharedUses++;
        for (var index = 0; index < 2; index++)
        {
            if (!_records.ContainsKey(types[index].Name))
            {
                Report("VEL3052", call.TypeArguments[index].Span, $"A gRPC message must be a record, not '{types[index]}'.", "Declare a record with one field for each value.");
                return null;
            }
        }

        if (call.Arguments.Count < 2)
        {
            Report("VEL3006", call.Span, $"Core function 'grpc.{operation.Text}' needs the name of the method as its second argument.");
            return null;
        }

        if (call.Arguments[1].Expression is not LiteralExpressionSyntax { LiteralToken.Value: string name } || !GrpcMethodPattern().IsMatch(name))
        {
            Report("VEL3052", call.Arguments[1].Span, "The method must be a literal text such as \"shop.Orders/Get\".", "Write the package, the service, and the method.");
            return null;
        }

        _grpcServices.TryAdd(name[(name.LastIndexOf('.', name.IndexOf('/')) + 1)..name.IndexOf('/')], call.Arguments[1].Span);
        var codecs = types.Select((type, index) => GrpcCodec(type, call.TypeArguments[index].Span)).ToArray();
        var endpoint = AddGrpcMember(_grpcEndpoints, "E", $"GrpcEndpoint<{CSharpType(types[0])}, {CSharpType(types[1])}>",
            $"({QuoteString(name)}, GrpcKind.{kind}, {codecs[0]}, {codecs[1]})");
        return (types[0], types[1], endpoint);
    }

    private string GrpcCodec(VelaType type, TextSpan span)
    {
        var message = GrpcMessage(type, span);
        return AddGrpcMember(_grpcCodecs, "C", $"GrpcCodec<{CSharpType(type)}>",
            $" = GrpcCodec.Create<{message.Structure}, {CSharpType(type)}>({QuoteString(message.Name)}, {message.Definition});");
    }

    /// <summary>Adds a static field, or returns the equal one that exists. Text that starts with a parenthesis is a constructor call.</summary>
    private string AddGrpcMember(List<string> members, string prefix, string type, string value)
    {
        var key = type + value;
        if (!_grpcMembers.TryGetValue(key, out var name))
        {
            name = prefix + members.Count.ToString(CultureInfo.InvariantCulture);
            _grpcMembers.Add(key, name);
            members.Add($"internal static readonly {type} {name}{(value.StartsWith('(') ? $" = new{value};" : value)}");
        }

        return $"{GrpcHolder}.{name}";
    }

    /// <summary>Returns how a value inside a message is read, written, and named in a <c>.proto</c> file.</summary>
    private GrpcType GrpcValue(VelaType type, TextSpan span)
    {
        var scalar = type.Name switch
        {
            "Int" => "int32",
            "UInt" => "uint32",
            "Long" => "int64",
            "Bool" => "bool",
            "Float" => "float",
            "Double" => "double",
            "Text" or "Uuid" or "Date" or "Decimal" => "string",
            "Bytes" => "bytes",
            _ => null
        };
        if (scalar is not null)
        {
            return new GrpcType(scalar, "", "", $"{ProtoNamespace}Proto{type.Name}", false);
        }

        if (_records.ContainsKey(type.Name) || _enums.ContainsKey(type.Name))
        {
            return GrpcMessage(type, span);
        }

        if (!type.IsUnknown)
        {
            var isNested = type.Name is "List" or "HashMap" or "Option";
            Report("VEL3052", span, isNested ? $"Protobuf cannot repeat, name, or leave out a '{type}' inside another value." : $"Protobuf has no type for '{type}'.",
                isNested ? "Put the inner value in a field of another record." : "Use scalars, enums, records, List, HashMap, and Option.");
        }

        return GrpcType.Invalid;
    }

    /// <summary>Returns the structure of a record or an enum. It exists before its fields, which can contain it again.</summary>
    private GrpcType GrpcMessage(VelaType type, TextSpan span)
    {
        if (_sizeError is not null)
        {
            return GrpcType.Invalid;
        }

        if (HasMoreLevels(type, MaximumTypeLevels))
        {
            ReportEndlessType("VEL3052", type, span, $"The generic type '{type.Name}' contains itself with a larger type each time, so its messages never end.", "Use the same type arguments in the recursive field.");
            return GrpcType.Invalid;
        }

        var code = CSharpType(type);
        if (_grpcReferences.TryGetValue(code, out var known))
        {
            return known;
        }

        var position = _grpcTypes.Count;
        var index = position.ToString(CultureInfo.InvariantCulture);
        var name = SimpleTypeName(type);
        var structure = $"{GrpcHolder}.M{index}";
        var isPlainEnum = _enums.TryGetValue(type.Name, out var symbol) && !symbol.IsAlgebraic;
        var message = new GrpcType(name, structure, $"{GrpcHolder}.D{index}", isPlainEnum ? structure : $"{ProtoNamespace}ProtoMessage<{structure}, {code}>", !isPlainEnum);
        _grpcReferences.Add(code, message);
        _grpcTypes.Add("");
        _grpcDefinitions.Add("");
        CheckProtoName(name, span);
        if (!_grpcNames.Add(name))
        {
            Report("VEL3052", span, $"The gRPC messages already have a type or a value named '{name}'.", "Rename one of them.");
        }

        if (isPlainEnum)
        {
            // Its values need no other type, and their names are taken before the ones of the next types.
            Write();
        }
        else
        {
            WriteContract(Write);
        }

        return message;

        void Write()
        {
            var (members, definition, used) = symbol is null ? GrpcRecord(type, code, span)
                : isPlainEnum ? GrpcEnum(symbol, code, span)
                : GrpcOneof(symbol, code, span);
            _grpcTypes[position] = $"internal readonly struct M{index} : {ProtoNamespace}{(isPlainEnum ? "IProtoCodec" : "IProtoMessage")}<{code}> {{ {members} }}";
            _grpcDefinitions[position] = $"internal static readonly GrpcDefinition D{index} = new({QuoteString(definition)}, static () => [{string.Join(", ", used.Where(static item => item.Definition.Length > 0).Select(static item => item.Definition).Distinct(StringComparer.Ordinal))}]);";
            CountContract(type, _grpcTypes[position].Length + _grpcDefinitions[position].Length, span);
        }
    }

    private (string Members, string Definition, List<GrpcType> Used) GrpcRecord(VelaType type, string code, TextSpan span)
    {
        var record = _records[type.Name];
        var fields = ContractFields(type, record, span);
        var jsonNames = new HashSet<string>(StringComparer.Ordinal);
        if (RequiresItself(type, span))
        {
            Report("VEL3052", span, $"No value of '{type}' can be written, because it always contains another one.", "Make the recursive field optional or a list.");
            return ("", "", []);
        }

        var numbers = GrpcNumbers([.. fields.Select(static field => (field.Syntax.Identifier, field.Syntax.Attributes))], $"'{type}'");
        var used = new List<GrpcType>();
        var (locals, cases, checks, values) = (new StringBuilder(), new StringBuilder(), new StringBuilder(), new List<string>());
        var writes = new List<(int Number, string Code)>();
        var definition = new StringBuilder(ProtoComment(record.Syntax.Documentation, "")).Append("message ").Append(SimpleTypeName(type)).Append(" {\n");
        foreach (var (index, (syntax, fieldType)) in fields.Index())
        {
            var fieldSpan = syntax.Type.Span;
            var name = syntax.Identifier.Text;
            CheckProtoName(name, syntax.Identifier.Span);
            CheckProtoDuplicate(jsonNames, ProtoJsonName(name), syntax.Identifier.Span);
            var number = numbers[index].ToString(CultureInfo.InvariantCulture);
            var local = "__" + index.ToString(CultureInfo.InvariantCulture);
            var member = $"__v.{EscapeIdentifier(name)}";
            var csharpType = CSharpType(fieldType);
            string proto, write, read, initial;
            var value = local;
            if (fieldType.Name == "List" && fieldType.TypeArguments is [var element])
            {
                var item = Use(GrpcValue(element, fieldSpan));
                var arguments = $"<{item.Codec}, {CSharpType(element)}>";
                (proto, initial) = ($"repeated {item.Name}", $"new {csharpType}()");
                (write, read) = ($"Repeated{arguments}({number}, {member})", $"__r.Repeated{arguments}({local})");
            }
            else if (fieldType.Name == "HashMap" && fieldType.TypeArguments is [var key, var mapped])
            {
                if (key.Name is not ("Int" or "UInt" or "Long" or "Bool" or "Text"))
                {
                    Report("VEL3052", fieldSpan, $"The key of a map cannot be '{key}' in Protobuf.", "Use Int, UInt, Long, Bool, or Text.");
                }

                var (keys, items) = (GrpcValue(key, fieldSpan), Use(GrpcValue(mapped, fieldSpan)));
                var arguments = $"<{keys.Codec}, {CSharpType(key)}, {items.Codec}, {CSharpType(mapped)}>";
                (proto, initial) = ($"map<{keys.Name}, {items.Name}>", $"VelaHashMap.ForInput<{CSharpType(key)}, {CSharpType(mapped)}>()");
                (write, read) = ($"Map{arguments}({number}, {member})", $"__r.Map{arguments}({local})");
            }
            else
            {
                var isOptional = fieldType.Name == "Option";
                var present = isOptional ? fieldType.TypeArguments[0] : fieldType;
                var item = Use(GrpcValue(present, fieldSpan));
                var arguments = $"<{item.Codec}, {CSharpType(present)}>";
                proto = (isOptional ? "optional " : "") + item.Name;
                write = $"{(isOptional ? "Optional" : "Field")}{arguments}({number}, {member})";

                // A message that did not arrive has its default fields, which are created only in that case.
                var hasPresence = isOptional || item.IsMessage;
                initial = hasPresence ? $"default(Option<{CSharpType(present)}>)" : fieldType.IsSameAs(VelaType.Text) ? "\"\"" : $"default({csharpType})";
                read = hasPresence ? $"{local} = Option.Some(__r.Value{arguments}())" : $"{local} = __r.Value{arguments}()";
                value = hasPresence && !isOptional ? $"{ProtoNamespace}ProtoFields.OrEmpty{arguments}({local})" : local;
            }

            locals.Append(CultureInfo.InvariantCulture, $"var {local} = {initial}; ");
            cases.Append(CultureInfo.InvariantCulture, $"case {number}: {read}; break; ");
            writes.Add((numbers[index], $"__w.{write}; "));
            values.Add(value);
            foreach (var attribute in syntax.Attributes ?? [])
            {
                if (attribute.Name.Text == "required")
                {
                    checks.Append(CultureInfo.InvariantCulture, $"{ProtoNamespace}ProtoFields.Required({QuoteString(name)}, {local}); ");
                }
                else if (attribute.Name.Text == "max_length" && MaxLength(attribute) is { } maximum)
                {
                    checks.Append(CultureInfo.InvariantCulture, $"{ProtoNamespace}ProtoFields.MaxLength({QuoteString(name)}, {local}, {maximum}); ");
                }
            }

            definition.Append(ProtoComment(syntax.Documentation, "  ")).Append(CultureInfo.InvariantCulture, $"  {proto} {name} = {number}{ProtoDeprecation(syntax.Attributes)};{ProtoFormat(fieldType, syntax.Attributes)}\n");
        }

        // The writer goes backwards, so the last field is the first one here.
        var members = $"public static void Write(ref {ProtoNamespace}ProtoWriter __w, {code} __v) {{ {string.Concat(writes.OrderByDescending(static item => item.Number).Select(static item => item.Code))}}} " +
            $"public static {code} Read(ref {ProtoNamespace}ProtoReader __r) {{ {locals}while (__r.Next(out var __n)) {{ switch (__n) {{ {cases}default: __r.Skip(); break; }} }} " +
            $"{checks}return new {code}({string.Join(", ", values)}); }}";
        return (members, definition.Append("}\n").ToString(), used);

        GrpcType Use(GrpcType item)
        {
            used.Add(item);
            return item;
        }
    }

    private (string Members, string Definition, List<GrpcType> Used) GrpcEnum(EnumSymbol symbol, string code, TextSpan span)
    {
        // The values share one scope with the ones of the other enums, so each one starts with the name of its enum.
        var name = symbol.Syntax.Identifier.Text;
        var prefix = ProtoSnakeCase(name) + "_";
        var definition = new StringBuilder(ProtoComment(symbol.Syntax.Documentation, "")).Append("enum ").Append(name).Append(" {\n");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, member) in symbol.Syntax.Members.Index())
        {
            var word = ProtoSnakeCase(member.Identifier.Text);
            var value = (prefix + word).ToUpperInvariant();
            CheckProtoName(value, span);
            if (CheckProtoDuplicate(_grpcNames, value, span))
            {
                CheckProtoDuplicate(names, ProtoJsonName(word), span);
            }

            definition.Append(ProtoComment(member.Documentation, "  ")).Append(CultureInfo.InvariantCulture, $"  {value} = {index}{ProtoDeprecation(member.Attributes)};\n");
        }

        var members = $"public static {ProtoNamespace}ProtoWire Wire => {ProtoNamespace}ProtoWire.Varint; public static {code} Empty => default; " +
            $"public static bool IsDefault({code} __v) => __v == default; " +
            $"public static void Write(ref {ProtoNamespace}ProtoWriter __w, {code} __v) => __w.Varint((ulong)(int)__v); " +
            $"public static {code} Read(ref {ProtoNamespace}ProtoReader __r) => ({code})__r.Enum({symbol.Syntax.Members.Count.ToString(CultureInfo.InvariantCulture)});";
        return (members, definition.Append("}\n").ToString(), []);
    }

    /// <summary>An enum with data is a message in which only one field can be present.</summary>
    private (string Members, string Definition, List<GrpcType> Used) GrpcOneof(EnumSymbol symbol, string code, TextSpan span)
    {
        var name = symbol.Syntax.Identifier.Text;
        var numbers = GrpcNumbers([.. symbol.Syntax.Members.Select(static member => (member.Identifier, member.Attributes))], $"'{symbol.DisplayName}'");
        var used = new List<GrpcType>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var jsonNames = new HashSet<string>(StringComparer.Ordinal);
        var (writes, cases, fields) = (new StringBuilder(), new StringBuilder(), new StringBuilder());
        foreach (var (index, member) in symbol.Syntax.Members.Index())
        {
            var variant = GetAlgebraicLayout(symbol).Variants[member.Identifier.Text];
            var field = ProtoSnakeCase(member.Identifier.Text);
            var number = numbers[index].ToString(CultureInfo.InvariantCulture);
            var target = EscapeIdentifier(member.Identifier.Text);
            CheckProtoName(field, member.Identifier.Span);
            CheckProtoDuplicate(jsonNames, ProtoJsonName(field), member.Identifier.Span);
            names.Add(field);
            if (variant.FieldTypes.Length > 1)
            {
                Report("VEL3052", span, $"The variant '{symbol.DisplayName}.{member.Identifier.Text}' has more than one value.", "Put its values in a record.");
                continue;
            }

            var proto = ".google.protobuf.Empty";
            if (variant.FieldTypes is [var type])
            {
                var item = GrpcValue(type, variant.Fields[0].Type.Span);
                used.Add(item);
                proto = item.Name;
                writes.Append(CultureInfo.InvariantCulture, $"case {code}.__VelaCase.{target}: __w.Always<{item.Codec}, {CSharpType(type)}>({number}, __v.{variant.SlotNames[0]}); break; ");
                cases.Append(CultureInfo.InvariantCulture, $"case {number}: __x = Option.Some({code}.{target}(__r.Value<{item.Codec}, {CSharpType(type)}>())); break; ");
            }
            else
            {
                writes.Append(CultureInfo.InvariantCulture, $"case {code}.__VelaCase.{target}: __w.Always<{ProtoEmpty}>({number}, true); break; ");
                cases.Append(CultureInfo.InvariantCulture, $"case {number}: __r.Value<{ProtoEmpty}>(); __x = Option.Some({code}.{target}); break; ");
            }

            fields.Append(ProtoComment(member.Documentation, "    ")).Append(CultureInfo.InvariantCulture, $"    {proto} {field} = {number}{ProtoDeprecation(member.Attributes)};\n");
        }

        var members = $"public static void Write(ref {ProtoNamespace}ProtoWriter __w, {code} __v) {{ switch (__v.__velaCase) {{ {writes}}} }} " +
            $"public static {code} Read(ref {ProtoNamespace}ProtoReader __r) {{ var __x = default(Option<{code}>); while (__r.Next(out var __n)) {{ switch (__n) {{ {cases}default: __r.Skip(); break; }} }} " +
            $"return __x.HasValue ? __x.Value : throw new {ProtoNamespace}ProtoException({QuoteString($"A '{name}' needs one of: {string.Join(", ", names)}.")}); }}";
        var group = "value";
        while (names.Contains(group))
        {
            group += "_case";
        }

        var definition = $"{ProtoComment(symbol.Syntax.Documentation, "")}message {name} {{\n  oneof {group} {{\n{fields}  }}\n}}\n";
        return (members, definition, used);
    }

    /// <summary>Returns the number of each field: its position, or the one that <c>@number</c> gives to all of them.</summary>
    private int[] GrpcNumbers((SyntaxToken Name, IReadOnlyList<AttributeSyntax>? Attributes)[] fields, string owner)
    {
        var numbers = new int[fields.Length];
        var used = new HashSet<int>();
        var pinned = fields.Count(static field => field.Attributes?.Any(static attribute => attribute.Name.Text == "number") == true);
        foreach (var (index, (name, attributes)) in fields.Index())
        {
            var attribute = attributes?.FirstOrDefault(static attribute => attribute.Name.Text == "number");
            numbers[index] = attribute is null ? index + 1 : FieldNumber(attribute) ?? index + 1;
            if (attribute is null && pinned > 0)
            {
                Report("VEL3052", name.Span, $"Only some fields of {owner} have @number.", "Give a number to all of them, so that a new field cannot take the number of another one.");
                break;
            }

            if (!used.Add(numbers[index]))
            {
                Report("VEL3052", name.Span, $"Two fields of {owner} have the number {numbers[index].ToString(CultureInfo.InvariantCulture)}.", "Give each field a different number.");
            }
        }

        return numbers;
    }

    /// <summary>Returns the number of <c>@number(n)</c>, or nothing if Protobuf does not allow it.</summary>
    private static int? FieldNumber(AttributeSyntax attribute) =>
        attribute.Arguments is [LiteralExpressionSyntax value] &&
        int.TryParse(value.LiteralToken.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
        number is > 0 and <= MaximumFieldNumber and not (>= 19_000 and <= 19_999) ? number : null;

    private void CheckProtoName(string name, TextSpan span)
    {
        if (!ProtoNamePattern().IsMatch(name))
        {
            Report("VEL3052", span, $"'{name}' is not a valid name in Protobuf.", "Start with an ASCII letter, and use only ASCII letters, digits, and '_'.");
        }
    }

    private bool CheckProtoDuplicate(HashSet<string> names, string name, TextSpan span)
    {
        var isNew = names.Add(name);
        if (!isNew)
        {
            Report("VEL3052", span, $"Two names become '{name}' in Protobuf.", "Rename one of them.");
        }

        return isNew;
    }

    private static string ProtoComment(DocumentationCommentSyntax? documentation, string indentation) =>
        documentation?.Text is { Length: > 0 } text
            ? string.Concat(text.ReplaceLineEndings("\n").Split('\n').Select(line => $"{indentation}// {line.Trim()}".TrimEnd() + "\n"))
            : "";

    private static string ProtoDeprecation(IReadOnlyList<AttributeSyntax>? attributes) =>
        attributes?.Any(static attribute => attribute.Name.Text == "deprecated") == true ? " [deprecated = true]" : "";

    /// <summary>Explains the text that a client must write, which the type <c>string</c> does not say.</summary>
    private static string ProtoFormat(VelaType type, IReadOnlyList<AttributeSyntax>? attributes)
    {
        var names = new[] { type }.Concat(type.TypeArguments).Select(static item => item.Name switch
        {
            "Uuid" => "UUID",
            "Date" => "Date, such as 2026-01-31",
            "Decimal" => "Decimal, such as 12.50",
            _ => null
        });
        var rules = (attributes ?? []).Select(static attribute => attribute.Name.Text switch
        {
            "required" => "Not blank",
            "max_length" => $"At most {MaxLength(attribute)?.ToString(CultureInfo.InvariantCulture)} characters",
            _ => null
        });
        var notes = names.Concat(rules).Where(static note => note is not null).Distinct(StringComparer.Ordinal).ToArray();
        return notes.Length == 0 ? "" : $" // {string.Join(". ", notes)}.";
    }

    /// <summary>Changes <c>InProgress</c> to <c>in_progress</c>.</summary>
    private static string ProtoSnakeCase(string name)
    {
        var text = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var isStart = index > 0 && char.IsUpper(name[index]) && name[index - 1] != '_' &&
                (!char.IsUpper(name[index - 1]) || (index + 1 < name.Length && char.IsLower(name[index + 1])));
            text.Append(isStart ? "_" : "").Append(char.ToLowerInvariant(name[index]));
        }

        return text.ToString();
    }

    /// <summary>
    /// Changes <c>in_progress</c> to <c>inProgress</c>, the name in the JSON format. Protobuf compilers reject two names that
    /// become the same one.
    /// </summary>
    private static string ProtoJsonName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var (index, character) in name.Index())
        {
            if (character != '_')
            {
                text.Append(index > 0 && name[index - 1] == '_' ? char.ToUpperInvariant(character) : character);
            }
        }

        return text.ToString();
    }

    private void EmitGrpcTypes()
    {
        if (_grpcEndpoints.Count == 0)
        {
            return;
        }

        foreach (var (service, span) in _grpcServices)
        {
            if (_grpcNames.Contains(service))
            {
                Report("VEL3052", span, $"The service '{service}' has the same name as a message.", "Rename one of them, because a .proto file cannot contain both.");
            }
        }

        _writer.WriteLine($"internal static class {GrpcHolder}");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var member in (IEnumerable<string>)[.. _grpcTypes, .. _grpcDefinitions, .. _grpcCodecs, .. _grpcEndpoints])
        {
            _writer.WriteLine(member);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)*/[A-Za-z][A-Za-z0-9_]*\z")]
    private static partial Regex GrpcMethodPattern();

    [GeneratedRegex(@"\A(?!(double|float|bool|string|bytes|[us]?int(32|64)|s?fixed(32|64))\z)[A-Za-z][A-Za-z0-9_]*\z")]
    private static partial Regex ProtoNamePattern();

    /// <param name="Name">The name in a <c>.proto</c> file.</param>
    /// <param name="Structure">The structure that reads and writes a message, or empty text.</param>
    /// <param name="Definition">The field with its definition, or empty text for a scalar.</param>
    /// <param name="Codec">The structure that reads and writes a field of this type.</param>
    /// <param name="IsMessage">Whether a field of this type can be told apart from one with its default value.</param>
    private sealed record GrpcType(string Name, string Structure, string Definition, string Codec, bool IsMessage)
    {
        public static readonly GrpcType Invalid = new("bytes", "", "", $"{ProtoNamespace}ProtoBytes", false);
    }
}
