using System.Globalization;
using Vela.Backend.Emission;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a function that calls its parameters as a generic function, and the functions that it receives as structs. .NET
/// compiles a copy for each struct, where it can expand the calls, and never expands the call of a delegate.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string SpecializedSuffix = "__velaDirect";
    private const int MaximumStructParameters = 3;
    private const int MaximumSpecializedNodes = 600;
    private const int MaximumInlinedNodes = 60;

    private readonly Dictionary<FunctionDeclarationSyntax, int[]> _specializedParameters = new(ReferenceEqualityComparer.Instance);

    // The structs and functions of the declaration that is being written, or null where none can be declared.
    private List<string>? _functionStructs;
    private readonly Dictionary<string, string> _productFunctions = new(StringComparer.Ordinal);
    private string _functionStructPrefix = string.Empty;
    private TextSpan _functionSpan;

    /// <summary>
    /// Returns the positions of the parameters whose functions a call can give as structs. The function calls them, or
    /// passes them to another one that does, more than once. Any other use would have to create a delegate.
    /// </summary>
    private int[] SpecializedParameters(FunctionDeclarationSyntax function)
    {
        if (_specializedParameters.TryGetValue(function, out var known))
        {
            return known;
        }

        // Functions that call each other find this empty list, and use delegates between them.
        _specializedParameters[function] = [];
        if (!_optimize || _options.Profile || _options.Coverage || _options.DebugHooks || _semantic is not null || _libraryMode
            || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || !function.Parameters.Any(static parameter => AcceptsStruct(parameter.Type)))
        {
            return [];
        }

        var allowed = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<NameExpressionSyntax>();
        var nodes = 0;
        foreach (var node in OperationTree.Walk(function.Body))
        {
            if (++nodes > MaximumSpecializedNodes)
            {
                return [];
            }

            switch (node)
            {
                case NameExpressionSyntax name:
                    names.Add(name);
                    break;
                case CallExpressionSyntax call:
                    _ = call.Callee is NameExpressionSyntax && allowed.Add(call.Callee);
                    foreach (var name in PassedStructs(call, function))
                    {
                        allowed.Add(name);
                        repeated.Add(name.Identifier.Text);
                    }

                    break;
                case ForStatementSyntax or WhileStatementSyntax:
                    repeated.UnionWith(OperationTree.Walk(node).OfType<CallExpressionSyntax>()
                        .Select(static call => call.Callee).OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text));
                    break;
            }
        }

        return _specializedParameters[function] =
        [
            .. function.Parameters.Index()
                .Where(item => AcceptsStruct(item.Item.Type) && repeated.Contains(item.Item.Identifier.Text)
                    && names.TrueForAll(name => name.Identifier.Text != item.Item.Identifier.Text || allowed.Contains(name)))
                .Select(static item => item.Index)
        ];
    }

    private static bool AcceptsStruct(TypeSyntax type) =>
        type is FunctionTypeSyntax { QuestionToken: null, ParameterTypes.Count: <= MaximumStructParameters };

    /// <summary>Returns the names that a call passes to a function, or to an operation of a list, that receives structs.</summary>
    private IEnumerable<NameExpressionSyntax> PassedStructs(CallExpressionSyntax call, FunctionDeclarationSyntax caller)
    {
        var called = CalledFunction(call);
        foreach (var (index, argument) in call.Arguments.Index())
        {
            if (argument is { IsNamed: false, Expression: NameExpressionSyntax name }
                && (called is null ? IsListOperation(call)
                    : ReferenceEquals(called, caller) ? index < caller.Parameters.Count && AcceptsStruct(caller.Parameters[index].Type)
                    : SpecializedParameters(called).Contains(index)))
            {
                yield return name;
            }
        }
    }

    private static bool IsListOperation(CallExpressionSyntax call) => call.Arguments.Count == 1
        && call.Callee is MemberAccessExpressionSyntax { Member.Text: "map" or "filter" or "any" or "all" or "sort_by" or "sort_with" };

    private void BeginFunctionStructs(string name, TextSpan span, bool isGeneric)
    {
        _functionStructs = _optimize && !_options.Profile && !_options.Coverage && !_options.DebugHooks && !isGeneric ? [] : null;
        _functionStructPrefix = $"__velaFunction_{name.TrimStart('@')}_";
        _productFunctions.Clear();
        _functionSpan = span;
    }

    private void WriteFunctionStructs()
    {
        foreach (var declaration in _functionStructs ?? [])
        {
            _writer.WriteLine();
            _writer.AppendGenerated(declaration);
        }

        _functionStructs = null;
    }

    /// <summary>Returns the function that multiplies by a number, or null where none can be declared.</summary>
    /// <remarks>
    /// A call without the limits takes less code than one that has them. .NET only includes a function in the ones that call it
    /// when its code is short.
    /// </remarks>
    /// <param name="numbers">The number and the limits of the other operand.</param>
    private string? ProductFunction(VelaType type, string numbers)
    {
        if (_functionStructs is null)
        {
            return null;
        }

        if (!_productFunctions.TryGetValue(numbers, out var name))
        {
            name = _functionStructPrefix + _functionStructs.Count.ToString(CultureInfo.InvariantCulture);
            _productFunctions.Add(numbers, name);
            var writer = new CodeWriter();
            writer.WriteLine("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            writer.WriteLine($"private static {CSharpType(type)} {name}({CSharpType(type)} value, string location) => VelaNumeric.MultiplyBy(value, {numbers}, location);");
            _functionStructs.Add(writer.ToString());
        }

        return name;
    }

    /// <summary>Returns how to create a struct that does the work of a lambda, or null when only a delegate can do it.</summary>
    /// <remarks>A struct has copies of the variables that the lambda reads, so none of them can change.</remarks>
    private Func<FunctionStruct>? StructOf(LambdaExpressionSyntax lambda, VelaType type, string parameters, string body, bool isSmall, Scope scope)
    {
        if (!CanBeStruct(type) || UsesName(body, "this"))
        {
            return null;
        }

        // Nothing changes the variables while the cores work.
        var isParallel = _parallelFunctions.Contains(lambda);
        var pair = WholePairOf(lambda, type, scope);
        var captured = new List<(string Type, string Name)>();
        foreach (var variable in scope.VisibleVariables())
        {
            if (variable.Items is { } items && UsesName(body, items))
            {
                captured.Add((CSharpType(variable.Type.TypeArguments[0]) + "[]", items));
            }

            var name = variable.Shared ?? variable.CSharpCode;
            if (!IsCSharpName(name) || !(UsesName(body, name) || pair?.Variables.Contains(variable) == true))
            {
                continue;
            }

            if ((variable.Mutable && !isParallel) || variable.Value is not null || !_functionSpan.Contains(variable.Declaration.Start) || HasUnknown(variable.Type)
                || (!isParallel && _objects.TryGetValue(variable.Type.Name, out var declared) && declared.Syntax.Kind == ObjectDeclarationKind.Struct))
            {
                return null;
            }

            captured.Add((variable.Shared is null ? CSharpType(variable.Type) : SharedType(variable.Type), name));
        }

        var isInlined = !OperationTree.Walk(lambda.Body).Skip(MaximumInlinedNodes).Any();
        FunctionStruct? created = null;
        return () => created ??= DeclareStruct(type, parameters, body, captured, isInlined, isSmall, pair);
    }

    /// <summary>Returns how to create a struct that calls a function with a name.</summary>
    private Func<FunctionStruct>? StructOf(VelaType type, string function)
    {
        if (!CanBeStruct(type))
        {
            return null;
        }

        var names = Enumerable.Range(0, type.TypeArguments.Count - 1).Select(static index => "argument" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var parameters = string.Join(", ", names.Select((name, index) => $"{CSharpType(type.TypeArguments[index])} {name}"));
        var result = type.TypeArguments[^1].IsSameAs(VelaType.Unit) ? string.Empty : "return ";
        FunctionStruct? created = null;
        return () => created ??= DeclareStruct(type, parameters, $"    {result}{function}({string.Join(", ", names)});{Environment.NewLine}", [], isInlined: true, isSmall: false);
    }

    private bool CanBeStruct(VelaType type) => _functionStructs is not null && type.TypeArguments.Count <= MaximumStructParameters + 1 && !HasUnknown(type);

    /// <param name="isSmall">Whether every result is a Long that fits in an Int.</param>
    /// <param name="pair">The version of the function for two numbers, if it has one.</param>
    private FunctionStruct DeclareStruct(VelaType type, string parameters, string body, List<(string Type, string Name)> captured, bool isInlined, bool isSmall, WholePair? pair = null)
    {
        var name = _functionStructPrefix + _functionStructs!.Count.ToString(CultureInfo.InvariantCulture);
        var fields = captured.Select(static (variable, index) => (variable.Type, variable.Name, Field: "__velaField" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        var writer = new CodeWriter();
        writer.WriteLine($"internal readonly struct {name}({string.Join(", ", fields.Select(static field => $"{field.Type} {field.Field}Value"))}) : {FunctionInterface(type, "IVela")}");
        writer.WriteLine("{");
        foreach (var field in fields)
        {
            writer.WriteLine($"    private readonly {field.Type} {field.Field} = {field.Field}Value;");
        }

        if (isSmall)
        {
            writer.WriteLine("    public static bool IsSmall => true;");
        }

        if (isInlined)
        {
            writer.WriteLine("    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        }

        var result = type.TypeArguments[^1];
        writer.WriteLine($"    public {(result.IsSameAs(VelaType.Unit) ? "void" : CSharpType(result))} Invoke({parameters})");
        writer.WriteLine("    {");
        foreach (var field in fields)
        {
            // The lambdas inside this one can capture a variable, but not a field of a struct.
            writer.WriteLine($"    {field.Type} {field.Name} = {field.Field};");
        }

        writer.AppendGenerated(body);
        writer.WriteLine("    }");
        if (pair is not null)
        {
            WriteWholePair(writer, pair, [.. fields.Select(static field => $"{field.Type} {field.Name} = {field.Field};")]);
        }

        writer.WriteLine("}");
        _functionStructs.Add(writer.ToString());
        return new FunctionStruct(name, fields.Length == 0 ? $"default({name})" : $"new {name}({string.Join(", ", fields.Select(static field => field.Name))})");
    }

    /// <summary>Returns the interface of the structs that do the work of a function type, or the struct that has a delegate.</summary>
    private static string FunctionInterface(VelaType type, string prefix)
    {
        var isAction = type.TypeArguments[^1].IsSameAs(VelaType.Unit);
        var types = (isAction ? type.TypeArguments.Take(type.TypeArguments.Count - 1) : type.TypeArguments).Select(CSharpType).ToArray();
        return $"global::Vela.Runtime.{prefix}{(isAction ? "Action" : "Function")}{(types.Length == 0 ? string.Empty : $"<{string.Join(", ", types)}>")}";
    }

    /// <summary>Creates the symbol of a parameter that receives a struct, which becomes a delegate only where it has to be one.</summary>
    private static VariableSymbol StructParameter(VelaType type, string structType, string name) => new(type, false)
    {
        Value = new ExpressionResult(type, $"(({CSharpType(type)}){name}.Invoke)") 
        {
            Callee = name + ".Invoke",
            Function = () => new FunctionStruct(structType, name),
            SmallWhen = type.TypeArguments[^1].IsSameAs(VelaType.Long) ? structType + ".IsSmall" : null
        }
    };

    /// <summary>Writes the function that receives delegates, which the program uses as a value and in most calls.</summary>
    private void WriteDelegateVersion(string returnType, string name, string[] genericNames, List<string> parameters, FunctionDeclarationSyntax function, List<(int Index, VelaType Type)> structs)
    {
        var types = genericNames.Select(EscapeIdentifier).Concat(structs.Select(item => FunctionInterface(item.Type, "Vela")));
        var arguments = function.Parameters.Select((parameter, index) => structs.Exists(item => item.Index == index) ? $"new({ParameterName(parameter)})" : ParameterName(parameter));
        _writer.WriteLine($"internal static {returnType} {name}{FormatGenericParameterNames(genericNames)}({string.Join(", ", parameters)}){FormatWhereClauses(function.GenericParameters)} =>");
        _writer.WriteLine($"    {name}{SpecializedSuffix}<{string.Join(", ", types)}>({string.Join(", ", arguments)});");
        _writer.WriteLine();
    }

    /// <summary>Replaces the code of the arguments with structs when at least one of them is a function that the call names or writes.</summary>
    private static void UseStructs(StructArguments structs, VelaType[] types, Dictionary<string, VelaType> typeArguments, BoundArgument[] bound, string[] codes)
    {
        if (!structs.Parameters.Any(index => bound[index] is { Kept: null, Value.Function: not null }))
        {
            return;
        }

        foreach (var index in structs.Parameters)
        {
            var type = types[index].Substitute(typeArguments);
            var argument = bound[index];
            var wrapper = FunctionInterface(type, "Vela");
            var value = argument is { Kept: null, Value.Function: { } create } && argument.Value.Type.IsSameAs(type)
                ? create()
                : new FunctionStruct(wrapper, $"new {wrapper}({codes[index]})");
            codes[index] = value.Code;
            structs.Types.Add(value.Type);
        }
    }

    /// <summary>Emits an operation of a list that calls a function for its elements.</summary>
    private ExpressionResult EmitFunctionOperation(
        CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, string name, VelaType result, ExpressionResult[] arguments, VelaType function, params VelaType[] typeArguments) =>
        EmitFunctionOperation(call, receiver, member, name, result, arguments, function, keys: null, typeArguments);

    private ExpressionResult EmitFunctionOperation(
        CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, string name, VelaType result, ExpressionResult[] arguments, VelaType function, string? keys, params VelaType[] typeArguments)
    {
        var operation = EmitLocatedOperation(call, receiver, member, name, result, arguments, [function]);
        if (_optimize && _semantic is null && arguments is [var callback] && callback.Type.IsSameAs(function)
            && result is { Name: "List", TypeArguments: [{ Name: "Int" }] } && name is "Map" or "Filter")
        {
            var location = SourceLocationCode(call);
            operation = operation with
            {
                FusedSum = sum => $"{receiver.Code}.{name}Sum({callback.Code}, {location}, {sum})"
            };
        }

        if (arguments is not [{ Function: { } create } argument] || HasUnknown(function) || !argument.Type.IsSameAs(function))
        {
            return operation;
        }

        var value = create();
        List<string> types = [.. typeArguments.Select(CSharpType), value.Type];
        if (keys is not null)
        {
            types.Add(keys);
        }

        var emittedTypes = string.Join(", ", types);
        return operation with
        {
            Code = $"{receiver.Code}.{name}<{emittedTypes}>({value.Code}, {SourceLocationCode(call)})",
            FusedSum = operation.FusedSum is null ? null
                : sum => $"{receiver.Code}.{name}Sum<{value.Type}>({value.Code}, {SourceLocationCode(call)}, {sum})"
        };
    }

    /// <summary>
    /// Declares a struct that reads the numbers that decide the order of a function that compares two elements, and returns
    /// its name. Returns null when the function has to run for each comparison.
    /// </summary>
    private string? DeclareKeys(ExpressionSyntax? argument, FunctionDeclarationSyntax? declaration, VelaType element)
    {
        if (_functionStructs is null || argument is null || HasUnknown(element))
        {
            return null;
        }

        var (parameters, body) = argument switch
        {
            LambdaExpressionSyntax lambda => (lambda.Parameters, lambda.Body),
            _ when declaration is { GenericParameters.Count: 0, AsyncKeyword: null, FfiKeyword: null } function => (function.Parameters, function.Body),
            _ => ([], null)
        };
        if (body is null || parameters is not [var first, var second] || ComparisonOrder.Of(body, first.Identifier.Text, second.Identifier.Text) is not { } order)
        {
            return null;
        }

        const string item = "item";
        var scope = new Scope(null);
        foreach (var parameter in parameters)
        {
            _ = scope.TryAdd(parameter.Identifier.Text, new VariableSymbol(element, false, item)
            {
                Name = parameter.Identifier.Text,
                Kind = BindingKind.Argument,
                Value = new ExpressionResult(element, item) { Pure = new PureValue(item) }
            });
        }

        var reads = new List<string>();
        var diagnostics = _diagnostics.Items.Count;
        foreach (var key in order)
        {
            var value = EmitExpression(key.Read, scope);
            if (_diagnostics.Items.Count != diagnostics || PureOf(value) is not { Checks: 0, Steps.Count: 0, Kept.Count: 0 } pure || !HasKey(value.Type, key.IsSubtracted))
            {
                _diagnostics.Truncate(diagnostics);
                return null;
            }

            reads.Add($"{(key.IsDescending ? "~" : string.Empty)}global::Vela.Runtime.VelaKeys.Of({pure.Code})");
        }

        var name = _functionStructPrefix + _functionStructs.Count.ToString(CultureInfo.InvariantCulture);
        var writer = new CodeWriter();
        writer.WriteLine($"internal readonly struct {name} : global::Vela.Runtime.IVelaKeys<{CSharpType(element)}>");
        writer.WriteLine("{");
        writer.WriteLine($"    public static int Count => {reads.Count.ToString(CultureInfo.InvariantCulture)};");
        writer.WriteLine($"    public static int Subtracted => {order.Index().Sum(static key => key.Item.IsSubtracted ? 1 << key.Index : 0).ToString(CultureInfo.InvariantCulture)};");
        writer.WriteLine("    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        writer.WriteLine($"    public long ReadKey({CSharpType(element)} {item}, int key) => {string.Concat(reads.SkipLast(1).Select(static (read, index) => $"key == {index.ToString(CultureInfo.InvariantCulture)} ? {read} : "))}{reads[^1]};");
        writer.WriteLine("}");
        _functionStructs.Add(writer.ToString());
        return name;
    }

    /// <summary>Whether <c>VelaKeys</c> gives a number to the values of a type. Only the difference of two whole numbers with sign says which one is smaller.</summary>
    private static bool HasKey(VelaType type, bool isSubtracted) => type.IsSameAs(VelaType.Int) || type.IsSameAs(VelaType.Long)
        || (!isSubtracted && (type.IsSameAs(VelaType.UInt) || IsReal(type) || type.IsSameAs(VelaType.Date) || type.IsSameAs(VelaType.Instant)));

    /// <summary>Whether generated code reads a variable. The name of a member does not count.</summary>
    private static bool UsesName(string code, string name)
    {
        for (var index = code.IndexOf(name, StringComparison.Ordinal); index >= 0; index = code.IndexOf(name, index + name.Length, StringComparison.Ordinal))
        {
            var end = index + name.Length;
            var isPart = index > 0 && (IsNamePart(code[index - 1]) || (code[index - 1] == '.' && (index == 1 || code[index - 2] != '.')));
            if (!isPart && (end == code.Length || !IsNamePart(code[end])))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A struct that does the work of a function value, and the code that creates it.</summary>
    private sealed record FunctionStruct(string Type, string Code);

    /// <summary>The parameters of a call that can receive structs, and the types of the ones that they receive.</summary>
    private sealed record StructArguments(int[] Parameters)
    {
        public List<string> Types { get; } = [];
    }
}
