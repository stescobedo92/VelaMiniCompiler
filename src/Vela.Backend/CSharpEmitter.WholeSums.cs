using System.Globalization;
using System.Numerics;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Adds whole numbers two by two, for loops such as <c>total += value % 7 + add</c> or <c>total += work(value)</c>. A function
/// value whose operations have a version for two numbers has it in its struct, and the loop that calls it uses it.
/// </summary>
/// <remarks>
/// The operations have no checks, so they are only right for arguments with a few bits, for which the compiler proves that
/// nothing can fail. The runtime looks at the arguments of each batch, and the normal loop does the ones that are different.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // A function that only allows smaller numbers is not worth it.
    private const long LeastGreatestArgument = 255;

    // The results of a batch cannot leave a Long, whatever their signs are.
    private static readonly ValueRange PairResults = new(-(1L << 55), 1L << 55);

    // With fewer elements, the call and the tests take almost as long as the normal loop. A function that leaves out numbers that a
    // program can have needs more, because one of them makes the normal loop do the rest.
    private const int LeastCount = 16;
    private const int LeastCountWithOthers = 32;

    // Few programs have larger numbers in an Int. The square of an Int as a Long allows a few more than this.
    private const long LargeInt = 100_000_000;

    /// <summary>The version of a function for two numbers.</summary>
    /// <param name="Code">The C# expression, whose argument is <see cref="Argument"/>.</param>
    /// <param name="Arguments">The arguments that it allows. They are as many as a power of two, and also the negative ones are.</param>
    /// <param name="Results">The results for those arguments.</param>
    /// <param name="LeastCount">The elements of the shortest loop that is faster with it.</param>
    /// <param name="Conditions">What must be true of the variables of the function.</param>
    /// <param name="Variables">The variables that the function reads.</param>
    private sealed record WholePair(string Code, ValueRange Arguments, ValueRange Results, int LeastCount, IReadOnlyCollection<string> Conditions, IReadOnlyCollection<VariableSymbol> Variables)
    {
        public const string Argument = "__velaBoth";
    }

    /// <summary>Writes the operations of a function for two numbers.</summary>
    /// <param name="isArgument">Whether an expression is the argument of the function.</param>
    /// <param name="hidden">The variables that change, which the function cannot read.</param>
    private sealed class PairWriter(CSharpEmitter emitter, Scope scope, VelaType argument, ValueRange range, Func<ExpressionSyntax, bool> isArgument, IReadOnlyCollection<string> hidden)
    {
        public HashSet<string> Conditions { get; } = new(StringComparer.Ordinal);

        public HashSet<VariableSymbol> Variables { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets whether an operation has a Long.</summary>
        public bool HasLongs { get; private set; }

        /// <summary>Returns the code of an expression, or null when it can fail or has no version for two numbers.</summary>
        public (string Code, VelaType Type, ValueRange Range)? Write(ExpressionSyntax expression)
        {
            if (isArgument(expression))
            {
                return (WholePair.Argument, argument, range);
            }

            switch (expression)
            {
                case ParenthesizedExpressionSyntax group:
                    return Write(group.Expression);
                case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long number } } literal:
                    return emitter.EmitExpression(literal, scope).Type is var type && HasRange(type) ? (Repeated(number), type, ValueRange.Of(number)) : null;
                case NameExpressionSyntax name:
                    return WriteVariable(name);
                case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus, Operand: LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: -(long)int.MinValue } } }:
                    // The language gives this number the type Int, also when it is written with an L.
                    return (Repeated(int.MinValue), VelaType.Int, ValueRange.Of(int.MinValue));
                case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation:
                    return Write(negation.Operand) is var (operand, operandType, values) && values.Min > long.MinValue
                        ? Fitting($"(-{operand})", operandType, new ValueRange(-values.Max, -values.Min))
                        : null;
                case CallExpressionSyntax when ConversionOf(expression, scope) is var (target, value) && HasRange(target):
                    return Write(value) is var (converted, _, inside) ? Fitting(converted, target, inside) : null;
                case BinaryExpressionSyntax binary:
                    return WriteOperation(binary);
                default:
                    return null;
            }
        }

        private static string Repeated(long number) => $"VelaWholes.Both({number.ToString(CultureInfo.InvariantCulture)}L)";

        /// <summary>Returns a value whose type has it. Outside its type, the program reports an overflow.</summary>
        private static (string, VelaType, ValueRange)? Fitting(string code, VelaType type, ValueRange? values) =>
            values is { } exact && exact.IsInside(FullRange(type)) ? (code, type, exact) : null;

        private (string, VelaType, ValueRange)? WriteVariable(NameExpressionSyntax name)
        {
            if (hidden.Contains(name.Identifier.Text) || !scope.TryLookup(name.Identifier.Text, out var variable) || !HasRange(variable.Type) || variable.Value is not null
                || variable.Shared is not null || variable.Kind == BindingKind.Synthetic)
            {
                return null;
            }

            var values = RangeOf(variable, scope);
            if (variable.IsConstant)
            {
                return values.Min == values.Max ? (Repeated(values.Min), variable.Type, values) : null;
            }

            if (!values.IsInside(ValueRange.Int))
            {
                values = ValueRange.Int;
                Conditions.Add($"VelaWholes.IsSmall({variable.CSharpCode})");
            }

            variable.IsRead = true;
            Variables.Add(variable);
            return ($"VelaWholes.Both({variable.CSharpCode})", variable.Type, values);
        }

        private (string, VelaType, ValueRange)? WriteOperation(BinaryExpressionSyntax binary)
        {
            if (Write(binary.Left) is not var (left, leftType, first) || Write(binary.Right) is not var (right, rightType, second))
            {
                return null;
            }

            var type = leftType.IsSameAs(VelaType.Long) || rightType.IsSameAs(VelaType.Long) ? VelaType.Long : VelaType.Int;
            HasLongs |= type.IsSameAs(VelaType.Long);
            var operation = binary.OperatorToken.Kind;
            var positive = new ValueRange(0, int.MaxValue);
            var areInts = first.IsInside(ValueRange.Int) && second.IsInside(ValueRange.Int);
            switch (operation)
            {
                case TokenKind.Plus or TokenKind.Minus:
                    return Fitting($"({left} {binary.OperatorToken.Text} {right})", type, ValueRange.Apply(operation, first, second));
                case TokenKind.Star when areInts:
                    var products = ValueRange.Apply(operation, first, second);
                    return Fitting($"VelaWholes.Multiply({left}, {right})", type, left == right && products is { } squares ? squares with { Min = Math.Max(squares.Min, 0) } : products);
                case TokenKind.Slash or TokenKind.Percent when first.IsInside(positive) && second.Min == second.Max && second.IsInside(positive) && second.Min > 0:
                    // The product with 2^shift / divisor, rounded up, is exact for every number with 31 bits.
                    var divisor = second.Min;
                    var shift = 31 + (64 - BitOperations.LeadingZeroCount((ulong)(divisor - 1)));
                    var factor = (long)(((UInt128)1 << shift) / (ulong)divisor) + 1;
                    var numbers = $"{factor.ToString(CultureInfo.InvariantCulture)}L, {shift.ToString(CultureInfo.InvariantCulture)}";
                    return Fitting(operation == TokenKind.Slash ? $"VelaWholes.Quotient({left}, {numbers})" : $"VelaWholes.Remainder({left}, {divisor.ToString(CultureInfo.InvariantCulture)}L, {numbers})",
                        type, ValueRange.Apply(operation, first, second));
                case TokenKind.Ampersand when first.Min >= 0 || second.Min >= 0:
                    return Fitting($"({left} & {right})", type, new ValueRange(0, Math.Min(first.Min >= 0 ? first.Max : long.MaxValue, second.Min >= 0 ? second.Max : long.MaxValue)));
                case TokenKind.Pipe or TokenKind.Caret:
                    // The result has no more bits than the operands, and a sign only if one of them has it.
                    var bits = Math.Max(Math.Max(first.Max, ~first.Min), Math.Max(second.Max, ~second.Min));
                    var most = (long)(ulong.MaxValue >> BitOperations.LeadingZeroCount((ulong)bits | 1));
                    return Fitting($"({left} {binary.OperatorToken.Text} {right})", type, new ValueRange(first.Min >= 0 && second.Min >= 0 ? 0 : ~most, most));
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Returns the version of an expression for two numbers, for the greatest arguments that it allows, and for as many negative ones
    /// as it can. There are none when an operation, such as a division, needs a number from zero.
    /// </summary>
    /// <param name="result">The type of the results, or of the sum when it is known.</param>
    private WholePair? WholePairOf(ExpressionSyntax value, VelaType argument, VelaType result, Func<ExpressionSyntax, bool> isArgument, Scope scope, params string[] hidden)
    {
        if (!HasRange(argument) || !IsPlainArithmetic(value))
        {
            return null;
        }

        return Attempt<WholePair>(() =>
        {
            for (var most = FullRange(argument).Max; most >= LeastGreatestArgument; most >>= 1)
            {
                if (PairFor(new ValueRange(0, most)) is not { } positive)
                {
                    continue;
                }

                if (PairFor(new ValueRange(~most, most)) is { } signed)
                {
                    return signed;
                }

                // The runtime needs a power of two in all, so the negative numbers take the place of some of the others.
                for (var others = most >> 1; others >= LeastGreatestArgument; others >>= 1)
                {
                    if (PairFor(new ValueRange(~others, most + ~others)) is { } some)
                    {
                        return some;
                    }
                }

                return positive;
            }

            return null;
        });

        WholePair? PairFor(ValueRange arguments)
        {
            var writer = new PairWriter(this, scope, argument, arguments, isArgument, hidden);
            return writer.Write(value) is var (code, _, results) && results.IsInside(PairResults) && results.IsInside(FullRange(result))
                ? new WholePair(code, arguments, results, AllowsMost(arguments, argument, writer.HasLongs) ? LeastCount : LeastCountWithOthers, writer.Conditions, writer.Variables)
                : null;
        }
    }

    /// <summary>Tells whether a program hardly ever has the numbers that a function leaves out, or they make an operation fail.</summary>
    /// <param name="arguments">The numbers that it allows.</param>
    /// <param name="argument">The type of the numbers.</param>
    /// <param name="hasLongs">Whether an operation of the function has a Long.</param>
    private static bool AllowsMost(ValueRange arguments, VelaType argument, bool hasLongs)
    {
        // An operation that needs numbers from zero, or a large constant, leaves out most of the negative ones.
        if (arguments.Min != ~arguments.Max)
        {
            return false;
        }

        // Without a Long, a number that is twice as large as the limits leaves an Int. With one, it often only leaves what the vectors can do.
        return argument.IsSameAs(VelaType.Long) ? arguments.Max > int.MaxValue : !hasLongs || arguments.Max >= LargeInt;
    }

    /// <summary>Returns the version for two numbers of a lambda that only returns an expression.</summary>
    private WholePair? WholePairOf(LambdaExpressionSyntax lambda, VelaType type, Scope scope) =>
        type.TypeArguments is [var argument, var result] && HasRange(argument) && HasRange(result) && lambda.Parameters is [var parameter]
            && lambda.Body.Statements is [ReturnStatementSyntax { Expression: { } value }]
                ? WholePairOf(value, argument, result, expression => expression is NameExpressionSyntax name && name.Identifier.Text == parameter.Identifier.Text, scope)
                : null;

    /// <summary>Writes the members of a struct that compute two results.</summary>
    /// <param name="fields">The lines that give the variables their values.</param>
    private static void WriteWholePair(CodeWriter writer, WholePair pair, IReadOnlyCollection<string> fields)
    {
        const string vector = "global::System.Runtime.Intrinsics.Vector128<long>";
        const string inlined = "    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";
        writer.WriteLine($"    public static long LeastArgument => {pair.Arguments.Min.ToString(CultureInfo.InvariantCulture)}L;");
        writer.WriteLine($"    public static long GreatestArgument => {pair.Arguments.Max.ToString(CultureInfo.InvariantCulture)}L;");
        writer.WriteLine($"    public static long LeastResult => {pair.Results.Min.ToString(CultureInfo.InvariantCulture)}L;");
        writer.WriteLine($"    public static int LeastCount => {pair.LeastCount.ToString(CultureInfo.InvariantCulture)};");
        writer.WriteLine("    public bool CanPair");
        writer.WriteLine("    {");
        writer.WriteLine("        get");
        writer.WriteLine("        {");
        foreach (var field in fields)
        {
            writer.WriteLine("            " + field);
        }

        writer.WriteLine($"            return {(pair.Conditions.Count == 0 ? "true" : string.Join(" && ", pair.Conditions))};");
        writer.WriteLine("        }");
        writer.WriteLine("    }");
        writer.WriteLine(inlined);
        writer.WriteLine($"    public {vector} InvokeBoth({vector} {WholePair.Argument})");
        writer.WriteLine("    {");
        foreach (var field in fields)
        {
            writer.WriteLine("        " + field);
        }

        writer.WriteLine($"        return {pair.Code};");
        writer.WriteLine("    }");
    }

    /// <summary>Declares the struct that computes what a loop adds.</summary>
    private FunctionStruct DeclareWholePair(WholePair pair)
    {
        var name = _functionStructPrefix + _functionStructs!.Count.ToString(CultureInfo.InvariantCulture);
        var fields = pair.Variables.Select(static (variable, index) => (Type: CSharpType(variable.Type), Name: variable.CSharpCode, Field: "__velaField" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        var writer = new CodeWriter();
        writer.WriteLine($"internal readonly struct {name}({string.Join(", ", fields.Select(static field => $"{field.Type} {field.Field}Value"))}) : global::Vela.Runtime.IVelaWholes");
        writer.WriteLine("{");
        foreach (var field in fields)
        {
            writer.WriteLine($"    private readonly {field.Type} {field.Field} = {field.Field}Value;");
        }

        WriteWholePair(writer, pair, [.. fields.Select(static field => $"{field.Type} {field.Name} = {field.Field};")]);
        writer.WriteLine("}");
        _functionStructs.Add(writer.ToString());
        return new FunctionStruct(name, fields.Length == 0 ? $"default({name})" : $"new {name}({string.Join(", ", fields.Select(static field => field.Name))})");
    }

    /// <summary>Returns the sum of a loop with one statement, and the function that computes what each iteration adds.</summary>
    /// <param name="loopName">The variable of the loop.</param>
    /// <param name="isArgument">Whether an expression is the element of the iteration.</param>
    private (VariableSymbol Total, FunctionStruct Function)? WholeSumOf(BlockSyntax body, Scope scope, string loopName, VelaType element, Func<ExpressionSyntax, bool> isArgument)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _diagnostics.HasErrors || _functionStructs is null || !HasRange(element)
            || body.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment }]
            || AddedValue(assignment) is not ("+", var added)
            || !scope.TryLookup(target.Identifier.Text, out var total) || total is not { Mutable: true, Kind: BindingKind.Local } || !HasRange(total.Type)
            || OperationTree.Walk(body).Count(node => node is NameExpressionSyntax used && used.Identifier.Text == target.Identifier.Text) != (assignment.IsCompound ? 1 : 2))
        {
            return null;
        }

        if (added is CallExpressionSyntax { Callee: NameExpressionSyntax callee, Arguments: [{ IsNamed: false, Expression: var argument }] }
            && scope.TryLookup(callee.Identifier.Text, out var function) && function.Value is { Callee: not null, Function: { } create })
        {
            return isArgument(argument) && function.Type.TypeArguments is [var parameter, var result] && parameter.IsSameAs(element) && HasRange(result) ? (total, create()) : null;
        }

        return WholePairOf(added, element, total.Type, isArgument, scope, target.Identifier.Text, loopName) is { } pair ? (total, DeclareWholePair(pair)) : null;
    }

    /// <summary>Returns the lines that do most of a loop over a range which adds whole numbers, or null if it does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? WholeSumLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end)
    {
        if (range.Step is not null || range.IsInclusive || !variable.Type.IsSameAs(VelaType.Int)
            || loop.Body.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Value: var added } }]
            || OperationTree.Walk(added).OfType<IndexExpressionSyntax>().FirstOrDefault() is not { } item || !IsPlainArithmetic(item))
        {
            return null;
        }

        return Attempt<List<string>>(() =>
        {
            var (first, last) = ("__velaFirst" + identifier, "__velaLast" + identifier);
            var name = loop.Syntax.Identifier.Text;
            var vector = new VectorLoop(identifier, name, IterationScope(scope, name, variable, first), IterationScope(scope, name, variable, last));
            if (Slope(item.Index, vector) != 1 || vector.Varies(item.Receiver) || EmitExpression(item.Receiver, vector.First).Type is not { Name: "Array" or "List", TypeArguments: [var element] })
            {
                return null;
            }

            vector.Element = element;
            var text = _source.Text.Substring(item.Span.Start, item.Span.Length);
            if (VectorCollection(item.Receiver, vector) is not { } items || ElementIndex(EmitExpression(item.Index, vector.First)) is not { } from || ElementIndex(EmitExpression(item.Index, vector.Last)) is not { } to
                || WholeSumOf(loop.Body, scope, name, element, expression => expression is IndexExpressionSyntax && _source.Text.AsSpan(expression.Span.Start, expression.Span.Length).SequenceEqual(text)) is not var (total, function))
            {
                return null;
            }

            var sum = "__velaTotal" + identifier;
            return
            [
                $"long {vector.Count} = (long){end} - {start};",
                $"if (VelaWholes.IsLong<{function.Type}>({vector.Count}))",
                "{",
                $"    int {first} = {start};",
                $"    int {last} = {end} - 1;",
                $"    var {sum} = {total.CSharpCode};",
                $"    {start} += VelaWholes.Add(ref {sum}, VelaLoops.Window({items}, {from}, {to}, {vector.Count}), {function.Code});",
                $"    {total.CSharpCode} = {sum};",
                "}"
            ];
        });
    }

    /// <summary>
    /// Returns the lines of a loop over the elements of a collection which adds whole numbers, or null if it does something else.
    /// </summary>
    /// <param name="normalLoop">The loop without this optimization, which does the elements that are left.</param>
    private string? WholeSumOver(HirFor loop, Scope scope, VelaType element, string normalLoop)
    {
        if (loop.Syntax.IsDestructuring || !IsPlainArithmetic(loop.Collection))
        {
            return null;
        }

        return Attempt<string>(() =>
        {
            var name = loop.Syntax.Identifier.Text;
            var vector = new VectorLoop(string.Empty, name, scope, scope) { Element = element };
            if (VectorCollection(loop.Collection, vector) is not { } items
                || WholeSumOf(loop.Body, scope, name, element, expression => expression is NameExpressionSyntax read && read.Identifier.Text == name) is not var (total, function)
                || OperationTree.Walk(loop.Collection).Any(node => node is NameExpressionSyntax used && used.Identifier.Text == total.Name))
            {
                // The lines read the collection again after they change the sum, so it cannot depend on it.
                return null;
            }

            var identifier = _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
            var (sum, done) = ("__velaTotal" + identifier, "__velaDone" + identifier);
            var body = normalLoop.IndexOf('\n', StringComparison.Ordinal) + 1;
            var start = _writer.Length;
            _writer.WriteLine($"if (VelaWholes.IsLong<{function.Type}>({CountOf(items, loop.Collection, scope)}))");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine($"var {sum} = {total.CSharpCode};");
            _writer.WriteLine($"int {done} = VelaWholes.Add(ref {sum}, VelaWholes.Rest({items}, 0), {function.Code});");
            _writer.WriteLine($"{total.CSharpCode} = {sum};");
            _writer.WriteLine($"{normalLoop[..body].TrimStart().Split(" in ", 2)[0]} in VelaWholes.Rest({items}, {done}))");
            _writer.AppendGenerated(normalLoop.AsSpan(body));
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine("else");
            _writer.WriteLine("{");
            _writer.AppendGenerated(normalLoop);
            _writer.WriteLine("}");
            var text = _writer.Since(start);
            _writer.Truncate(start);
            return text;
        });
    }
}
