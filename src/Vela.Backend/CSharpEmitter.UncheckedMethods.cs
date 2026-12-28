using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Gives a method that only computes a real number a second version without tests, for a call such as
/// <c>total + shape.area(scale)</c>. The sum tests its own result, and infinity and NaN never become a finite number in it, so
/// a test in the method would repeat the work. If the sum fails, the program calls the normal method, which reports the
/// failure in its place.
/// </summary>
/// <remarks>
/// The second call has to find what the first one found, so the method can do nothing but compute. An interface has the
/// version only when every type that implements it has one.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    private const string UncheckedPrefix = "__velaUnchecked_";

    // The value that each method computes, or only what it reads when the method belongs to an interface.
    private readonly Dictionary<(string Type, string Method), PureValue> _uncheckedMethods = [];

    /// <summary>Finds the methods that have a version without tests, before the program is written.</summary>
    private void FindUncheckedMethods()
    {
        // Other programs can implement the interfaces of a library, and they know nothing about these versions.
        if (!_optimize || _semantic is not null || _libraryMode)
        {
            return;
        }

        BeginDeclaration();
        foreach (var record in _records.Values.Where(static record => record.GenericNames.Length == 0))
        {
            var members = new Scope(null);
            _ = members.TryAdd("self", new VariableSymbol(record.ToType(), false, "this") { Name = "self", Kind = BindingKind.Parameter });
            _currentRecord = record.Key;
            AddUncheckedMethods(record.Key, record.Syntax.Members.OfType<RecordMethodSyntax>().Select(static method => method.Function), members);
            _currentRecord = null;
        }

        var implementations = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var type in _objects.Values.Where(static type => type.Syntax.Kind != ObjectDeclarationKind.Interface))
        {
            if (type.GenericNames.Length == 0)
            {
                _currentObject = type;
                AddUncheckedMethods(type.Key, type.Syntax.Members.OfType<ObjectMethodSyntax>().Select(static method => method.Function), ConstructorValues(type));
                _currentObject = null;
            }

            foreach (var implemented in type.Syntax.ImplementedInterfaces)
            {
                if (Attempt(() => ResolveType(implemented, type.GenericNames, implemented.Span)) is { } contract)
                {
                    (System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(implementations, contract.Name, out _) ??= []).Add(type.Key);
                }
            }
        }

        var needed = new HashSet<(string, string)>();
        foreach (var (contract, types) in implementations)
        {
            if (!_objects.TryGetValue(contract, out var symbol) || symbol.GenericNames.Length > 0)
            {
                continue;
            }

            foreach (var method in symbol.Syntax.Members.OfType<InterfaceMethodSyntax>().Select(static method => method.Identifier.Text))
            {
                var values = types.Select(type => _uncheckedMethods.GetValueOrDefault((type, method))).OfType<PureValue>().ToArray();
                if (values.Length == types.Count && values.Any(static value => value.Checks > 0))
                {
                    _uncheckedMethods[(contract, method)] = new PureValue(string.Empty)
                    {
                        Checks = values.Max(static value => value.Checks),
                        Reads = [.. values.SelectMany(static value => value.Reads).Distinct(StringComparer.Ordinal)]
                    };
                    needed.UnionWith(types.Select(type => (type, method)));
                }
            }
        }

        // A method without tests is already its own version, unless its interface needs one.
        foreach (var method in _uncheckedMethods.Where(method => method.Value.Checks == 0 && !needed.Contains(method.Key)).Select(static method => method.Key).ToArray())
        {
            _ = _uncheckedMethods.Remove(method);
        }
    }

    /// <summary>Returns the scope with the parameters of a constructor, which an object keeps for its methods.</summary>
    private Scope ConstructorValues(ObjectSymbol type)
    {
        var members = new Scope(null);
        foreach (var parameter in type.Syntax.ConstructorParameters)
        {
            var name = parameter.Identifier.Text;
            if (Attempt(() => ResolveType(parameter.Type, [], parameter.Type.Span)) is { } parameterType)
            {
                _ = members.TryAdd(name, new VariableSymbol(parameterType, false, $"this.{ConstructorCaptureName(name)}") { Name = name, Kind = BindingKind.Parameter });
            }
        }

        return members;
    }

    private void AddUncheckedMethods(string owner, IEnumerable<FunctionDeclarationSyntax> methods, Scope members)
    {
        foreach (var method in methods)
        {
            if (method.ReturnType is NamedTypeSyntax { Qualifier: null, Identifier.Text: "Double" or "Float" } && method.GenericParameters.Count == 0
                && IsShort(method) && OnlyResult(method) is { } result && IsPlainArithmetic(result) && Attempt(() => UncheckedValue(method, result, members)) is { } value)
            {
                _ = _uncheckedMethods.TryAdd((owner, method.Identifier.Text), value);
            }
        }
    }

    private PureValue? UncheckedValue(FunctionDeclarationSyntax method, ExpressionSyntax result, Scope members)
    {
        var type = ResolveType(method.ReturnType, [], method.Identifier.Span, VelaType.Unit, allowVoid: true);
        var scope = new Scope(members);
        foreach (var parameter in method.Parameters)
        {
            var name = parameter.Identifier.Text;
            _ = scope.TryAdd(name, new VariableSymbol(ResolveType(parameter.Type, [], parameter.Type.Span), false, ParameterName(parameter)) { Name = name, Kind = BindingKind.Parameter });
        }

        _valueIdentifier = 0;
        var value = EmitExpression(result, scope, type);
        return value.Type.IsNumeric && PureOf(Coerce(type, value, result)) is { Kept.Count: 0 } pure ? pure : null;
    }

    /// <summary>Writes the version without tests of a method, if it has one.</summary>
    private void WriteUncheckedMethod(string owner, FunctionDeclarationSyntax method)
    {
        if (!_uncheckedMethods.TryGetValue((owner, method.Identifier.Text), out var value))
        {
            return;
        }

        // The normal method can be a stored text, so nothing here can depend on what writing it left behind.
        BeginDeclaration();
        var type = CSharpType(ResolveType(method.ReturnType, [], method.Identifier.Span, VelaType.Unit, allowVoid: true));
        _writer.WriteLine();
        WriteLineDirective(method);
        _writer.WriteLine("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        _writer.WriteLine($"public {type} {UncheckedPrefix}{method.Identifier.Text}({UncheckedParameters(method.Parameters)})");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var step in value.Steps)
        {
            _writer.WriteLine($"{step.Type} {step.Name} = {step.Code};");
        }

        // The result hides these failures, so the method itself has to tell that there is one.
        _writer.WriteLine(value.Steps.Count == 0
            ? $"return {value.Code};"
            : $"return VelaNumeric.IsFinite({ExactTest([.. value.Steps.Select(static step => step.Name)], value.Steps.All(static step => step.Type == "float"))}) ? {value.Code} : {type}.NaN;");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>Writes the version without tests of a method of an interface, if it has one.</summary>
    private void WriteUncheckedMethod(string owner, InterfaceMethodSyntax method)
    {
        if (_uncheckedMethods.ContainsKey((owner, method.Identifier.Text)))
        {
            var type = CSharpType(ResolveType(method.ReturnType, [], method.Identifier.Span, VelaType.Unit, allowVoid: true));
            _writer.WriteLine($"{type} {UncheckedPrefix}{method.Identifier.Text}({UncheckedParameters(method.Parameters)});");
        }
    }

    private string UncheckedParameters(IReadOnlyList<ParameterSyntax> parameters) =>
        string.Join(", ", parameters.Select(parameter => $"{CSharpType(ResolveType(parameter.Type, [], parameter.Type.Span))} {ParameterName(parameter)}"));

    /// <summary>Whether a call can use the version without tests, which receives every argument by position.</summary>
    private bool HasUncheckedMethod(CallExpressionSyntax call, string owner, string method, int parameters) =>
        _uncheckedMethods.ContainsKey((owner, method)) && call.Arguments.Count == parameters && call.Arguments.All(static argument => !argument.IsNamed);

    /// <summary>
    /// Returns the call to the version without tests, or null when the object or an argument does more than read a value: the
    /// repetition that reports a failure computes them again.
    /// </summary>
    private PureValue? UncheckedCall(string owner, string method, ExpressionResult receiver, ExpressionResult[] arguments)
    {
        var known = _uncheckedMethods[(owner, method)];
        var operands = arguments.Select(PureOf).Prepend(receiver.Pure).ToArray();
        return operands.All(static operand => operand is { Checks: 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false })
            ? new PureValue($"{operands[0]!.Code}.{UncheckedPrefix}{method}({string.Join(", ", operands.Skip(1).Select(static operand => operand!.Code))})")
            {
                MayBeMissing = true,
                Checks = known.Checks,
                Reads = [.. operands.SelectMany(static operand => operand!.Reads).Concat(known.Reads).Distinct(StringComparer.Ordinal)]
            }
            : null;
    }

    /// <summary>Returns an operand of an operation that keeps infinity and NaN, whose test then finds the failures of the operand too.</summary>
    private static ExpressionResult TestedLater(ExpressionResult operand) =>
        operand.Unchecked is { } value ? operand with { Pure = value, CheckedCode = operand.Code } : operand;

    /// <summary>Returns what the code that calls the methods of a type depends on, apart from the declaration itself.</summary>
    private IEnumerable<string> UncheckedMethodsOf(StatementSyntax declaration)
    {
        var (owner, methods) = declaration switch
        {
            RecordDeclarationSyntax record => (record.Identifier, record.Members.OfType<RecordMethodSyntax>().Select(static method => method.Function.Identifier.Text)),
            ObjectDeclarationSyntax { Kind: ObjectDeclarationKind.Interface } contract => (contract.Identifier, contract.Members.OfType<InterfaceMethodSyntax>().Select(static method => method.Identifier.Text)),
            ObjectDeclarationSyntax type => (type.Identifier, type.Members.OfType<ObjectMethodSyntax>().Select(static method => method.Function.Identifier.Text)),
            _ => (null, [])
        };
        if (owner is null || _uncheckedMethods.Count == 0)
        {
            yield break;
        }

        var key = _modules.TypeKey(owner);
        foreach (var method in methods)
        {
            if (_uncheckedMethods.TryGetValue((key, method), out var value))
            {
                yield return $"{method} {value.Checks.ToString(CultureInfo.InvariantCulture)} {string.Join(' ', value.Reads)}";
            }
        }
    }
}
