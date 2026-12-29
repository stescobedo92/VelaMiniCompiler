using System.Globalization;
using Vela.Backend.Emission;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Emits the loops, sums and sorts of <c>vela.core.parallel</c>, which use several cores.</summary>
internal sealed partial class CSharpEmitter : ISharedWritesProgram
{
    private const string ParallelModule = "vela.core.parallel";
    private const string ParallelChecks = "VelaParallelChecks";

    /// <summary>The most generic types that the search for a value that can change follows from one type.</summary>
    private const int MaximumPlainTypes = 1024;

    /// <summary>The most levels of type arguments that the same search follows, so that it ends soon in a type that grows slowly.</summary>
    private const int MaximumPlainLevels = 64;

    // The functions that run while the one that wrote them waits, so the variables outside keep their values.
    private readonly HashSet<LambdaExpressionSyntax> _parallelFunctions = new(ReferenceEqualityComparer.Instance);
    private readonly List<ParallelCheck> _parallelChecks = [];

    // Limits stop the search in generic types, so an answer can depend on the ones before it. The code of a program with parallel loops is never reused.
    private readonly HashSet<VelaType> _plainTypes = new(PlainTypeComparer.Instance);
    private readonly HashSet<VelaType> _changingTypes = new(PlainTypeComparer.Instance);
    private SharedWrites? _sharedWrites;

    private SharedWrites Shared => _sharedWrites ??= new SharedWrites(Intermediate, this, _diagnostics);

    private ExpressionResult EmitParallelCall(CallExpressionSyntax call, SyntaxToken operation, Scope scope)
    {
        var parameters = operation.Text switch
        {
            "cores" => 0,
            "sort" => 1,
            "for_each" or "map" or "sum" or "sort_by" or "sort_with" => 2,
            "reduce" => 4,
            _ => -1
        };
        if (parameters < 0)
        {
            _ = EmitUnboundArguments(call, scope);
            return ReportUnknownCoreOperation(operation, ParallelModule);
        }

        if (call.Arguments.FirstOrDefault(static argument => argument.IsNamed) is { } named)
        {
            Report("VEL3023", named.Name!.Span, $"Core function '{operation.Text}' does not expose named arguments.", "Pass these intrinsic arguments positionally.");
        }

        var isLoop = operation.Text is "for_each" or "map" or "sum" or "reduce";
        if (call.Arguments.Count != parameters && !(isLoop && call.Arguments.Count == parameters + 1))
        {
            Report("VEL3006", call.Span, $"Core function '{operation.Text}' expects {parameters} argument(s), but received {call.Arguments.Count}.");
            return new ExpressionResult(operation.Text == "cores" ? VelaType.Int : VelaType.Unknown, "default");
        }

        if (parameters == 0)
        {
            return new ExpressionResult(VelaType.Int, "VelaParallel.Cores()");
        }

        return isLoop ? EmitParallelLoop(call, operation, scope) : EmitParallelSort(call, operation, scope);
    }

