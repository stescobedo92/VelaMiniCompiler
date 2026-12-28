using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Tests the operations of a loop such as <c>for shape in shapes { total += shape.area(scale); }</c> once, at its end. A sum that
/// is infinite or NaN stays so, whatever is added later, so the last sum shows a failure of any iteration. What a sum would hide,
/// such as a divisor, goes to another one that has only zeros while nothing fails.
/// </summary>
/// <remarks>
/// The loop can do nothing but compute numbers and keep them in local variables, so it can be repeated. A function does it with
/// copies of the variables. If something fails, the normal loop starts again and reports the failure in its place. The function is
/// a separate one because .NET would take registers for it from the normal loop, which is the one that runs with few elements.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // With more hidden values in each iteration, adding them takes the time that their tests would.
    private const int MaximumHiddenTests = 1;

    // The sum whose statements are being written. They test nothing, because its end does it.
    private RealSum? _realSum;

    /// <summary>A loop that is tested once.</summary>
    /// <param name="Hidden">The C# variable with what no other variable shows.</param>
    /// <param name="Changed">The variables that the loop changes, and whether only one statement does it.</param>
    private sealed record RealSum(string Hidden, Dictionary<VariableSymbol, bool> Changed)
    {
        /// <summary>Gets or sets how many statements only compute numbers.</summary>
        public int Statements { get; set; }

        /// <summary>Gets or sets whether an iteration calls a method of an interface.</summary>
        public bool CallsInterface { get; set; }

        /// <summary>Gets the C# names of the variables that the loop changes.</summary>
        public HashSet<string> Names { get; } = [.. Changed.Keys.Select(static variable => variable.CSharpCode)];

        /// <summary>Gets the C# variables that the end of the loop tests.</summary>
        public HashSet<string> Tests { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the C# types of the values that an iteration hides.</summary>
        public List<string> HiddenTypes { get; } = [];
    }

    /// <summary>Returns a loop over a collection that tests its operations once, or null if it does something else than computing real numbers.</summary>
    /// <param name="scope">The scope with the variable of the loop.</param>
    /// <param name="loopStart">Where the text of the loop without this optimization starts, which goes to the end.</param>
    private string? RealSumOver(HirFor loop, ExpressionResult collection, Scope scope, VelaType returnType, int loopStart)
    {
        // A list that has its elements in another one or in a text does not give them as a span of its own.
        if (!_optimize || _semantic is not null || _hasClosures || _diagnostics.HasErrors
            || loop.Syntax.IsDestructuring || collection.Place != ListPlace.Own || collection.View is not null
            || collection.Type is not { Name: "Array" or "List", TypeArguments: [var element] } || (collection.Type.Name == "Array" && PlainElement(collection.Type) is null)
            || !scope.TryLookup(loop.Syntax.Identifier.Text, out var variable) || ChangedNumbers(loop.Body, scope) is not { } changed)
        {
            return null;
        }

        var identifier = _rangeIdentifier.ToString(CultureInfo.InvariantCulture);
        var (name, items) = ("__velaSum" + identifier, "__velaSummed" + identifier);
        var sum = new RealSum("__velaHidden" + identifier, changed);
        if (RealSumBody(loop, scope, returnType, sum) is not { } body || (UsesName(body, "this") && _currentObject is not { Syntax.Kind: ObjectDeclarationKind.Class }))
        {
            return null;
        }

        List<(string Type, string Name)> parameters = [($"ReadOnlySpan<{CSharpType(element)}>", items)];
        var used = OperationTree.Walk(loop.Body).OfType<NameExpressionSyntax>().Select(static used => used.Identifier.Text).Distinct(StringComparer.Ordinal)
            .Select(used => scope.TryLookup(used, out var symbol) ? symbol : null).OfType<VariableSymbol>().Where(symbol => !ReferenceEquals(symbol, variable));
        if (!TryAddParameters(parameters, body, used))
        {
            return null;
        }

        _rangeIdentifier++;

        var results = changed.Keys.Select((number, index) => (Number: number, Name: $"{name}_{index.ToString(CultureInfo.InvariantCulture)}")).ToArray();
        var normalLoop = _writer.Since(loopStart);
        var start = _writer.Length;
        if (PureOf(collection) is not { Checks: 0, Steps.Count: 0, Kept.Count: 0 })
        {
            // Both loops use the list, and only one of them can compute it.
            var computed = $" in {LoopSource(collection)})";
            _writer.WriteLine($"var {items} = {collection.Code};");
            collection = new ExpressionResult(collection.Type, items);
            var end = normalLoop.IndexOf(computed, StringComparison.Ordinal);
            normalLoop = $"{normalLoop[..end]} in {LoopSource(collection)}){normalLoop[(end + computed.Length)..]}";
        }

        var elements = collection.Items ?? $"({collection.Code}).Items";
        var count = collection.Items is not null || collection.Type.Name == "Array" ? "Length" : "Count";
        var (isFinite, done) = ("__velaFinite" + identifier, "__velaDone" + identifier);
        var arguments = parameters.Skip(1).Select(static parameter => parameter.Name).Prepend(elements).Concat(results.Select(result => $"out {CSharpType(result.Number.Type)} {result.Name}"));
        _writer.WriteLine($"if (VelaBatch.{(sum.CallsInterface ? "IsLongSumOfCalls" : "IsLongSum")}({collection.Items ?? $"({collection.Code})"}.{count}))");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"bool {isFinite} = {name}({string.Join(", ", arguments)});");
        foreach (var result in results)
        {
            _writer.WriteLine($"{result.Number.CSharpCode} = {result.Name};");
        }

        _writer.WriteLine($"if ({isFinite}) goto {done};");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.AppendGenerated(normalLoop);
        _writer.WriteLine($"{done}: ;");
        _writer.WriteLine();

        // The JIT compiler starts with slow code, which a loop with few elements would not make up for.
        const string options = "global::System.Runtime.CompilerServices.MethodImplOptions";
        _writer.WriteLine($"[global::System.Runtime.CompilerServices.MethodImpl({options}.NoInlining | {options}.AggressiveOptimization)]");
        _writer.WriteLine($"bool {name}({string.Join(", ", parameters.Select(static parameter => $"{parameter.Type} {parameter.Name}").Concat(results.Select(result => $"out {CSharpType(result.Number.Type)} {result.Name}")))})");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var result in results)
        {
            _writer.WriteLine($"{result.Name} = {result.Number.CSharpCode};");
        }

        if (sum.HiddenTypes is [var hiddenType])
        {
            _writer.WriteLine($"{hiddenType} {sum.Hidden} = 0;");
        }

        _writer.WriteLine($"foreach (var {variable.CSharpCode} in {items})");
        _writer.WriteLine("{");
        _writer.AppendGenerated(body);
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine($"if ({string.Join(" && ", sum.Tests.Select(static test => $"VelaNumeric.IsFinite({test})"))})");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var result in results)
        {
            _writer.WriteLine($"{result.Name} = {result.Number.CSharpCode};");
        }

        _writer.WriteLine("return true;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
        _writer.WriteLine("return false;");
        _writer.Unindent();
        _writer.WriteLine("}");
        var text = _writer.Since(start);
        _writer.Truncate(start);
        return text;
    }

    /// <summary>Returns the statements of the loop without tests, or null if one of them does something else than computing numbers.</summary>
    private string? RealSumBody(HirFor loop, Scope scope, VelaType returnType, RealSum sum)
    {
        var start = _writer.Length;
        _realSum = sum;
        _writer.Indent();
        _writer.Indent();
        try
        {
            return Attempt<object>(() => EmitBlock(loop.Body, scope, returnType, isTailBlock: false) ? null : sum) is not null
                && sum.Statements == loop.Body.Statements.Count && sum.Tests.Count > 0 && sum.HiddenTypes.Count <= MaximumHiddenTests ? _writer.Since(start) : null;
        }
        finally
        {
            _writer.Unindent();
            _writer.Unindent();
            _realSum = null;
            _writer.Truncate(start);
        }
    }

    /// <summary>
    /// Returns the variables that a loop changes, and whether only one statement does it, or null if the loop has other
    /// statements than declarations and assignments to local variables with real numbers.
    /// </summary>
    private Dictionary<VariableSymbol, bool>? ChangedNumbers(BlockSyntax body, Scope scope)
    {
        var changed = new Dictionary<VariableSymbol, bool>(ReferenceEqualityComparer.Instance);
        foreach (var statement in body.Statements)
        {
            if (statement is LetStatementSyntax let)
            {
                if (!OperationTree.Walk(let.Initializer).All(IsPartOfSum))
                {
                    return null;
                }
            }
            else if (statement is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax { Identifier.Text: var name } } assignment }
                || !OperationTree.Walk(assignment.Value).All(IsPartOfSum) || !scope.TryLookup(name, out var variable)
                || !IsReal(variable.Type) || !IsCSharpName(variable.CSharpCode))
            {
                return null;
            }
            else
            {
                changed[variable] = !changed.ContainsKey(variable);
            }
        }

        return changed.Count == 0 ? null : changed;
    }

    /// <summary>Whether writing an expression again changes nothing in the rest of the program, as writing a lambda would.</summary>
    private bool IsPartOfSum(SyntaxNode node) => node switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or ParenthesizedExpressionSyntax
            or UnaryExpressionSyntax or BinaryExpressionSyntax or CallArgumentSyntax => true,
        CallExpressionSyntax call => call.Callee is MemberAccessExpressionSyntax || IsPlainFunction(call),
        _ => false
    };

    /// <summary>Keeps the tests of a group for the end of the loop.</summary>
    private void KeepTests(RealSum sum, ArithmeticGroup group)
    {
        // Only a variable that every iteration computes from its own value still shows the failure at the end.
        var shown = group.Locals.Where(local => sum.Changed.GetValueOrDefault(local.Key)).ToDictionary(static local => local.Value, static local => local.Key.CSharpCode, StringComparer.Ordinal);
        foreach (var (code, isFloat, carries) in group.Tests)
        {
            if (shown.TryGetValue(code, out var name) && carries.Contains(name))
            {
                _ = sum.Tests.Add(name);
                continue;
            }

            _ = sum.Tests.Add(sum.Hidden);
            sum.HiddenTypes.Add(isFloat ? "float" : "double");
            _writer.WriteLine($"{sum.Hidden} += {code} * {(isFloat ? "0f" : "0d")};");
        }
    }
}
