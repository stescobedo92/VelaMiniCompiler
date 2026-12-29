using System.Globalization;
using System.Text;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitDependencyInjectionCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, Scope scope)
    {
        var operation = member.Member;
        return operation.Text switch
        {
            "create_collection" => EmitDiCreateCollection(call, operation),
            "build_provider" or "build_provider_with_options" => EmitDiBuildProvider(call, operation, scope),
            "create_scope" => EmitDiSimple(call, operation, scope, VelaType.ServiceScope, [VelaType.ServiceProvider], values => $"{values[0]}.CreateScope({SourceLocationCode(call)})"),
            "scope_provider" => EmitDiSimple(call, operation, scope, VelaType.ServiceProvider, [VelaType.ServiceScope], values => $"{values[0]}.ServiceProvider"),
            "dispose" => EmitDiSimple(call, operation, scope, VelaType.Unit, [VelaType.ServiceProvider], values => $"{values[0]}.Dispose()"),
            "dispose_scope" => EmitDiSimple(call, operation, scope, VelaType.Unit, [VelaType.ServiceScope], values => $"{values[0]}.Dispose()"),
            "add_singleton" => EmitDiAutoRegistration(call, operation, scope, "AddSingleton", keyed: false),
            "add_scoped" => EmitDiAutoRegistration(call, operation, scope, "AddScoped", keyed: false),
            "add_transient" => EmitDiAutoRegistration(call, operation, scope, "AddTransient", keyed: false),
            "add_keyed_singleton" => EmitDiAutoRegistration(call, operation, scope, "AddKeyedSingleton", keyed: true),
            "add_keyed_scoped" => EmitDiAutoRegistration(call, operation, scope, "AddKeyedScoped", keyed: true),
            "add_keyed_transient" => EmitDiAutoRegistration(call, operation, scope, "AddKeyedTransient", keyed: true),
            "add_singleton_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddSingleton", keyed: false),
            "add_scoped_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddScoped", keyed: false),
            "add_transient_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddTransient", keyed: false),
            "add_keyed_singleton_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddKeyedSingleton", keyed: true),
            "add_keyed_scoped_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddKeyedScoped", keyed: true),
            "add_keyed_transient_factory" => EmitDiFactoryRegistration(call, operation, scope, "AddKeyedTransient", keyed: true),
            "try_add_singleton_factory" => EmitDiFactoryRegistration(call, operation, scope, "TryAddSingleton", keyed: false),
            "try_add_scoped_factory" => EmitDiFactoryRegistration(call, operation, scope, "TryAddScoped", keyed: false),
            "try_add_transient_factory" => EmitDiFactoryRegistration(call, operation, scope, "TryAddTransient", keyed: false),
            "add_singleton_instance" => EmitDiInstanceRegistration(call, operation, scope, keyed: false),
            "add_keyed_singleton_instance" => EmitDiInstanceRegistration(call, operation, scope, keyed: true),
            "get_required" => EmitDiResolution(call, operation, scope, keyed: false, many: false, optional: false),
            "try_get" => EmitDiResolution(call, operation, scope, keyed: false, many: false, optional: true),
            "get_all" => EmitDiResolution(call, operation, scope, keyed: false, many: true, optional: false),
            "get_required_keyed" => EmitDiResolution(call, operation, scope, keyed: true, many: false, optional: false),
            "try_get_keyed" => EmitDiResolution(call, operation, scope, keyed: true, many: false, optional: true),
            "get_all_keyed" => EmitDiResolution(call, operation, scope, keyed: true, many: true, optional: false),
            _ => ReportUnknownCoreOperation(operation, "vela.core.di"),
        };
    }

    private ExpressionResult EmitDiCreateCollection(CallExpressionSyntax call, SyntaxToken operation)
    {
        _ = DiTypes(call, operation, 0, 0);
        if (call.Arguments.Count != 0)
        {
            Report("VEL3006", call.Span, $"Core function 'di.{operation.Text}' expects 0 argument(s), but received {call.Arguments.Count}.");
        }

        return new ExpressionResult(VelaType.ServiceCollection, "new VelaServiceCollection()");
    }

    private ExpressionResult EmitDiBuildProvider(CallExpressionSyntax call, SyntaxToken operation, Scope scope)
    {
        _ = DiTypes(call, operation, 0, 0);
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        if (operation.Text == "build_provider")
        {
            return arguments.Length switch
            {
                1 => FinishDi(call, arguments, [VelaType.ServiceCollection], VelaType.ServiceProvider, $"{ArgumentCode(arguments, 0, VelaType.ServiceCollection)}.BuildServiceProvider(true, false, {SourceLocationCode(call)})"),
                2 => FinishDi(call, arguments, [VelaType.ServiceCollection, VelaType.Bool], VelaType.ServiceProvider, $"{ArgumentCode(arguments, 0, VelaType.ServiceCollection)}.BuildServiceProvider(true, {ArgumentCode(arguments, 1, VelaType.Bool)}, {SourceLocationCode(call)})"),
                _ => InvalidDiArity(call, operation, "1 or 2"),
            };
        }

        return arguments.Length == 3
            ? FinishDi(call, arguments, [VelaType.ServiceCollection, VelaType.Bool, VelaType.Bool], VelaType.ServiceProvider, $"{ArgumentCode(arguments, 0, VelaType.ServiceCollection)}.BuildServiceProvider({ArgumentCode(arguments, 1, VelaType.Bool)}, {ArgumentCode(arguments, 2, VelaType.Bool)}, {SourceLocationCode(call)})")
            : InvalidDiArity(call, operation, "3");
    }

    private ExpressionResult EmitDiSimple(
        CallExpressionSyntax call,
        SyntaxToken operation,
        Scope scope,
        VelaType returnType,
        VelaType[] parameterTypes,
        Func<string[], string> build)
    {
        _ = DiTypes(call, operation, 0, 0);
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        if (arguments.Length != parameterTypes.Length)
        {
            return InvalidDiArity(call, operation, parameterTypes.Length.ToString(CultureInfo.InvariantCulture));
        }

        var values = ValidateDiArguments(call, arguments, parameterTypes);
        return new ExpressionResult(returnType, build(values));
    }
    private ExpressionResult EmitDiFactoryRegistration(
        CallExpressionSyntax call,
        SyntaxToken operation,
        Scope scope,
        string runtimeMethod,
        bool keyed)
    {
        var types = DiTypes(call, operation, 1, 1);
        var serviceType = types[0];
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        var expectedCount = keyed ? 3 : 2;
        if (arguments.Length != expectedCount)
        {
            return InvalidDiArity(call, operation, expectedCount.ToString(CultureInfo.InvariantCulture));
        }

        EnsureAssignable(VelaType.ServiceCollection, arguments[0].Type, call.Arguments[0].Span);
        var factoryIndex = keyed ? 2 : 1;
        if (keyed)
        {
            EnsureAssignable(VelaType.Text, arguments[1].Type, call.Arguments[1].Span);
        }

        ValidateDiFactory(call, serviceType, arguments[factoryIndex]);
        var keyCode = keyed ? arguments[1].Code + ", " : string.Empty;
        return new ExpressionResult(
            VelaType.Unit,
            $"{arguments[0].Code}.{runtimeMethod}<{CSharpType(serviceType)}>({keyCode}{arguments[factoryIndex].Code})");
    }

    private ExpressionResult EmitDiInstanceRegistration(CallExpressionSyntax call, SyntaxToken operation, Scope scope, bool keyed)
    {
        var types = DiTypes(call, operation, 1, 1);
        var serviceType = types[0];
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        var expectedCount = keyed ? 3 : 2;
        if (arguments.Length != expectedCount)
        {
            return InvalidDiArity(call, operation, expectedCount.ToString(CultureInfo.InvariantCulture));
        }

        EnsureAssignable(VelaType.ServiceCollection, arguments[0].Type, call.Arguments[0].Span);
        var instanceIndex = keyed ? 2 : 1;
        if (keyed)
        {
            EnsureAssignable(VelaType.Text, arguments[1].Type, call.Arguments[1].Span);
        }

        EnsureAssignable(serviceType, arguments[instanceIndex].Type, call.Arguments[instanceIndex].Span);
        var method = keyed ? "AddKeyedSingleton" : "AddSingleton";
        var keyCode = keyed ? arguments[1].Code + ", " : string.Empty;
        var instanceCode = CoerceCode(serviceType, arguments[instanceIndex], call.Arguments[instanceIndex].Expression);
        return new ExpressionResult(VelaType.Unit, $"{arguments[0].Code}.{method}<{CSharpType(serviceType)}>({keyCode}{instanceCode})");
    }

    private ExpressionResult EmitDiResolution(
        CallExpressionSyntax call,
        SyntaxToken operation,
        Scope scope,
        bool keyed,
        bool many,
        bool optional)
    {
        var types = DiTypes(call, operation, 1, 1);
        var serviceType = types[0];
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        var expectedCount = keyed ? 2 : 1;
        if (arguments.Length != expectedCount)
        {
            return InvalidDiArity(call, operation, expectedCount.ToString(CultureInfo.InvariantCulture));
        }

        EnsureAssignable(VelaType.ServiceProvider, arguments[0].Type, call.Arguments[0].Span);
        if (keyed)
        {
            EnsureAssignable(VelaType.Text, arguments[1].Type, call.Arguments[1].Span);
        }

        var keyCode = keyed ? arguments[1].Code : string.Empty;
        var generic = $"<{CSharpType(serviceType)}>";
        return (keyed, many, optional) switch
        {
            (false, false, false) => new ExpressionResult(serviceType, $"{arguments[0].Code}.GetRequiredService{generic}({SourceLocationCode(call)})"),
            (false, false, true) => new ExpressionResult(new VelaType("Option", [serviceType]), $"{arguments[0].Code}.TryGetService{generic}({SourceLocationCode(call)})"),
            (false, true, _) => new ExpressionResult(new VelaType("List", [serviceType]), $"{arguments[0].Code}.GetServicesVector{generic}({SourceLocationCode(call)})"),
            (true, false, false) => new ExpressionResult(serviceType, $"{arguments[0].Code}.GetRequiredKeyedService{generic}({keyCode}, {SourceLocationCode(call)})"),
            (true, false, true) => new ExpressionResult(new VelaType("Option", [serviceType]), $"{arguments[0].Code}.TryGetKeyedService{generic}({keyCode}, {SourceLocationCode(call)})"),
            _ => new ExpressionResult(new VelaType("List", [serviceType]), $"{arguments[0].Code}.GetKeyedServicesVector{generic}({keyCode}, {SourceLocationCode(call)})"),
        };
    }

    private void ValidateDiFactory(CallExpressionSyntax call, VelaType serviceType, ExpressionResult factory)
    {
        if (factory.Type.IsUnknown)
        {
            return;
        }

        if (factory.Type.Name != "Fn" || factory.Type.TypeArguments.Count != 2)
        {
            Report("VEL3002", call.Span, $"A DI factory must have type Fn<ServiceProvider, {serviceType}>, but received '{factory.Type}'.");
            return;
        }

        EnsureAssignable(VelaType.ServiceProvider, factory.Type.TypeArguments[0], call.Span);
        EnsureAssignable(serviceType, factory.Type.TypeArguments[1], call.Span);
    }

    private VelaType[] DiTypes(CallExpressionSyntax call, SyntaxToken operation, int minimum, int maximum)
    {
        if (call.TypeArguments.Count < minimum || call.TypeArguments.Count > maximum)
        {
            var expected = minimum == maximum ? minimum.ToString(CultureInfo.InvariantCulture) : $"{minimum} or {maximum}";
            Report("VEL3006", call.Span, $"Core function 'di.{operation.Text}' expects {expected} type argument(s), but received {call.TypeArguments.Count}.", "Write the service type explicitly, for example di.get_required<MyService>(provider).");
        }

        var types = call.TypeArguments.Select(type => ResolveWrittenType(type, type.Span)).ToArray();
        return types.Length >= minimum ? types : [.. types, .. Enumerable.Repeat(VelaType.Unknown, minimum - types.Length)];
    }

    private string[] ValidateDiArguments(CallExpressionSyntax call, ExpressionResult[] arguments, VelaType[] parameterTypes)
    {
        var values = new string[parameterTypes.Length];
        for (var index = 0; index < parameterTypes.Length; index++)
        {
            var argument = arguments[index];
            EnsureAssignable(parameterTypes[index], argument.Type, call.Arguments[index].Span);
            values[index] = CoerceCode(parameterTypes[index], argument, call.Arguments[index].Expression);
        }

        return values;
    }

    private ExpressionResult FinishDi(
        CallExpressionSyntax call,
        ExpressionResult[] arguments,
        VelaType[] parameterTypes,
        VelaType returnType,
        string code)
    {
        _ = ValidateDiArguments(call, arguments, parameterTypes);
        return new ExpressionResult(returnType, code);
    }

    private static string ArgumentCode(ExpressionResult[] arguments, int index, VelaType expected)
    {
        _ = expected;
        return arguments[index].Code;
    }

    private ExpressionResult InvalidDiArity(CallExpressionSyntax call, SyntaxToken operation, string expected)
    {
        Report("VEL3006", call.Span, $"Core function 'di.{operation.Text}' expects {expected} argument(s), but received {call.Arguments.Count}.");
        return new ExpressionResult(VelaType.Unknown, "default!");
    }
    private ExpressionResult EmitDiAutoRegistration(
        CallExpressionSyntax call,
        SyntaxToken operation,
        Scope scope,
        string runtimeMethod,
        bool keyed)
    {
        var types = DiTypes(call, operation, 1, 2);
        var serviceType = types[0];
        var implementationType = types.Length > 1 ? types[1] : serviceType;
        var arguments = EmitCoreArguments(call, "vela.core.di", scope);
        var expectedCount = keyed ? 2 : 1;
        if (arguments.Length != expectedCount)
        {
            return InvalidDiArity(call, operation, expectedCount.ToString(CultureInfo.InvariantCulture));
        }

        EnsureAssignable(VelaType.ServiceCollection, arguments[0].Type, call.Arguments[0].Span);
        if (keyed)
        {
            EnsureAssignable(VelaType.Text, arguments[1].Type, call.Arguments[1].Span);
        }

        if (!_objects.TryGetValue(implementationType.Name, out var symbol))
        {
            Report("VEL3006", call.Span, $"Automatic DI registration requires a declared Vela class, but '{implementationType}' is not one.", "Register runtime or record services with a factory, or declare the implementation as a class.");
            return new ExpressionResult(VelaType.Unit, "default!");
        }

        if (symbol.Syntax.Kind != ObjectDeclarationKind.Class)
        {
            Report("VEL3006", call.Span, $"Automatic DI registration requires a class implementation, but '{implementationType}' is a {symbol.Syntax.Kind.ToString().ToLowerInvariant()}.", "Use a factory registration for interfaces, structs, and records.");
            return new ExpressionResult(VelaType.Unit, "default!");
        }

        EnsureAssignable(serviceType, implementationType, call.Span);
        var substitutions = CreateGenericSubstitutions(symbol.GenericNames, implementationType.TypeArguments.ToArray());
        foreach (var genericName in symbol.GenericNames)
        {
            if (!substitutions.ContainsKey(genericName))
            {
                Report("VEL3006", call.Span, $"Cannot infer generic type parameter '{genericName}' for DI implementation '{implementationType}'.", "Supply every implementation type argument explicitly.");
                substitutions[genericName] = VelaType.Unknown;
            }
        }

        ValidateConstraintArguments(symbol.Syntax.GenericParameters, symbol.GenericNames, substitutions, call.Span);
        var factory = BuildDiConstructorFactory(call, symbol, implementationType, substitutions, out var dependencies);
        if (factory.Length > VelaType.LongName && !AcceptsLongCode(factory.Length, call.Span))
        {
            return new ExpressionResult(VelaType.Unit, "default");
        }

        var keyCode = keyed ? arguments[1].Code + ", " : string.Empty;
        var dependencyCode = dependencies.Length == 0 ? string.Empty : ", " + string.Join(", ", dependencies);
        return new ExpressionResult(
            VelaType.Unit,
            $"{arguments[0].Code}.{runtimeMethod}<{CSharpType(serviceType)}, {CSharpType(implementationType)}>({keyCode}{factory}{dependencyCode})");
    }

    private string BuildDiConstructorFactory(
        CallExpressionSyntax call,
        ObjectSymbol symbol,
        VelaType implementationType,
        Dictionary<string, VelaType> substitutions,
        out string[] dependencies)
    {
        RecordCall("vela.core.di", ConstructorBody(symbol.Key), isInLoop: false);
        var parameters = symbol.Syntax.ConstructorParameters;
        var caller = _caller;
        var dependencyList = new List<string>();
        if (parameters.Count == 0)
        {
            dependencies = [];
            return $"__velaProvider => new {CSharpType(implementationType)}()";
        }

        var defaultScope = new Scope(null);
        var builder = new StringBuilder("__velaProvider => { ");
        var argumentNames = new string[parameters.Count];
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            var parameterType = FieldType(parameter.Type, symbol.GenericNames, substitutions);
            var localName = "__velaDiArg" + index.ToString(CultureInfo.InvariantCulture);
            argumentNames[index] = localName;
            string valueCode;
            if (parameterType.IsSameAs(VelaType.ServiceProvider))
            {
                valueCode = "__velaProvider";
            }
            else if (parameterType.Name == "List" && parameterType.TypeArguments.Count == 1)
            {
                var elementType = parameterType.TypeArguments[0];
                valueCode = $"__velaProvider.GetServicesVector<{CSharpType(elementType)}>()";
                dependencyList.Add($"VelaServiceDependency.Many(typeof({CSharpType(elementType)}))");
            }
            else if (parameterType.Name == "Option" && parameterType.TypeArguments.Count == 1)
            {
                var elementType = parameterType.TypeArguments[0];
                valueCode = $"__velaProvider.TryGetService<{CSharpType(elementType)}>()";
                dependencyList.Add($"VelaServiceDependency.Optional(typeof({CSharpType(elementType)}))");
            }
            else if (parameter.DefaultValue is not null)
            {
                // The provider runs the default value, in a later call.
                _caller = "vela.core.di";
                var defaultCode = ConvertCode(parameterType, EmitDefaultValue(parameter.DefaultValue, defaultScope, parameterType, (symbol.GenericNames, substitutions)), parameter.DefaultValue);
                _caller = caller;
                valueCode = $"__velaProvider.GetServiceOrElse<{CSharpType(parameterType)}>(() => {defaultCode})";
                dependencyList.Add($"VelaServiceDependency.Optional(typeof({CSharpType(parameterType)}))");
            }
            else
            {
                valueCode = $"__velaProvider.GetRequiredService<{CSharpType(parameterType)}>()";
                dependencyList.Add($"VelaServiceDependency.Required(typeof({CSharpType(parameterType)}))");
            }

            builder.Append(CSharpType(parameterType)).Append(' ').Append(localName).Append(" = ").Append(valueCode).Append("; ");
            AddVariable(defaultScope, parameter.Identifier.Text, new VariableSymbol(parameterType, false, localName), parameter.Identifier.Span, BindingKind.Synthetic);
        }

        builder.Append("return new ").Append(CSharpType(implementationType)).Append('(').Append(string.Join(", ", argumentNames)).Append("); }");
        dependencies = [.. dependencyList];
        _ = call;
        return builder.ToString();
    }
}