    private ExpressionResult EmitParallelLoop(CallExpressionSyntax call, SyntaxToken operation, Scope scope)
    {
        var items = EmitParallelItems(call.Arguments[0].Expression, scope);
        var function = call.Arguments[operation.Text == "reduce" ? 2 : 1].Expression;
        var isEach = operation.Text == "for_each";
        var value = EmitParallelFunction(function, CreateFunctionType([items.Element], isEach ? VelaType.Unit : VelaType.Unknown), scope);
        var result = value.Result;
        if (!isEach && result.IsSameAs(VelaType.Unit))
        {
            Report("VEL3002", function.Span, $"The function of '{operation.Text}' returns a value.", "Use 'for_each' for a function that returns nothing.");
            result = VelaType.Unknown;
        }

        List<string> types = [CSharpType(items.Element), items.Type];
        List<string> codes = [items.Code];
        var (name, type) = operation.Text switch
        {
            "for_each" => ("ForEach", VelaType.Unit),
            "map" => (items.IsList ? "MapToList" : "MapToArray", new VelaType(items.IsList ? "List" : "Array", [result])),
            "sum" => ("Sum", result),
            _ => ("Reduce", result)
        };
        if (!isEach)
        {
            types.Add(CSharpType(result));
        }

        types.Add(value.Type);
        if (operation.Text == "sum" && !result.IsNumeric && !result.IsUnknown)
        {
            Report("VEL3006", function.Span, $"The results of type '{result}' cannot be added.", "Return a number, or join the results with 'parallel.reduce'.");
        }

        if (operation.Text == "reduce")
        {
            var seed = call.Arguments[1].Expression;
            codes.Add(ConvertCode(result, EmitExpression(seed, scope, result), seed));
            codes.Add(value.Code);
            var join = EmitParallelFunction(call.Arguments[3].Expression, CreateFunctionType([result, result], result), scope);
            codes.Add(join.Code);
            types.Add(join.Type);
        }
        else
        {
            codes.Add(value.Code);
        }

        codes.Add(EmitCancellation(call, operation.Text == "reduce" ? 4 : 2, scope));
        codes.Add(CheckedLocation(call, function, items, scope, out var range));
        if (range is not null)
        {
            codes[0] = $"VelaElements.Keep({items.Code}, out var {range})";
        }

        return new ExpressionResult(type, $"VelaParallel.{name}<{string.Join(", ", types)}>({string.Join(", ", codes)})");
    }

    private string EmitCancellation(CallExpressionSyntax call, int index, Scope scope) => call.Arguments.Count > index
        ? ConvertCode(VelaType.Cancellation, EmitExpression(call.Arguments[index].Expression, scope), call.Arguments[index].Expression)
        : "null";

    private ParallelItems EmitParallelItems(ExpressionSyntax source, Scope scope)
    {
        if (source is RangeExpressionSyntax range)
        {
            var step = range.Step is null ? "1" : EmitRangeBound(range.Step, scope);
            if (range.Step is LiteralExpressionSyntax { LiteralToken.Text: "0" })
            {
                Report("VEL3032", range.Step.Span, "A range step cannot be zero.", "Use a positive step to count up or a negative step to count down.");
            }

            return new ParallelItems(
                VelaType.Int,
                "VelaIndexes",
                $"new VelaIndexes({EmitRangeBound(range.Start, scope)}, {EmitRangeBound(range.End, scope)}, {step}, {(range.IsInclusive ? "true" : "false")}, {SourceLocationCode(range)})",
                IsList: false);
        }

        var value = EmitExpression(source, scope);
        if (value.Type is { Name: "List" or "Array", TypeArguments: [var element] })
        {
            var isList = value.Type.Name == "List";
            var type = $"VelaElementsOf<{CSharpType(element)}>";
            return new ParallelItems(element, type, $"new {type}({value.Code}{(isList ? string.Empty : ", " + SourceLocationCode(source))})", isList);
        }

        if (!value.Type.IsUnknown)
        {
            Report("VEL3002", source.Span, $"A parallel loop goes through a range, a List or an Array, but received '{value.Type}'.", "Get a list first, as in 'map.keys()'.");
        }

        return new ParallelItems(VelaType.Unknown, "VelaIndexes", "default", IsList: false);
    }

    private string EmitRangeBound(ExpressionSyntax bound, Scope scope)
    {
        var value = EmitExpression(bound, scope);
        if (!value.Type.IsUnknown && !value.Type.IsSameAs(VelaType.Int))
        {
            Report("VEL3032", bound.Span, $"The bounds and the step of a parallel range must be Int, but found {value.Type}.", "Convert the value with Int(...).");
            return "0";
        }

        return value.Code;
    }

