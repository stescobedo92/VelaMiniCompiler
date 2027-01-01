using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that adds numbers that need a division or a square root, such as <c>sum += v[j] / Double(i + j)</c>, so
/// that it computes them in pairs. The processor divides two numbers in the time of one. It adds them one after the other,
/// because another order would change the result. It goes before the normal loop, which finishes the work.
/// </summary>
/// <remarks>
/// The loop changes nothing but the sum, so it tests all its operations at the end of many iterations. If one failed, the
/// sum keeps its old value, and the normal loop repeats those iterations and reports the failure.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // A pair with more code than this would not be faster, and variables that use each other could make it endless.
    private const int MaximumPairCode = 4000;

    /// <summary>The values of an expression in two iterations that follow each other.</summary>
    /// <param name="Code">The C# code of the vector with both.</param>
    /// <param name="IsComputed">Whether an operation produced them, so they may not be finite.</param>
    private readonly record struct PairedValue(string Code, bool IsComputed);

    /// <summary>The variables that an expression can use, with their values in the two iterations.</summary>
    /// <param name="Names">What each variable does from one iteration to the next one, and its values in the first and the last.</param>
    private sealed record PairScope(VectorLoop Names, Scope Low, Scope High)
    {
        public IEnumerable<Scope> Scopes => [Low, High, Names.First, Names.Last];
    }

    private sealed class PairedSum(string prefix)
    {
        private int _names;

        public string Tests => prefix + "Tests";

        public string Whole => prefix + "Whole";

        public string Signed => prefix + "Signed";

        public string Position => prefix + "Position";

        public List<string> Setup { get; } = [];

        public List<string> Conditions { get; } = [];

        public List<string> References { get; } = [];

        public List<string> Body { get; } = [];

        /// <summary>Gets the vectors of the values that are the same in all iterations.</summary>
        public Dictionary<string, string> Repeated { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets or sets whether an operation is so slow that two of them at once save time.</summary>
        public bool IsWorthwhile { get; set; }

        public string Name(string kind) => $"{prefix}{kind}{(_names++).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Returns the lines of a loop that adds in pairs, or null if the loop does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? PairedSumLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end, bool isLongCursor)
    {
        if (_semantic is not null || _hasClosures || range.Step is not null || !variable.Type.IsSameAs(VelaType.Int)
            || loop.Body.Statements is not [.., ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment }]
            || AddedValue(assignment) is not var (operation, added) || !IsPlainArithmetic(added)
            || !scope.TryLookup(target.Identifier.Text, out var sum) || sum is not { Mutable: true, Kind: BindingKind.Local } || !sum.Type.IsSameAs(VelaType.Double)
            || OperationTree.Walk(loop.Body).Count(node => node is NameExpressionSyntax used && used.Identifier.Text == target.Identifier.Text) != (assignment.IsCompound ? 1 : 2))
        {
            return null;
        }

        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var prefix = "__velaPaired" + identifier;
            var (low, high, first, last) = (prefix + "Low", prefix + "High", prefix + "First", prefix + "Last");
            var name = loop.Syntax.Identifier.Text;
            Scope Iteration(string code) => IterationScope(scope, name, variable, code);
            var paired = new PairedSum(prefix);
            var names = new VectorLoop(identifier, name, Iteration(first), Iteration(last), prefix + "Count", paired.Position) { Element = VelaType.Double };
            var pair = new PairScope(names, Iteration(low), Iteration(high));
            foreach (var statement in loop.Body.Statements.SkipLast(1))
            {
                if (statement is not LetStatementSyntax let || !IsPlainArithmetic(let.Initializer) || !TryDeclarePair(let, pair, paired))
                {
                    return null;
                }
            }

            if (PairOf(added, pair, paired) is not { } value || !paired.IsWorthwhile || paired.Body.Sum(static line => line.Length) + value.Code.Length > MaximumPairCode)
            {
                return null;
            }

            var (total, both, count) = (prefix + "Total", prefix + "Value", names.Count);
            return
            [
                $"long {count} = (long){end} - {start}{(range.IsInclusive ? " + 1" : string.Empty)};",
                $"while (VelaPairs.IsLong({count}))",
                "{",
                $"    {count} = VelaPairs.Next({count});",
                $"    int {first} = (int){start};",
                $"    int {last} = (int)({start} + {count} - 1);",
                .. paired.Setup.Select(static line => "    " + line),
                $"    if (!({string.Join(" && ", paired.Conditions.DefaultIfEmpty("true"))}))",
                "    {",
                "        break;",
                "    }",
                string.Empty,
                .. paired.References.Select(static line => "    " + line),
                $"    double {total} = {sum.CSharpCode};",
                $"    var {paired.Tests} = VelaPairs.Both(0);",
                $"    long {paired.Whole} = 0;",
                $"    long {paired.Signed} = 0;",
                $"    for (nint {paired.Position} = 0; {paired.Position} < (nint){count}; {paired.Position} += 2)",
                "    {",
                $"        int {low} = {first} + (int){paired.Position};",
                $"        int {high} = {low} + 1;",
                .. paired.Body.Select(static line => "        " + line),
                $"        var {both} = {value.Code};",
                $"        {total} {operation}= VelaPairs.Low({both});",
                $"        {total} {operation}= VelaPairs.High({both});",
                "    }",
                string.Empty,
                $"    if (!VelaPairs.AreRight({total}, {paired.Tests}, {paired.Whole}, {paired.Signed}))",
                "    {",
                "        break;",
                "    }",
                string.Empty,
                $"    {sum.CSharpCode} = {total};",
                $"    {start} += {(isLongCursor ? string.Empty : "(int)")}{count};",
                $"    {count} = (long){end} - {start}{(range.IsInclusive ? " + 1" : string.Empty)};",
                "}"
            ];
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Returns what an assignment adds to its variable or subtracts from it, or null when it does something else.</summary>
    private static (string Operation, ExpressionSyntax Value)? AddedValue(AssignmentExpressionSyntax assignment)
    {
        var sum = assignment.IsCompound ? null : SumOf(assignment);
        var value = sum?.Right ?? assignment.Value;
        return (assignment.IsCompound ? assignment.BinaryOperatorKind : sum?.OperatorToken.Kind) switch
        {
            TokenKind.Plus => ("+", value),
            TokenKind.Minus => ("-", value),
            _ => null
        };
    }

    /// <summary>Declares a variable of the loop in both iterations.</summary>
    private bool TryDeclarePair(LetStatementSyntax let, PairScope scope, PairedSum paired)
    {
        var name = let.Identifier.Text;
        var type = EmitExpression(let.Initializer, scope.Low).Type;
        if (!HasType(let, type))
        {
            return false;
        }

        if (type.IsSameAs(VelaType.Double))
        {
            if (PairOf(let.Initializer, scope, paired) is not { } value)
            {
                return false;
            }

            var vector = NamePair(value, paired);

            // Nothing uses the variable to choose an element, so its values in the first and the last iteration have no code.
            scope.Names.Slopes.Remove(name);
            scope.Names.Values[name] = new VectorValue(_ => vector, value.IsComputed);
            return scope.Scopes.All(each => each.TryAdd(name, new VariableSymbol(type, false, $"VelaPairs.{(each == scope.High ? "High" : "Low")}({vector})") { Name = name }));
        }

        if (!type.IsSameAs(VelaType.Int))
        {
            return false;
        }

        var slope = Slope(let.Initializer, scope.Names);
        var first = EmitExpression(let.Initializer, scope.Names.First);
        var last = EmitExpression(let.Initializer, scope.Names.Last);
        var isIndex = slope is not null && ElementIndex(first) is not null && ElementIndex(last) is not null && scope.Names.Sizes.TryAdd(name, let.Initializer);
        foreach (var each in new[] { scope.Low, scope.High })
        {
            var value = EmitExpression(let.Initializer, each);
            if (PairedInt(value, paired) is not { } code)
            {
                return false;
            }

            var variable = paired.Name("Int");
            paired.Body.Add($"int {variable} = {code};");
            if (!each.TryAdd(name, new VariableSymbol(type, false, variable) { Name = name, Range = RangeOf(value) }))
            {
                return false;
            }
        }

        scope.Names.Slopes.Remove(name);
        scope.Names.Values.Remove(name);
        if (isIndex)
        {
            scope.Names.Slopes[name] = slope!.Value;
        }
        else
        {
            scope.Names.Values[name] = null;
        }

        return scope.Names.First.TryAdd(name, new VariableSymbol(type, false, name) { Name = name, Value = isIndex ? first : null })
            && scope.Names.Last.TryAdd(name, new VariableSymbol(type, false, name) { Name = name, Value = isIndex ? last : null });
    }

    /// <summary>Gives a vector a name, and adds it to the test if an operation produced it.</summary>
    private static string NamePair(PairedValue value, PairedSum paired)
    {
        var name = paired.Name("Pair");
        paired.Body.Add($"var {name} = {value.Code};");
        if (value.IsComputed)
        {
            paired.Body.Add($"{paired.Tests} |= {name} - {name};");
        }

        return name;
    }

    /// <summary>Returns the code of an Int without tests, after adding what has to be tested to the total of the loop.</summary>
    private string? PairedInt(ExpressionResult value, PairedSum paired)
    {
        if (!value.Type.IsSameAs(VelaType.Int) || WholeOf(value) is not { } whole)
        {
            return null;
        }

        var (code, steps) = whole.Split(NextValueName);
        foreach (var (name, step, isTested, canBeNegative) in steps)
        {
            paired.Body.Add($"long {name} = {step};");
            if (isTested)
            {
                paired.Body.Add(canBeNegative ? $"{paired.Signed} |= {name} + 2147483648L;" : $"{paired.Whole} |= {name};");
            }
        }

        return $"(int)({code})";
    }

    /// <summary>Returns the values of a Double in both iterations.</summary>
    private PairedValue? PairOf(ExpressionSyntax expression, PairScope scope, PairedSum paired)
    {
        expression = Unwrap(expression);
        if (!scope.Names.Varies(expression))
        {
            return RepeatedPair(expression, scope, paired);
        }

        switch (expression)
        {
            case NameExpressionSyntax name when scope.Names.Values.GetValueOrDefault(name.Identifier.Text) is { } known:
                return new PairedValue(known.Code(0), false);
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation:
                return PairOf(negation.Operand, scope, paired) is { } operand ? operand with { Code = $"(-{operand.Code})" } : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } binary
                when EmitExpression(binary, scope.Low).Type.IsSameAs(VelaType.Double):
                if (PairOf(binary.Left, scope, paired) is not { } left || PairOf(binary.Right, scope, paired) is not { } right)
                {
                    return null;
                }

                var divisor = right.Code;
                if (binary.OperatorToken.Kind == TokenKind.Slash)
                {
                    // A division by infinity gives zero, which would hide it.
                    paired.IsWorthwhile = true;
                    divisor = right.IsComputed ? NamePair(right, paired) : right.Code;
                }

                return new PairedValue($"({left.Code} {binary.OperatorToken.Text} {divisor})", true);
            case IndexExpressionSyntax index when PairWindow(index, scope, paired) is { } elements:
                return new PairedValue(elements, false);
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member.Text: "sqrt" or "abs" } function, Arguments: [{ IsNamed: false } argument] } call when IsMathFunction(call):
                if (PairOf(argument.Expression, scope, paired) is not { } number)
                {
                    return null;
                }

                var isRoot = function.Member.Text == "sqrt";
                paired.IsWorthwhile |= isRoot;
                return new PairedValue($"VelaPairs.{(isRoot ? "SquareRoot" : "Abs")}({number.Code})", number.IsComputed || isRoot);
            case CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Double" }, Arguments: [{ IsNamed: false } argument] } conversion
                when CalledFunction(conversion) is null && EmitExpression(argument.Expression, scope.Low).Type.IsSameAs(VelaType.Int):
                return PairedInt(EmitExpression(argument.Expression, scope.Low), paired) is { } low
                    && PairedInt(EmitExpression(argument.Expression, scope.High), paired) is { } high
                        ? new PairedValue($"VelaPairs.Convert({low}, {high})", false)
                        : null;
            case CallExpressionSyntax call when CalledFunction(call) is { } called && CanExpand(call, called):
                return ExpandedPair(call, called, scope, paired);
            default:
                return SeparatePair(expression, scope);
        }
    }

    /// <summary>Returns a value that is the same in all iterations.</summary>
    private PairedValue? RepeatedPair(ExpressionSyntax expression, PairScope scope, PairedSum paired)
    {
        var value = EmitExpression(expression, scope.Names.First);
        if (value.Type.IsNumeric && !value.Type.IsSameAs(VelaType.Double))
        {
            value = ConvertNumeric(VelaType.Double, value, expression);
        }

        if (!value.Type.IsSameAs(VelaType.Double) || PureOf(value) is not { Kept.Count: 0 } pure)
        {
            return null;
        }

        if (pure.Steps.Count == 0 && paired.Repeated.TryGetValue(pure.Code, out var known))
        {
            return new PairedValue(known, false);
        }

        foreach (var step in pure.Steps)
        {
            paired.Setup.Add($"{step.Type} {step.Name} = {step.Code};");
            paired.Conditions.Add($"VelaNumeric.IsFinite({step.Name})");
        }

        var name = paired.Name("Same");
        paired.Setup.Add($"double {name} = {pure.Code};");
        if (pure.Checks > 0)
        {
            paired.Conditions.Add($"VelaNumeric.IsFinite({name})");
        }

        var vector = paired.Name("Repeated");
        paired.References.Add($"var {vector} = VelaPairs.Both({name});");
        paired.Repeated[pure.Code] = vector;
        return new PairedValue(vector, false);
    }

    /// <summary>Returns two elements that are together in a collection, whose limits are tested before the loop.</summary>
    private string? PairWindow(IndexExpressionSyntax index, PairScope scope, PairedSum paired)
    {
        var names = scope.Names;
        if (Slope(index.Index, names) != 1 || names.Varies(index.Receiver) || VectorCollection(index.Receiver, names) is not { } collection
            || ElementIndex(EmitExpression(index.Index, names.First)) is not { } first || ElementIndex(EmitExpression(index.Index, names.Last)) is not { } last)
        {
            return null;
        }

        var window = paired.Name("Window");
        paired.Setup.Add($"var {window} = VelaLoops.Window({collection}, {first}, {last}, {names.Count});");
        paired.Conditions.Add($"{window}.Length > 0");
        var elements = paired.Name("Elements");
        paired.References.Add($"ref double {elements} = ref VelaLoops.Start({window});");
        return $"VelaPairs.Load(ref {elements}, {paired.Position})";
    }

    /// <summary>Returns the result of a short function, whose parameters have a value in each iteration.</summary>
    private PairedValue? ExpandedPair(CallExpressionSyntax call, FunctionDeclarationSyntax function, PairScope scope, PairedSum paired)
    {
        if (!CallResultType(function.ReturnType, null, function.Identifier, [], []).IsSameAs(VelaType.Double))
        {
            return null;
        }

        var result = OnlyResult(function)!;
        var inner = new PairScope(
            new VectorLoop(string.Empty, string.Empty, scope.Names.First.Detach(), scope.Names.Last.Detach(), scope.Names.Count, paired.Position) { Element = VelaType.Double },
            scope.Low.Detach(),
            scope.High.Detach());
        foreach (var (index, argument) in call.Arguments.Index())
        {
            var parameter = function.Parameters[index];
            var name = parameter.Identifier.Text;
            var expected = CallResultType(parameter.Type, null, parameter.Identifier, [], []);
            foreach (var (outer, each) in scope.Scopes.Zip(inner.Scopes))
            {
                var value = EmitExpression(argument.Expression, outer);
                if (!value.Type.IsSameAs(expected) || PureOf(value) is not { Checks: 0, Steps.Count: 0, Reads.Count: 0, Kept.Count: 0 } pure
                    || pure.Code.Length * CountUses(result, name) > MaximumRepeatedCode
                    || !each.TryAdd(name, new VariableSymbol(value.Type, false, value.Code) { Name = name, Kind = BindingKind.Argument, Value = WithoutConstant(value) }))
                {
                    return null;
                }
            }

            if (scope.Names.Varies(argument.Expression))
            {
                if (expected.IsSameAs(VelaType.Double))
                {
                    if (PairOf(argument.Expression, scope, paired) is not { IsComputed: false } vector)
                    {
                        return null;
                    }

                    inner.Names.Values[name] = new VectorValue(_ => vector.Code, false);
                    continue;
                }

                if (!expected.IsSameAs(VelaType.Int))
                {
                    return null;
                }

                if (Slope(argument.Expression, scope.Names) is { } slope)
                {
                    inner.Names.Slopes[name] = slope;
                }
                else
                {
                    inner.Names.Values[name] = null;
                }
            }
        }

        return PairOf(result, inner, paired);
    }

    /// <summary>Returns a vector with two values that are computed one by one.</summary>
    private PairedValue? SeparatePair(ExpressionSyntax expression, PairScope scope)
    {
        var low = EmitExpression(expression, scope.Low);
        var high = EmitExpression(expression, scope.High);
        return low.Type.IsSameAs(VelaType.Double) && PureOf(low) is { Steps.Count: 0, Kept.Count: 0 } first && PureOf(high) is { Steps.Count: 0, Kept.Count: 0 } second
            ? new PairedValue($"VelaPairs.Of({first.Code}, {second.Code})", first.Checks > 0)
            : null;
    }
}
