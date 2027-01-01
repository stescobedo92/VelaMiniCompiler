using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Binds the arguments of a call to its parameters, for functions, methods, constructors, variants and values.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>
    /// The type parameters of a declaration and what they stand for in a call, while the default value of one of its
    /// parameters is emitted. The declaration writes the default value, but its types depend on the call.
    /// </summary>
    private (IReadOnlyCollection<string> Names, Dictionary<string, VelaType> Arguments)? _defaultValueTypes;

    /// <summary>Whether the expression is a default value, where <c>self</c> has no meaning.</summary>
    private bool _isEmittingDefaultValue;

    private ExpressionResult EmitCall(CallExpressionSyntax call, Scope scope)
    {
        if (call.Callee is MemberAccessExpressionSyntax member)
        {
            return EmitMemberMethodCall(call, member, scope);
        }

        if (call.Callee is not NameExpressionSyntax { Identifier: var name })
        {
            return EmitValueCall(call, EmitExpression(call.Callee, scope), scope);
        }

        // A local name hides every other declaration, as it does when it is read.
        if (scope.TryLookup(name.Text, out var local) && local.Type.Name == "Fn")
        {
            return EmitValueCall(call, EmitExpression(call.Callee, scope), scope);
        }

        if (name.Text == "print")
        {
            return EmitPrint(call, scope);
        }

        if (TryGetNumericType(name.Text, out var numericType))
        {
            return EmitNumericConversion(call, EmitUnboundArguments(call, scope), ResolveTypeArguments(call), numericType);
        }

        if (name.Text is "unbox" or "try_unbox")
        {
            return EmitUnbox(call, EmitUnboundArguments(call, scope), ResolveTypeArguments(call), name.Text == "try_unbox");
        }

        if (name.Text is "some" or "none" or "ok" or "err")
        {
            return EmitAlgebraicConstruction(call, name.Text, scope);
        }

        if (VelaType.StorageArity(name.Text) is >= 0 and var arity
            && _modules.ShadowingTypeKey(name) is null && !_functions.ContainsKey(_modules.FunctionKey(name)))
        {
            return EmitStorageConstruction(call, name, arity, EmitUnboundArguments(call, scope), ResolveTypeArguments(call));
        }

        if (IsCollectionConstructor(name.Text))
        {
            return EmitCollectionConstruction(call, name.Text, EmitUnboundArguments(call, scope), ResolveTypeArguments(call));
        }

        var functionKey = _modules.FunctionKey(name);
        if (_functions.TryGetValue(functionKey, out var function))
        {
            _modules.CheckFunction(name, functionKey);
            ReferenceTopLevel(name, functionKey);
            return EmitFunctionCall(call, function, scope);
        }

        if (EmitConstruction(call, name, _modules.TypeKey(name), scope) is { } constructed)
        {
            return constructed;
        }

        var arguments = EmitUnboundArguments(call, scope);
        if (local is not null)
        {
            if (!local.Type.IsUnknown)
            {
                Report("VEL3005", name.Span, $"'{name.Text}' is a value of type '{local.Type}', which cannot be called.", CallableHint(local.Type));
            }

            return new ExpressionResult(VelaType.Unknown, "default");
        }

        Report("VEL3005", name.Span, $"Unknown function or record '{name.Text}'.", "Declare it before calling it or correct the spelling.");
        return new ExpressionResult(VelaType.Unknown, $"{EscapeIdentifier(name.Text)}({string.Join(", ", arguments.Select(static argument => argument.Code))})");
    }

    private ExpressionResult EmitPrint(CallExpressionSyntax call, Scope scope)
    {
        var arguments = EmitUnboundArguments(call, scope);
        if (arguments.Length != 1)
        {
            Report("VEL3006", call.Span, "Function 'print' expects exactly one argument.");
        }

        if (arguments.Length > 0)
        {
            RequireValue(arguments[0], call.Arguments[0].Expression);
        }

        return new ExpressionResult(VelaType.Unit, arguments is [{ Line: { } line }, ..]
            ? $"VelaConsole.WriteLine({line})"
            : $"global::System.Console.WriteLine({(arguments.Length == 0 ? "string.Empty" : arguments[0].Code)})");
    }

    /// <summary>Emits a call to a function that is a value: a variable, a field, an element, or the result of another call.</summary>
    private ExpressionResult EmitValueCall(CallExpressionSyntax call, ExpressionResult callee, Scope scope)
    {
        if (callee.Type.Name != "Fn")
        {
            _ = EmitUnboundArguments(call, scope);
            if (!callee.Type.IsUnknown)
            {
                Report("VEL3005", call.Callee.Span, $"A value of type '{callee.Type}' cannot be called.", CallableHint(callee.Type));
            }

            return new ExpressionResult(VelaType.Unknown, "default");
        }

        RecordValueCall(callee.Type);
        if (call.TypeArguments.Count != 0)
        {
            Report("VEL3006", call.Span, "Function values do not accept explicit type arguments.");
        }

        var parameterCount = callee.Type.TypeArguments.Count - 1;
        if (call.Arguments.Count != parameterCount)
        {
            Report("VEL3006", call.Span, $"Function value '{DescribeSource(call.Callee)}' expects {parameterCount} argument(s), but received {call.Arguments.Count}.");
        }

        var codes = new string[call.Arguments.Count];
        for (var index = 0; index < codes.Length; index++)
        {
            var argument = call.Arguments[index];
            if (argument.IsNamed)
            {
                Report("VEL3023", argument.Name!.Span, "The type of a function value does not name its parameters.", "Pass these arguments by position.");
            }

            var expected = index < parameterCount ? callee.Type.TypeArguments[index] : null;
            var value = EmitExpression(argument.Expression, scope, expected);
            codes[index] = expected is null ? value.Code : ConvertCode(expected, value, argument.Expression);
        }

        var code = $"{callee.Callee ?? callee.Code}({string.Join(", ", codes)})";
        return new ExpressionResult(callee.Type.TypeArguments[^1], code)
        {
            // The two versions of a sum repeat the call, but C# does not let them declare the same variables.
            SmallWhen = code.Contains(" is var ", StringComparison.Ordinal) || code.Contains("out ", StringComparison.Ordinal) ? null : callee.SmallWhen
        };
    }

    private static string CallableHint(VelaType type) => type.IsOptional && type.TypeArguments[0].Name == "Fn"
        ? "Check 'has_value' and call the function in 'value'."
        : "Call a function, a method, a type, or a value with a function type.";

    private ExpressionResult EmitFunctionCall(CallExpressionSyntax call, FunctionSymbol function, Scope scope)
    {
        if (Intermediate.IsRecording)
        {
            Intermediate.Instruction(call).CallTarget = function.Syntax;
        }

        var syntax = function.Syntax;
        var description = $"function '{syntax.Identifier.Text}'";
        ReportAttributeUse(syntax.Attributes ?? [], call.Callee.Span, description);
        var typeArguments = BindTypeArguments(call, syntax.GenericParameters, description);
        var values = CanExpand(call, syntax) ? new ExpressionResult[syntax.Parameters.Count] : null;
        var structs = SpecializedParameters(syntax) is { Length: > 0 } specialized ? new StructArguments(specialized) : null;
        var arguments = EmitArguments(call, new CallTarget(description, syntax.Parameters, function.GenericNames, syntax.GenericParameters), typeArguments, scope, values, structs);
        var expansion = ExpansionOf(call, syntax, _modules.FunctionKey(syntax.Identifier));
        if (values is not null && Expand(syntax, values, scope) is { } expanded)
        {
            return expanded;
        }

        var key = _modules.FunctionKey(syntax.Identifier);
        var target = ReferenceEquals(syntax, _unrolled) ? SelfCallPlaceholder : EscapeIdentifier(key);
        var types = structs is not { Types.Count: > 0 }
            ? FormatTypeArguments(syntax.GenericParameters, typeArguments)
            : $"{SpecializedSuffix}<{string.Join(", ", syntax.GenericParameters.Select(parameter => CSharpType(typeArguments[parameter.Identifier.Text])).Concat(structs.Types))}>";
        return new ExpressionResult(
            CallResultType(syntax.ReturnType, syntax.AsyncKeyword, syntax.Identifier, function.GenericNames, typeArguments),
            $"{FunctionQualifier(key, scope)}{target}{expansion}{types}({arguments})")
        {
            TailArguments = ReferenceEquals(syntax, _tailFunction) && call.Arguments.Count == syntax.Parameters.Count
                && call.Arguments.All(static argument => !argument.IsNamed) ? arguments : null
        };
    }

    /// <summary>Emits a call to a method of a record, class, or struct.</summary>
    private ExpressionResult EmitInstanceCall(
        CallExpressionSyntax call, ExpressionResult receiver, string[] ownerNames, FunctionDeclarationSyntax? method, SyntaxToken member, Scope scope)
    {
        ReferenceMember(member, receiver.Type.Name);
        if (method is null)
        {
            _ = EmitUnboundArguments(call, scope);
            Report("VEL3009", member.Span, $"Type '{receiver.Type}' does not contain method '{member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        _modules.CheckMember(member, method.Visibility, receiver.Type, CurrentOwner);
        ReportAttributeUse(method.Attributes ?? [], member.Span, $"method '{receiver.Type.DisplayName}.{member.Text}'");
        var expansion = ExpansionOf(call, method, MethodBody(receiver.Type.Name, member.Text), FindDeclaredType(receiver.Type.Name));
        return EmitMethodCall(call, receiver, receiver.Type, ownerNames, method.Identifier, expansion, method.GenericParameters, method.Parameters, method.ReturnType, method.AsyncKeyword, scope);
    }

    private ExpressionResult EmitInterfaceMethodCall(
        CallExpressionSyntax call, ExpressionResult receiver, ObjectSymbol interfaceSymbol, VelaType interfaceType, SyntaxToken member, Scope scope)
    {
        var method = interfaceSymbol.Syntax.Members.OfType<InterfaceMethodSyntax>().FirstOrDefault(candidate => candidate.Identifier.Text == member.Text);
        ReferenceMember(member, interfaceSymbol.Key);
        if (method is null)
        {
            _ = EmitUnboundArguments(call, scope);
            Report("VEL3009", member.Span, $"Interface '{interfaceType}' does not declare method '{member.Text}'.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        ReportAttributeUse(method.Attributes ?? [], member.Span, $"method '{interfaceSymbol.DisplayName}.{member.Text}'");
        RecordCall(MethodBody(interfaceSymbol.Key, member.Text));
        return EmitMethodCall(call, receiver, interfaceType, interfaceSymbol.GenericNames, method.Identifier, string.Empty, method.GenericParameters, method.Parameters, method.ReturnType, method.AsyncKeyword, scope);
    }

    /// <param name="expansion">The end of the name in C#, which <see cref="ExpansionOf"/> returns.</param>
    private ExpressionResult EmitMethodCall(
        CallExpressionSyntax call, ExpressionResult receiver, VelaType owner, string[] ownerNames, SyntaxToken method, string expansion,
        IReadOnlyList<GenericParameterSyntax> genericParameters, IReadOnlyList<ParameterSyntax> parameters, TypeSyntax? returnType,
        SyntaxToken? asyncKeyword, Scope scope)
    {
        var description = $"method '{method.Text}'";
        var typeArguments = BindTypeArguments(call, genericParameters, description);
        var names = genericParameters.Count == 0 ? ownerNames : [.. genericParameters.Select(static parameter => parameter.Identifier.Text), .. ownerNames];
        for (var index = 0; index < Math.Min(ownerNames.Length, owner.TypeArguments.Count); index++)
        {
            _ = typeArguments.TryAdd(ownerNames[index], owner.TypeArguments[index]);
        }

        var arguments = EmitArguments(call, new CallTarget(description, parameters, names, genericParameters), typeArguments, scope);
        return new ExpressionResult(
            CallResultType(returnType, asyncKeyword, method, names, typeArguments),
            $"{receiver.Code}.{EscapeIdentifier(method.Text)}{expansion}{FormatTypeArguments(genericParameters, typeArguments)}({arguments})");
    }

    private ExpressionResult EmitRecordConstruction(CallExpressionSyntax call, RecordSymbol record, Scope scope)
    {
        var description = $"record '{record.Syntax.Identifier.Text}'";
        ReportAttributeUse(record.Syntax.Attributes ?? [], call.Callee.Span, description);
        return EmitTypeConstruction(call, record, record.Syntax.GenericParameters, record.GenericNames, record.Parameters, description, scope);
    }

    private ExpressionResult EmitObjectConstruction(CallExpressionSyntax call, ObjectSymbol symbol, Scope scope)
    {
        var description = $"{symbol.Syntax.Kind.ToString().ToLowerInvariant()} '{symbol.Syntax.Identifier.Text}'";
        ReportAttributeUse(symbol.Syntax.Attributes ?? [], call.Callee.Span, description);
        return EmitTypeConstruction(call, symbol, symbol.Syntax.GenericParameters, symbol.GenericNames, symbol.Parameters, description, scope);
    }

    private ExpressionResult EmitTypeConstruction(
        CallExpressionSyntax call, TypeSymbol type, IReadOnlyList<GenericParameterSyntax> genericParameters, string[] genericNames,
        IReadOnlyList<ParameterSyntax> parameters, string description, Scope scope)
    {
        var typeArguments = BindTypeArguments(call, genericParameters, description);
        var hasFields = type is not ObjectSymbol { Syntax.Kind: ObjectDeclarationKind.Class };
        var arguments = EmitArguments(call, new CallTarget(description, parameters, genericNames, genericParameters, hasFields), typeArguments, scope);
        RecordCall(ConstructorBody(type.Key));
        return new ExpressionResult(
            type.ToType(genericNames.Length == 0 ? [] : [.. genericNames.Select(name => typeArguments[name])]),
            $"new {EscapeIdentifier(type.Key)}{FormatTypeArguments(genericParameters, typeArguments)}({arguments})");
    }

    private VelaType[] ResolveTypeArguments(CallExpressionSyntax call) =>
        call.TypeArguments.Count == 0 ? [] : [.. call.TypeArguments.Select(type => ResolveWrittenType(type, type.Span))];

    /// <summary>Reads the type arguments that the call writes. The arguments determine the others.</summary>
    private Dictionary<string, VelaType> BindTypeArguments(CallExpressionSyntax call, IReadOnlyList<GenericParameterSyntax> parameters, string description)
    {
        var bound = new Dictionary<string, VelaType>(StringComparer.Ordinal);
        if (call.TypeArguments.Count == 0)
        {
            return bound;
        }

        var types = ResolveTypeArguments(call);
        if (types.Length != parameters.Count)
        {
            Report("VEL3006", call.Span, $"{char.ToUpperInvariant(description[0])}{description[1..]} expects {parameters.Count} type argument(s), but received {types.Length}.");
        }

        for (var index = 0; index < Math.Min(types.Length, parameters.Count); index++)
        {
            bound[parameters[index].Identifier.Text] = types[index];
        }

        return bound;
    }

    private static string FormatTypeArguments(IReadOnlyList<GenericParameterSyntax> parameters, Dictionary<string, VelaType> typeArguments) =>
        parameters.Count == 0 ? string.Empty : $"<{string.Join(", ", parameters.Select(parameter => CSharpType(typeArguments[parameter.Identifier.Text])))}>";

    private VelaType CallResultType(
        TypeSyntax? returnType, SyntaxToken? asyncKeyword, SyntaxToken identifier, IReadOnlyCollection<string> genericNames, Dictionary<string, VelaType> typeArguments)
    {
        var type = ResolveType(returnType, genericNames, identifier.Span, VelaType.Unit, allowVoid: true).Substitute(typeArguments);
        return asyncKeyword is null ? type : new VelaType("Future", [type]);
    }

    /// <summary>Emits arguments that no declaration describes.</summary>
    private ExpressionResult[] EmitUnboundArguments(CallExpressionSyntax call, Scope scope) =>
        [.. call.Arguments.Select(argument => EmitExpression(argument.Expression, scope))];

    /// <summary>
    /// Emits the arguments of a call in the order of the source, and then the default values of the parameters that the call
    /// leaves out. <paramref name="typeArguments"/> starts with the known type arguments and ends with all of them.
    /// </summary>
    /// <param name="values">Receives the value of each parameter, when the caller wants more than their code.</param>
    /// <param name="structs">Receives the types of the structs that replace functions, when the target accepts them.</param>
    private string EmitArguments(
        CallExpressionSyntax call, CallTarget target, Dictionary<string, VelaType> typeArguments, Scope scope, ExpressionResult[]? values = null, StructArguments? structs = null)
    {
        var parameters = target.Parameters;
        var types = new VelaType[parameters.Count];
        for (var index = 0; index < types.Length; index++)
        {
            types[index] = ResolveType(parameters[index].Type, target.GenericNames, parameters[index].Type.Span);
        }

        var bound = new BoundArgument?[types.Length];
        var order = new List<int>(types.Length);
        var nextPositional = 0;
        foreach (var argument in call.Arguments)
        {
            var index = FindParameter(argument, target, ref nextPositional);
            var expected = index >= 0 && IsDetermined(types[index], target.GenericNames, typeArguments) ? types[index].Substitute(typeArguments) : null;
            var value = EmitExpression(argument.Expression, scope, expected);
            if (index < 0)
            {
                continue;
            }

            if (bound[index] is not null)
            {
                Report("VEL3023", argument.Span, $"Parameter '{parameters[index].Identifier.Text}' is supplied more than once to {target.Description}.", "Pass each parameter once, either positionally or by name.");
                continue;
            }

            bound[index] = new BoundArgument(value, argument.Expression);
            order.Add(index);
        }

        var isComplete = true;
        var infers = typeArguments.Count < target.GenericNames.Count;
        for (var index = 0; infers && index < types.Length; index++)
        {
            if (bound[index] is { } argument)
            {
                InferTypeArguments(types[index], argument.Value.Type, target.GenericNames, typeArguments);
            }
        }

        EarlierParameters? earlier = null;
        var counted = _longCode;
        for (var index = 0; index < types.Length; index++)
        {
            if (bound[index] is not null)
            {
                continue;
            }

            var type = types[index].Substitute(typeArguments);
            if (parameters[index].DefaultValue is { } defaultValue)
            {
                if (earlier is null || earlier.TypeArguments != typeArguments.Count)
                {
                    // The last default value determined a type argument, which the types of the parameters before it can use.
                    earlier?.KeepRead(bound);
                    earlier = new EarlierParameters(scope, typeArguments.Count);
                }

                bound[index] = new BoundArgument(EmitDefaultValue(defaultValue, target, types, bound, index, typeArguments, earlier), defaultValue) { IsDefault = true };
                InferTypeArguments(types[index], bound[index]!.Value.Type, target.GenericNames, typeArguments);
            }
            else
            {
                Report("VEL3023", call.Span, $"Required parameter '{parameters[index].Identifier.Text}' is missing for {target.Description}.", $"Supply '{parameters[index].Identifier.Text}' with a value of type {type}.");
                bound[index] = new BoundArgument(new ExpressionResult(VelaType.Unknown, "default"), call);
                isComplete = false;
            }

            order.Add(index);
        }

        earlier?.KeepRead(bound);
        counted = _longCode - counted;
        CompleteTypeArguments(call, target, typeArguments, reportsMissing: isComplete && call.TypeArguments.Count == 0);
        var codes = new string[types.Length];
        var defaults = 0L;
        for (var index = 0; index < codes.Length; index++)
        {
            var type = types[index].Substitute(typeArguments);
            var argument = bound[index]!;
            var start = _diagnostics.Items.Count;
            if (values is null)
            {
                codes[index] = ConvertCode(type, argument.Value, argument.Source);
            }
            else
            {
                EnsureAssignable(type, argument.Value.Type, argument.Source.Span);
                values[index] = Coerce(type, argument.Value, argument.Source);
                codes[index] = values[index].Code;
            }

            if (argument.Kept is not null)
            {
                codes[index] = $"VelaCalls.Keep<{CSharpType(type)}>({codes[index]}, out var {argument.Kept})";
            }

            if (argument.IsDefault)
            {
                KeepDefaultDiagnostics((ExpressionSyntax)argument.Source, start);
                defaults += LengthOf(codes[index]);
            }
        }

        // The code of a default value is not in the source of the call. The calls inside it already counted a part.
        if (defaults != 0 && (!AcceptsDefaults(defaults, call.Span) || (defaults > VelaType.LongName && !AcceptsLongCode(Math.Max(defaults - counted, 0), call.Span))))
        {
            return string.Empty;
        }

        if (structs is not null)
        {
            UseStructs(structs, types, typeArguments, bound!, codes);
        }

        // C# evaluates named arguments in the order of the source too.
        return order.Index().All(static item => item.Index == item.Item)
            ? string.Join(", ", codes)
            : string.Join(", ", order.Select(index =>
                $"{(target.HasFields ? EscapeIdentifier(parameters[index].Identifier.Text) : ParameterName(parameters[index]))}: {codes[index]}"));
    }

    /// <summary>Returns the position of the parameter that receives <paramref name="argument"/>, or -1 after reporting it.</summary>
    private int FindParameter(CallArgumentSyntax argument, CallTarget target, ref int nextPositional)
    {
        if (argument.Name is null)
        {
            if (nextPositional < target.Parameters.Count)
            {
                return nextPositional++;
            }

            Report("VEL3023", argument.Span, $"{target.Description} received too many positional arguments.", $"Pass at most {target.Parameters.Count} argument(s).");
            return -1;
        }

        for (var index = 0; index < target.Parameters.Count; index++)
        {
            if (target.Parameters[index].Identifier.Text == argument.Name.Text)
            {
                _semantic?.AddReferenceToDeclaration(argument.Name.Span, target.Parameters[index].Identifier.Span);
                return index;
            }
        }

        Report("VEL3023", argument.Name.Span, $"{target.Description} has no parameter named '{argument.Name.Text}'.", "Use one of the declared parameter names.");
        return -1;
    }

    /// <summary>Returns whether <paramref name="type"/> uses only type parameters with a known type argument.</summary>
    private static bool IsDetermined(VelaType type, IReadOnlyCollection<string> genericNames, Dictionary<string, VelaType> typeArguments) =>
        typeArguments.Count >= genericNames.Count
        || (type.TypeArguments.Count == 0
            ? typeArguments.ContainsKey(type.Name) || !genericNames.Contains(type.Name)
            : type.TypeArguments.All(argument => IsDetermined(argument, genericNames, typeArguments)));

    private void InferTypeArguments(VelaType expected, VelaType actual, IReadOnlyCollection<string> genericNames, Dictionary<string, VelaType> typeArguments)
    {
        if (expected.TypeArguments.Count == 0)
        {
            // 'nil', '[]' and a call without a result do not say which type they have.
            if (genericNames.Contains(expected.Name) && !actual.IsUnknown && !IsUntyped(actual) && !actual.IsSameAs(VelaType.Unit))
            {
                typeArguments.TryAdd(expected.Name, actual);
            }

            return;
        }

        if (expected.Name != actual.Name && IsInterfaceType(expected))
        {
            // The argument is an object that implements the interface of the parameter.
            actual = ImplementedInterfaces(actual).FirstOrDefault(implemented => implemented.Name == expected.Name) ?? actual;
        }

        if (expected.Name != actual.Name || expected.TypeArguments.Count != actual.TypeArguments.Count)
        {
            return;
        }

        for (var index = 0; index < expected.TypeArguments.Count; index++)
        {
            InferTypeArguments(expected.TypeArguments[index], actual.TypeArguments[index], genericNames, typeArguments);
        }
    }

    private void CompleteTypeArguments(CallExpressionSyntax call, CallTarget target, Dictionary<string, VelaType> typeArguments, bool reportsMissing)
    {
        foreach (var parameter in target.GenericParameters)
        {
            if (typeArguments.TryAdd(parameter.Identifier.Text, VelaType.Unknown) && reportsMissing)
            {
                Report("VEL3006", call.Span, $"Cannot infer generic type parameter '{parameter.Identifier.Text}' for {target.Description}.", "Supply an explicit type argument.");
            }
        }

        ValidateConstraintArguments(target.GenericParameters, target.GenericNames, typeArguments, call.Span);
    }

    /// <summary>
    /// Emits the default value of the parameter at <paramref name="index"/>. It can read the parameters before it: a value that
    /// is not a constant is kept in a C# variable, so the call evaluates it only once.
    /// </summary>
    private ExpressionResult EmitDefaultValue(
        ExpressionSyntax defaultValue, CallTarget target, VelaType[] types, BoundArgument?[] bound, int index, Dictionary<string, VelaType> typeArguments, EarlierParameters earlier)
    {
        if (_sizeError is not null)
        {
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var expected = IsDetermined(types[index], target.GenericNames, typeArguments) ? types[index].Substitute(typeArguments) : null;
        if (defaultValue is LiteralExpressionSyntax)
        {
            return EmitExpression(defaultValue, earlier.Scope, expected);
        }

        for (var previous = earlier.Symbols.Count; previous < index; previous++)
        {
            var type = types[previous].Substitute(typeArguments);
            var value = bound[previous]!.Value;
            var symbol = value.IsConstant && value.Code.Length <= MaximumRepeatedConstant && value.Type.IsSameAs(type)
                ? new VariableSymbol(type, false, value.Code, value.IntConstant, IsConstant: true) { Range = HasRange(type) ? RangeOf(value) : null, TextLength = value.TextLength, Known = value.Known }
                : new VariableSymbol(type, false, bound[previous]!.Kept ?? "__velaCallArg" + (_callArgumentIdentifier++).ToString(CultureInfo.InvariantCulture));
            earlier.Symbols.Add(symbol);
            _ = earlier.Scope.TryAdd(target.Parameters[previous].Identifier.Text, symbol);
        }

        return EmitDefaultValue(defaultValue, new Scope(earlier.Scope), expected, target.GenericNames.Count == 0 ? null : (target.GenericNames, typeArguments));
    }

    private ExpressionResult EmitDefaultValue(
        ExpressionSyntax defaultValue, Scope defaults, VelaType? expected, (IReadOnlyCollection<string> Names, Dictionary<string, VelaType> Arguments)? types = null, bool isDeclaration = false)
    {
        if (!isDeclaration && HasReportedError(defaultValue))
        {
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var start = _diagnostics.Items.Count;
        var outer = (_isEmittingDefaultValue, _defaultValueTypes);
        (_isEmittingDefaultValue, _defaultValueTypes) = (true, types);
        try
        {
            return EmitNestedDefault(defaultValue, defaults, expected);
        }
        finally
        {
            (_isEmittingDefaultValue, _defaultValueTypes) = outer;
            KeepDefaultDiagnostics(defaultValue, start);
        }
    }

    /// <summary>Resolves a type that the emitted code writes, as opposed to one of the signature of a declaration.</summary>
    private VelaType ResolveWrittenType(TypeSyntax syntax, TextSpan span, bool allowVoid = false) => _defaultValueTypes is { } types
        ? ResolveType(syntax, types.Names, span, allowVoid: allowVoid).Substitute(types.Arguments)
        : ResolveType(syntax, CurrentGenericNames, span, allowVoid: allowVoid);

    /// <summary>Checks that <paramref name="value"/> converts to <paramref name="expected"/> and returns the converted code.</summary>
    private string ConvertCode(VelaType expected, ExpressionResult value, SyntaxNode source)
    {
        EnsureAssignable(expected, value.Type, source.Span);
        return CoerceCode(expected, value, source);
    }

    /// <summary>Reports an expression that has no value, or whose type cannot be determined where it is used.</summary>
    private bool RequireValue(ExpressionResult value, ExpressionSyntax source)
    {
        if (value.Type.IsSameAs(VelaType.Unit))
        {
            Report("VEL3020", source.Span, "This call returns Void, so it has no value.", "Write the call as a statement of its own.");
            return false;
        }

        if (IsUntyped(value.Type))
        {
            Report("VEL3006", source.Span, $"Cannot infer the type of '{DescribeSource(source)}' here.", "Declare a variable with a type, such as 'let names: List<Text> = [];' or 'let name: Text? = nil;', and use the variable.");
            return false;
        }

        return true;
    }

    /// <summary>Returns whether a value has this type only until something says which type it should have.</summary>
    private static bool IsUntyped(VelaType type) => type.IsSameAs(VelaType.Nil) || type.IsSameAs(VelaType.EmptyList);

    /// <summary>What a call needs to know about the declaration that it calls.</summary>
    /// <param name="Description">How messages name the declaration, such as <c>function 'send'</c>.</param>
    /// <param name="Parameters">The parameters, or the fields of a record or struct.</param>
    /// <param name="GenericNames">Every type parameter that the types of the parameters can use.</param>
    /// <param name="GenericParameters">The type parameters of the declaration itself, which the arguments can determine.</param>
    /// <param name="HasFields">Whether the parameters are fields, which keep their name in C#.</param>
    private sealed record CallTarget(
        string Description,
        IReadOnlyList<ParameterSyntax> Parameters,
        IReadOnlyCollection<string> GenericNames,
        IReadOnlyList<GenericParameterSyntax> GenericParameters,
        bool HasFields = false);

    private sealed class BoundArgument(ExpressionResult value, SyntaxNode source)
    {
        public ExpressionResult Value { get; } = value;

        public SyntaxNode Source { get; } = source;

        /// <summary>Whether the call leaves out the parameter.</summary>
        public bool IsDefault { get; init; }

        /// <summary>The C# variable that keeps the value for the default value of a later parameter, or null.</summary>
        public string? Kept { get; set; }
    }

    /// <summary>The parameters that the default values of the next ones can read in a call.</summary>
    private sealed class EarlierParameters(Scope caller, int typeArguments)
    {
        /// <summary>How many type arguments of the call were known when the symbols got their types.</summary>
        public int TypeArguments { get; } = typeArguments;

        public Scope Scope { get; } = caller.Detach();

        public List<VariableSymbol> Symbols { get; } = [];

        /// <summary>Keeps in a C# variable the value of each parameter that a default value read.</summary>
        public void KeepRead(BoundArgument?[] bound)
        {
            foreach (var (index, symbol) in Symbols.Index())
            {
                if (symbol is { IsRead: true, IsConstant: false })
                {
                    bound[index]!.Kept = symbol.CSharpCode;
                }
            }
        }
    }
}