    /// <summary>Emits a function that several cores call. A struct does its work when that is possible, so that .NET can expand its calls.</summary>
    private ParallelFunction EmitParallelFunction(ExpressionSyntax function, VelaType expected, Scope scope)
    {
        for (var inner = function; inner is LambdaExpressionSyntax or ParenthesizedExpressionSyntax; inner = ((ParenthesizedExpressionSyntax)inner).Expression)
        {
            if (inner is LambdaExpressionSyntax lambda)
            {
                _parallelFunctions.Add(lambda);
                break;
            }
        }

        var value = EmitExpression(function, scope, expected);
        if (value.Type.Name != "Fn" || value.Type.TypeArguments.Count != expected.TypeArguments.Count || HasUnknown(value.Type))
        {
            if (!value.Type.IsUnknown && !HasUnknown(expected))
            {
                EnsureAssignable(expected, value.Type, function.Span);
            }
            else if (!HasUnknown(value.Type) && !expected.TypeArguments[0].IsUnknown)
            {
                Report(
                    "VEL3002",
                    function.Span,
                    $"Expected a function that takes {string.Join(" and ", expected.TypeArguments.SkipLast(1))} and returns a value, but received '{value.Type}'.",
                    "Pass the name of a function, or write one, as in 'fn(index: Int) -> Int { return index * 2; }'.");
            }

            return new ParallelFunction("VelaAction", "default", VelaType.Unknown, null);
        }

        var result = expected.TypeArguments[^1].IsUnknown ? value.Type.TypeArguments[^1] : expected.TypeArguments[^1];
        var type = new VelaType("Fn", [.. expected.TypeArguments.SkipLast(1), result]);
        var code = ConvertCode(type, value, function);
        if (value.Function is { } create && value.Type.IsSameAs(type))
        {
            var created = create();
            return new ParallelFunction(created.Type, created.Code, result, value.Declaration);
        }

        var wrapper = FunctionInterface(type, "Vela");
        return new ParallelFunction(wrapper, $"new {wrapper}({code})", result, value.Declaration);
    }

    private ExpressionResult EmitParallelSort(CallExpressionSyntax call, SyntaxToken operation, Scope scope)
    {
        var target = call.Arguments[0].Expression;
        var list = EmitExpression(target, scope);
        var location = SourceLocationCode(call);
        var isArray = list.Type.Name == "Array" && operation.Text == "sort";
        if (list.Type.TypeArguments is not [var element] || !(list.Type.Name == "List" || isArray))
        {
            if (!list.Type.IsUnknown)
            {
                Report("VEL3002", target.Span, $"'parallel.{operation.Text}' sorts {(operation.Text == "sort" ? "a List or an Array" : "a List")}, but received '{list.Type}'.");
            }

            _ = call.Arguments.Skip(1).Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
            return new ExpressionResult(VelaType.Unit, "default");
        }

        if (operation.Text == "sort")
        {
            EnsureOrdered(element, target.Span, "Sort by a value that has an order, with 'parallel.sort_by', or compare the elements yourself, with 'parallel.sort_with'.");
            return new ExpressionResult(VelaType.Unit, $"VelaParallel.Sort({list.Code}, {location})");
        }

        var argument = call.Arguments[1].Expression;
        if (operation.Text == "sort_by")
        {
            var key = EmitParallelFunction(argument, CreateFunctionType([element], VelaType.Unknown), scope);
            EnsureOrdered(key.Result, argument.Span, "Return a number, Bool, Text, Date, Instant or an enum without data.");
            return new ExpressionResult(VelaType.Unit, $"VelaParallel.SortBy<{CSharpType(element)}, {CSharpType(key.Result)}, {key.Type}>({list.Code}, {key.Code}, {location})");
        }

        var compare = EmitParallelFunction(argument, CreateFunctionType([element, element], VelaType.Int), scope);
        var keys = DeclareKeys(argument, compare.Declaration, element);
        return new ExpressionResult(
            VelaType.Unit,
            $"VelaParallel.SortWith<{CSharpType(element)}, {compare.Type}{(keys is null ? string.Empty : ", " + keys)}>({list.Code}, {compare.Code}, {location})");
    }

    /// <summary>
    /// Returns the location of a loop. The code checks first that the arrays that the loop changes are not the same as other
    /// ones that it uses, which depends on the values that the variables have there.
    /// </summary>
    private string CheckedLocation(CallExpressionSyntax call, ExpressionSyntax function, ParallelItems items, Scope scope, out string? range)
    {
        range = null;
        var location = SourceLocationCode(call);
        var code = location;
        while (function is ParenthesizedExpressionSyntax group)
        {
            function = group.Expression;
        }

        if (function is not LambdaExpressionSyntax lambda || _diagnostics.HasErrors)
        {
            return code;
        }

        foreach (var alias in Shared.PossibleAliases(lambda, call.Arguments[0].Expression, isComplete: false))
        {
            // Only the types and functions of the whole program tell whether the check is necessary.
            var name = "IsNeeded" + _parallelChecks.Count.ToString(CultureInfo.InvariantCulture);
            _parallelChecks.Add(new ParallelCheck(name, lambda, call.Arguments[0].Expression, alias));
            var (changed, used) = (EmitExpression(alias.Changed.Place, scope).Code, EmitExpression(alias.Used.Place, scope).Code);
            var names = $"{QuoteString(alias.Changed.Name)}, {QuoteString(alias.Used.Name)}, {location}";
            var check = alias.Kind switch
            {
                SharedWrites.AliasKind.Same => $"Different({changed}, {used}, {names})",
                SharedWrites.AliasKind.Repeated => $"Distinct({Objects(alias.Changed, changed, items.Type == "VelaIndexes", scope, ref range)}, {QuoteString(alias.Changed.Name)}, {location})",
                SharedWrites.AliasKind.Inside => $"Outside({Objects(alias.Changed, changed, items.Type == "VelaIndexes", scope, ref range)}, {used}, {names})",
                SharedWrites.AliasKind.Common => $"Apart({Objects(alias.Changed, changed, items.Type == "VelaIndexes", scope, ref range)}, {Objects(alias.Used, used, items.Type == "VelaIndexes", scope, ref range)}, {names})",
                _ => $"Outside({Objects(alias.Used, used, items.Type == "VelaIndexes", scope, ref range)}, {changed}, {QuoteString(alias.Used.Name)}, {QuoteString(alias.Changed.Name)}, {location})"
            };
            code = $"VelaParallel.After({ParallelChecks}.{name} ? VelaParallel.{check} : null, {code})";
        }

        return code;
    }

    /// <summary>Returns the code of the objects of a collection that the iterations use.</summary>
    private string Objects(SharedWrites.AliasPlace place, string code, bool isRange, Scope scope, ref string? range)
    {
        if (place.Index is not null)
        {
            return $"VelaParallel.One({code}.Items, {EmitExpression(place.Index, scope).Code})";
        }

        if (!place.IsOwn || !isRange)
        {
            return $"VelaParallel.All({code}.Items)";
        }

        range ??= NextValueName();
        return $"{range}.Within({code}.Items)";
    }

    /// <summary>Checks the parallel loops of the program, and writes which of them have to compare their arrays.</summary>
    private void CheckParallelLoops(CompilationUnitSyntax root)
    {
        if (!_coreModuleAliases.ContainsValue(ParallelModule) || _diagnostics.HasErrors)
        {
            return;
        }

        Shared.Check(root);
        if (_parallelChecks.Count == 0)
        {
            return;
        }

        _writer.WriteLine($"internal static class {ParallelChecks}");
        _writer.WriteLine("{");
        foreach (var check in _parallelChecks)
        {
            var isNeeded = Shared.PossibleAliases(check.Function, check.Items, isComplete: true).Any(check.Alias.IsSameAs);
            _writer.WriteLine($"    internal const bool {check.Name} = {(isNeeded ? "true" : "false")};");
        }

        _writer.WriteLine("}");
    }

    bool ISharedWritesProgram.IsPlain(VelaType type) => IsPlain(type);

    /// <summary>Whether several threads can use a value at the same time, because nothing that it reaches can change or because its type allows it.</summary>
    private bool IsPlain(VelaType type)
    {
        if (IsKnownPlain(type))
        {
            return true;
        }

        // Each type inside this one, with the types that contain it.
        var containers = new Dictionary<VelaType, List<VelaType>>(PlainTypeComparer.Instance) { [type] = [] };
        var pending = new Stack<VelaType>([type]);
        var changing = new Stack<VelaType>();
        var generics = 0;
        while (pending.TryPop(out var next))
        {
            // A generic type can contain itself with a larger type each time, and the search in its fields would never end.
            if (next.TypeArguments.Count != 0 && ++generics > MaximumPlainTypes)
            {
                _ = _changingTypes.Add(type);
                return false;
            }

            if (_changingTypes.Contains(next) || HasMoreLevels(next, MaximumPlainLevels) || PartsOf(next) is not { } parts)
            {
                changing.Push(next);
                continue;
            }

            foreach (var part in parts)
            {
                // A type can be much longer than the program, and each search for it in a set reads all its name.
                if (part.Size > MaximumTypeLength)
                {
                    changing.Push(next);
                    break;
                }

                _followedFields += 1 + (part.Size / VelaType.LongName);
                if (_followedFields > MaximumFollowedFields)
                {
                    ReportSize(DeclarationOf(containers.Keys), "The types of the values that the parallel loops share have too many fields.", "Use the same type arguments in the fields that have another generic type.");
                    return false;
                }

                if (IsKnownPlain(part))
                {
                    continue;
                }

                if (!containers.TryGetValue(part, out var known))
                {
                    containers.Add(part, known = []);
                    pending.Push(part);
                }

                known.Add(next);
            }
        }

        // A type that contains one that can change can change too, and none of the others can.
        while (changing.TryPop(out var next))
        {
            if (containers.Remove(next, out var known))
            {
                _ = _changingTypes.Add(next);
                known.ForEach(changing.Push);
            }
        }

        _plainTypes.UnionWith(containers.Keys);
        return containers.ContainsKey(type);
    }

    private bool IsKnownPlain(VelaType type) => type.IsNumeric
        || type.Name is "Bool" or "Text" or "Date" or "Instant" or "Uuid" or "Bytes" or "Unit" or "Nil" or "Secret" or "CryptoKey" or "PasswordCheck"
            or "Cancellation" or "Mutex" or "RwLock" or "TaskGroup" or "Channel" or "ProcessResult" or "Double4" or "Mask4"
        || _plainTypes.Contains(type);

    /// <summary>Returns the position of the first declaration of a record or a struct among some types.</summary>
    private TextSpan DeclarationOf(IEnumerable<VelaType> types) => types
        .Select(type => _records.TryGetValue(type.Name, out var record) ? record.Syntax.Identifier.Span
            : _objects.TryGetValue(type.Name, out var symbol) ? symbol.Syntax.Identifier.Span
            : default)
        .FirstOrDefault(static span => span.Length != 0);

    /// <summary>Returns the types of the values inside one of <paramref name="type"/>, or null when a value of the type can change.</summary>
    private IEnumerable<VelaType>? PartsOf(VelaType type)
    {
        return type.Name is "Option" or "Result" or "Tuple" ? type.TypeArguments
            : _records.TryGetValue(type.Name, out var record) ? Fields(record.Parameters, record.GenericNames)
            : _enums.TryGetValue(type.Name, out var declaration) ? declaration.Syntax.Members.SelectMany(member => Fields(member.Fields ?? [], []))
            : _objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Kind == ObjectDeclarationKind.Struct ? Fields(symbol.Parameters, symbol.GenericNames)
            : null;

        IEnumerable<VelaType> Fields(IReadOnlyList<ParameterSyntax> fields, string[] genericNames)
        {
            var substitutions = CreateGenericSubstitutions(genericNames, [.. type.TypeArguments]);
            return fields.Select(field => ResolveType(field.Type, genericNames, field.Type.Span).Substitute(substitutions));
        }
    }

    bool ISharedWritesProgram.IsStruct(VelaType type) => IsStruct(type);

    bool ISharedWritesProgram.IsObject(VelaType type) => type.Name is "List" or "Array" or "HashMap" or "HashSet" or "SortedMap" or "OrderedMap" or "Deque"
        || (_objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Kind != ObjectDeclarationKind.Struct);

    IReadOnlyList<FunctionDeclarationSyntax>? ISharedWritesProgram.MethodsOf(VelaType type, string method)
    {
        if (_records.TryGetValue(type.Name, out var record))
        {
            return [.. record.Syntax.Members.OfType<RecordMethodSyntax>().Select(static member => member.Function).Where(function => function.Identifier.Text == method)];
        }

        if (_enums.ContainsKey(type.Name))
        {
            return [];
        }

        if (_objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Kind != ObjectDeclarationKind.Interface)
        {
            return [.. MethodsOf(symbol, method)];
        }

        // An interface, or a type parameter whose values have one. The call can run the method of any class that implements it.
        var isDeclared = symbol is not null;
        return isDeclared || (type.TypeArguments.Count == 0 && !VelaType.IsBuiltIn(type.Name))
            ? [.. _objects.Values.Where(candidate => candidate.Syntax.Kind != ObjectDeclarationKind.Interface && (!isDeclared || Implements(candidate, type.Name))).SelectMany(candidate => MethodsOf(candidate, method))]
            : null;

        static IEnumerable<FunctionDeclarationSyntax> MethodsOf(ObjectSymbol symbol, string method) =>
            symbol.Syntax.Members.OfType<ObjectMethodSyntax>().Select(static member => member.Function).Where(function => function.Identifier.Text == method);
    }

    private bool Implements(ObjectSymbol symbol, string name) =>
        symbol.Syntax.ImplementedInterfaces.Any(implemented => ResolveType(implemented, symbol.GenericNames, implemented.Span).Name == name);

    bool ISharedWritesProgram.IsTypeOrModule(NameExpressionSyntax name) => FindDeclaredType(_modules.TypeKey(name.Identifier)) is not null
        || _coreModuleAliases.ContainsKey(name.Identifier.Text) || _importsByAlias.ContainsKey(name.Identifier.Text)
        || _sourcePackageAliases.ContainsKey(name.Identifier.Text) || _modules.ResolveAlias(name.Identifier) is not null;

    string? ISharedWritesProgram.ModuleOf(string alias) => _coreModuleAliases.GetValueOrDefault(alias);

    /// <summary>What a parallel loop goes through.</summary>
    private sealed record ParallelItems(VelaType Element, string Type, string Code, bool IsList);

    /// <summary>A function that several cores call.</summary>
    private sealed record ParallelFunction(string Type, string Code, VelaType Result, FunctionDeclarationSyntax? Declaration);

    /// <summary>Two arrays that have to be different objects when a loop starts, if the constant with this name is true.</summary>
    private sealed record ParallelCheck(
        string Name, LambdaExpressionSyntax Function, ExpressionSyntax Items, SharedWrites.PossibleAlias Alias);

    private sealed class PlainTypeComparer : IEqualityComparer<VelaType>
    {
        public static readonly PlainTypeComparer Instance = new();

        public bool Equals(VelaType? x, VelaType? y) => x is null ? y is null : y is not null && x.IsSameAs(y);

        public int GetHashCode(VelaType obj)
        {
            var hash = new HashCode();
            hash.Add(obj.Name, StringComparer.Ordinal);
            foreach (var argument in obj.TypeArguments)
            {
                hash.Add(argument, this);
            }

            return hash.ToHashCode();
        }
    }
}
