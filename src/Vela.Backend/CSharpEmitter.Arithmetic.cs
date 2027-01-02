using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Generates arithmetic. Whole-number operations that cannot overflow are plain C# operators. Real-number operations run
/// without a test each: infinity and NaN survive every later operation, so one test at the end finds a failure of any of
/// them, and only then the program repeats the operations with their checks, which report the exact one.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // More tests than this in one group would keep too many values alive.
    private const int MaximumGroupTests = 24;

    private static readonly System.Buffers.SearchValues<char> NameCharacters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");

    private readonly bool _optimize;
    private int _valueIdentifier;
    private ArithmeticGroup? _group;

    // The variables that the statement being emitted reads, while it can still join a group.
    private List<VariableSymbol?>? _namesUsed;

    // A handler in the same function can read the variables that an unfinished group has changed.
    private bool _hasHandlers;

    /// <summary>
    /// Consecutive statements whose results are tested together. Their assignments wait until the test succeeds, so when it
    /// fails the checked statements start from the same state and leave the program exactly as if they had always run.
    /// </summary>
    private sealed class ArithmeticGroup(string location)
    {
        public string Location { get; } = location;

        public List<(string Code, bool IsFloat)> Tests { get; } = [];

        /// <summary>Gets the statements that repeat the group, with the type of the ones that declare a variable.</summary>
        public List<(string? Type, string Code)> Checked { get; } = [];

        /// <summary>Gets the variables that the group reads.</summary>
        public HashSet<VariableSymbol> Names { get; } = new(ReferenceEqualityComparer.Instance);

        public List<KeptOperand> Kept { get; } = [];

        /// <summary>Gets the C# names of the variables that the group declares.</summary>
        public HashSet<string> Declared { get; } = new(StringComparer.Ordinal);

        public List<string> Effects { get; } = [];

        /// <summary>Gets the names of the values that variables will have.</summary>
        public Dictionary<VariableSymbol, string> Locals { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets the last assignment that waits for each field or type of element.</summary>
        public Dictionary<string, (string Place, string Value)> Stores { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The parts of an assignment to a number that can wait.</summary>
    private sealed record PendingStore(ExpressionResult Value)
    {
        public VariableSymbol? Local { get; init; }

        /// <summary>Gets the field or the type of element that changes.</summary>
        public string? Memory { get; init; }

        /// <summary>Gets the object and the index, as code that identifies the same place in the group.</summary>
        public string? Place { get; init; }

        /// <summary>
        /// Gets whether the place is the same, and exists or not, before and after a call that computes the value. The place
        /// is chosen before the value, but a value that waits for its test runs first.
        /// </summary>
        public bool IsFixed { get; init; }

        /// <summary>Creates the assignment of a value that is already verified.</summary>
        public required Func<string, string> Assign { get; init; }

        /// <summary>Creates the assignment that the checked repetition makes.</summary>
        public required Func<string, string> Replay { get; init; }
    }

    private static bool IsReal(VelaType type) => type.IsSameAs(VelaType.Double) || type.IsSameAs(VelaType.Float);

    private static PureValue? PureOf(ExpressionResult value) =>
        value.Pure ?? (value.IsConstant && value.Type.IsNumeric ? new PureValue(value.Code) : null);

    private static WideIndex? WideOf(ExpressionResult value) => value.Wide
        ?? (value.Type.IsSameAs(VelaType.Int) && PureOf(value) is { } pure ? new WideIndex($"(long){pure.Code}", RangeOf(value), null) : null);

    private static WholeValue? WholeOf(ExpressionResult value) => value.Whole
        ?? (value.Type.IsSameAs(VelaType.Int) && PureOf(value) is { Checks: 0, Steps.Count: 0, Kept.Count: 0 } pure ? WholeValue.Of(pure.Code, RangeOf(value)) : null);

    private string NextValueName() => "__velaValue" + _valueIdentifier++.ToString(CultureInfo.InvariantCulture);

    /// <summary>Emits an operation between two operands of the same type.</summary>
    /// <param name="leftNames">Which of the variables read by the statement belong to the left operand.</param>
    /// <param name="rightNames">Which of them belong to the right operand.</param>
    private ExpressionResult EmitArithmetic(BinaryExpressionSyntax binary, VelaType type, ExpressionResult left, ExpressionResult right, Range leftNames, Range rightNames)
    {
        var operation = binary.OperatorToken.Kind;
        var method = operation switch
        {
            TokenKind.Plus => "Add",
            TokenKind.Minus => "Subtract",
            TokenKind.Star => "Multiply",
            TokenKind.Slash => "Divide",
            TokenKind.Percent => "Remainder",
            _ => string.Empty
        };
        var location = SourceLocationCode(binary.OperatorToken.Span);
        if (_optimize && HasRange(type))
        {
            return EmitWholeArithmetic(operation, binary.OperatorToken.Text, method, type, left, right, location);
        }

        var (first, second) = (left, right);
        string Single() => $"VelaNumeric.{method}({first.Code}, {second.Code}, {location})";
        if (!_optimize || !IsReal(type) || OperandOf(ref left, binary.Left, leftNames) is not { } leftValue || OperandOf(ref right, binary.Right, rightNames) is not { } rightValue)
        {
            return new ExpressionResult(type, Single());
        }

        var known = KnownResult(operation, type, left.Known, right.Known);
        if (operation is TokenKind.Slash or TokenKind.Percent && rightValue.IsVerifiable)
        {
            // A number divided by infinity is zero, which hides the failure of the divisor.
            rightValue = rightValue.AsStep(NextValueName(), CSharpType(type));
        }

        if (!PureValue.CanRunTogether(leftValue, rightValue))
        {
            return new ExpressionResult(type, Single()) { Known = known };
        }

        var carries = operation is TokenKind.Slash or TokenKind.Percent ? leftValue.Carries : null;
        return Verified(
            type,
            PureValue.Combine($"({leftValue.Code} {binary.OperatorToken.Text} {rightValue.Code})", leftValue, rightValue, checks: 1, isVerifiable: true, carries: carries),
            $"VelaReplay.{method}({left.CheckedCode}, {right.CheckedCode}, {location})",
            Single,
            location) with
        {
            IsNotNegative = operation is TokenKind.Plus or TokenKind.Star or TokenKind.Slash && left.IsNotNegative && right.IsNotNegative
                || (operation == TokenKind.Star && leftValue.Kept.Count == 0 && leftValue.Code == rightValue.Code),
            Known = known
        };
    }

    /// <summary>
    /// Returns the result that an operation on known numbers has when the program runs, or null when it fails. Every processor
    /// gives the same one, because IEEE 754 defines it and a remainder is exact.
    /// </summary>
    private static double? KnownResult(TokenKind operation, VelaType type, double? left, double? right)
    {
        var result = operation switch
        {
            TokenKind.Plus => left + right,
            TokenKind.Minus => left - right,
            TokenKind.Star => left * right,
            TokenKind.Slash => left / right,
            TokenKind.Percent => left % right,
            _ => null
        };
        return Rounded(type, result);
    }

    /// <summary>Returns the result of a function whose exact value IEEE 754 also defines, or null when it fails.</summary>
    private static double? KnownResult(string function, VelaType type, double? value) => value is not { } number ? null : Rounded(type, function switch
    {
        "sqrt" => Math.Sqrt(number),
        "abs" => Math.Abs(number),
        "round" => Math.Round(number, MidpointRounding.AwayFromZero),
        "round_even" => Math.Round(number, MidpointRounding.ToEven),
        "floor" => Math.Floor(number),
        "ceil" => Math.Ceiling(number),
        "truncate" => Math.Truncate(number),
        _ => null
    });

    /// <summary>Returns the smaller or the larger of two numbers, or null when the compiler does not know both.</summary>
    private static double? KnownResult(string function, double? left, double? right) => (function, left, right) switch
    {
        ("min", { } one, { } other) => Math.Min(one, other),
        ("max", { } one, { } other) => Math.Max(one, other),
        _ => null
    };

    /// <summary>
    /// Returns a known number as a type stores it, or null when it is not finite. An operation on two numbers of type Float gives
    /// the same Float when a Double keeps the result first.
    /// </summary>
    private static double? Rounded(VelaType type, double? value)
    {
        var rounded = type.IsSameAs(VelaType.Float) ? (float?)value : value;
        return rounded is { } number && double.IsFinite(number) ? number : null;
    }

    /// <summary>
    /// Compares a number that is never negative with another one before testing it. Infinity and NaN are not smaller than any
    /// number, so a value that is smaller needs no test. Returns null when both have to be tested first.
    /// </summary>
    private ExpressionResult? EmitRealComparison(TokenKind operation, ExpressionResult left, ExpressionResult right, string location)
    {
        if (!_optimize || !IsReal(left.Type))
        {
            return null;
        }

        if (right.IsNotNegative && right.IsChecked)
        {
            (left, right) = (right, left);
            operation = operation switch
            {
                TokenKind.Less => TokenKind.Greater,
                TokenKind.LessOrEqual => TokenKind.GreaterOrEqual,
                TokenKind.Greater => TokenKind.Less,
                _ => TokenKind.LessOrEqual
            };
        }

        if (!left.IsNotNegative
            || PureOf(left) is not { Checks: > 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false, IsVerifiable: true } value
            || PureOf(right) is not { Checks: 0, Steps.Count: 0, Kept.Count: 0, MayBeMissing: false })
        {
            return null;
        }

        var name = NextValueName();
        var failure = $"throw VelaReplay.Failure({left.CheckedCode}, {location})";
        return new ExpressionResult(VelaType.Bool, operation is TokenKind.Less or TokenKind.LessOrEqual
            ? $"({value.Code} is var {name} && ({name} {(operation == TokenKind.Less ? "<" : "<=")} {right.Code} || (VelaNumeric.IsFinite({name}) ? false : {failure})))"
            : $"({value.Code} is var {name} && !({name} {(operation == TokenKind.Greater ? "<=" : "<")} {right.Code}) && (VelaNumeric.IsFinite({name}) ? true : {failure}))");
    }

    /// <summary>
    /// Returns an operand that can run without a test. An operand that is not arithmetic, such as a call, stays in its place
    /// and keeps its value in a variable. Returns null if it cannot, because a function value or an assignment can change the
    /// variables that the place of the result, or the repetition after a failure, reads later.
    /// </summary>
    /// <param name="names">Which of the variables read by the statement belong to the operand.</param>
    private PureValue? OperandOf(ref ExpressionResult operand, ExpressionSyntax source, Range names)
    {
        if (PureOf(operand) is { } pure)
        {
            return pure;
        }

        if (_hasClosures || operand.Code.Contains("await ", StringComparison.Ordinal)
            || OperationTree.Walk(source).Any(static node => node is AssignmentExpressionSyntax))
        {
            return null;
        }

        // The repetition does not compute the operand, so it does not need these variables.
        for (var index = names.Start.Value; _namesUsed is not null && index < names.End.Value; index++)
        {
            _namesUsed[index] = null;
        }

        var kept = new KeptOperand(CSharpType(operand.Type), NextValueName());
        var code = $"VelaElements.Keep({operand.Code}, out {kept.Type} {kept.Name})";
        operand = new ExpressionResult(operand.Type, operand.Code) { CheckedCode = kept.Name };
        return new PureValue(code) { Kept = [kept] };
    }

    private ExpressionResult EmitWholeArithmetic(TokenKind operation, string symbol, string method, VelaType type, ExpressionResult left, ExpressionResult right, string location)
    {
        var range = ValueRange.Apply(operation, RangeOf(left), RangeOf(right));
        var full = FullRange(type);
        var whole = type.IsSameAs(VelaType.Int) && WholeOf(left) is { } leftWhole && WholeOf(right) is { } rightWhole
            ? WholeValue.Combine(operation, symbol, leftWhole, rightWhole, NextValueName)
            : null;
        string OneTest(string checkedCode) => whole.Verified($"VelaReplay.Failure({checkedCode}, {location})", NextValueName);
        if (range is { } exact && exact.IsInside(full))
        {
            var isChecked = left.IsChecked || right.IsChecked;
            var checkedCode = isChecked ? $"({left.CheckedCode} {symbol} {right.CheckedCode})" : null!;
            return new ExpressionResult(type, null!)
            {
                Build = () => whole is { IsWorthwhile: true } ? OneTest(checkedCode) : $"({left.Code} {symbol} {right.Code})",
                CheckedCode = checkedCode,
                Range = exact,
                Whole = whole,
                Pure = PureOf(left) is { } leftValue && PureOf(right) is { } rightValue
                    ? PureValue.Combine($"({leftValue.Code} {symbol} {rightValue.Code})", leftValue, rightValue)
                    : null,

                // The operation is exact, but an operand may be the result of one that is not.
                Wide = CombineWide(operation, symbol, type, left, right)
            };
        }

        // A sum of a number that is not negative overflows when it is smaller than the other number.
        var isOrdered = RangeOf(right).Min >= 0;
        var canSwap = operation == TokenKind.Plus && RangeOf(left).Min >= 0 && PureOf(left) is not null && PureOf(right) is not null;
        var repeated = $"VelaReplay.{method}({left.CheckedCode}, {right.CheckedCode}, {location})";
        string Separate() => operation switch
        {
            TokenKind.Star when (ProductByConstant(type, left, right, location) ?? ProductByConstant(type, right, left, location)) is { } product => product,
            TokenKind.Plus when isOrdered => $"VelaNumeric.Increase({left.Code}, {right.Code}, {location})",
            TokenKind.Plus when canSwap => $"VelaNumeric.Increase({right.Code}, {left.Code}, {location})",
            TokenKind.Minus when isOrdered => $"VelaNumeric.Decrease({left.Code}, {right.Code}, {location})",
            _ => $"VelaNumeric.{method}({left.Code}, {right.Code}, {location})"
        };
        return new ExpressionResult(type, null!)
        {
            Build = () => whole is { IsWorthwhile: true } ? OneTest(repeated) : Separate(),
            CheckedCode = repeated,
            Range = range?.Intersect(full),
            Whole = whole,
            Wide = CombineWide(operation, symbol, type, left, right)
        };
    }

    private static WideIndex? CombineWide(TokenKind operation, string symbol, VelaType type, ExpressionResult left, ExpressionResult right) =>
        type.IsSameAs(VelaType.Int) && operation is TokenKind.Plus or TokenKind.Minus or TokenKind.Star && WideOf(left) is { } leftIndex && WideOf(right) is { } rightIndex
            ? WideIndex.Combine(operation, symbol, leftIndex, rightIndex)
            : null;

    /// <summary>Creates a value that tests itself when it is used outside a group of statements.</summary>
    /// <param name="checkedCode">The code that repeats the operations out of line, with a check each.</param>
    /// <param name="single">Creates the code for a value with only one check, which gains nothing from a separate test.</param>
    private ExpressionResult Verified(VelaType type, PureValue pure, string checkedCode, Func<string> single, string location)
    {
        var name = NextValueName();
        return new ExpressionResult(type, null!)
        {
            Pure = pure,
            CheckedCode = checkedCode,
            Build = () => pure.Checks < 2 || pure.MayBeMissing ? single() : VerifiedCode(type, pure, name, checkedCode, location)
        };
    }

    private static string VerifiedCode(VelaType type, PureValue pure, string name, string checkedCode, string location)
    {
        var tests = pure.Steps.Select(static step => step.Name).ToList();
        if (pure.IsVerifiable)
        {
            tests.Add(name);
        }

        var steps = string.Concat(pure.Steps.Select(static step => $"{step.Code} is var {step.Name} && "));
        return $"({steps}{pure.Code} is var {name} && VelaNumeric.IsFinite({ExactTest(tests, type.IsSameAs(VelaType.Float))}) ? {name} : throw VelaReplay.Failure({checkedCode}, {location}))";
    }

    /// <summary>
    /// Combines values into one that is finite only if all of them are. Zero times a finite number is zero, and zero times
    /// anything else is NaN.
    /// </summary>
    private static string ExactTest(List<string> values, bool isFloat)
    {
        if (values.Count == 1)
        {
            return values[0];
        }

        var zero = isFloat ? "0f" : "0d";
        return Sum(values.Select((value, index) => index == values.Count - 1 ? value : $"{value} * {zero}").ToList(), 0, values.Count);
    }

    /// <summary>Adds in pairs, so that the processor can make several additions at the same time.</summary>
    private static string Sum(List<string> values, int start, int count) => count == 1
        ? values[start]
        : $"({Sum(values, start, count / 2)} + {Sum(values, start + (count / 2), count - (count / 2))})";

    private ExpressionResult EmitRealNegation(UnaryExpressionSyntax unary, ExpressionResult operand)
    {
        var location = SourceLocationCode(unary);
        return PureOf(operand) is { } value
            ? Verified(
                operand.Type,
                PureValue.From($"(-{value.Code})", value, checks: 1, isVerifiable: true),
                $"VelaReplay.Negate({operand.CheckedCode}, {location})",
                () => $"VelaNumeric.Negate({operand.Code}, {location})",
                location) with { Known = -operand.Known }
            : new ExpressionResult(operand.Type, $"VelaNumeric.Negate({operand.Code}, {location})");
    }

    /// <summary>Emits a function of the math module on real numbers, or returns null when it has no unchecked form.</summary>
    private ExpressionResult? EmitRealFunction(string function, VelaType type, ExpressionResult[] arguments, string location)
    {
        if (!_optimize || !IsReal(type))
        {
            return null;
        }

        var values = arguments.Select(PureOf).ToArray();
        if (values.Any(static value => value is null))
        {
            return null;
        }

        var first = values[0]!;
        switch (function)
        {
            case "sqrt":
                return Verified(
                    type,
                    PureValue.From($"global::System.Math.Sqrt({first.Code})", first, checks: 1, isVerifiable: true),
                    $"VelaReplay.Sqrt({arguments[0].CheckedCode}, {location})",
                    () => $"VelaMath.Sqrt({arguments[0].Code}, {location})",
                    location) with
                {
                    IsNotNegative = true,
                    Known = KnownResult(function, type, arguments[0].Known)
                };
            case "abs":
                return Verified(
                    type,
                    PureValue.From($"global::System.Math.Abs({first.Code})", first, isVerifiable: first.IsVerifiable, mayBeMissing: first.MayBeMissing),
                    $"VelaMath.Abs({arguments[0].CheckedCode})",
                    () => $"VelaMath.Abs({arguments[0].Code})",
                    location) with
                {
                    IsNotNegative = true,
                    Known = KnownResult(function, type, arguments[0].Known)
                };
            case "round" or "round_even" or "floor" or "ceil" or "truncate":
                // These functions keep infinity and NaN, so a later test still finds the failure of the operand.
                var rounding = MathMethod(function);
                return Verified(
                    type,
                    PureValue.From($"VelaMath.{rounding}({first.Code})", first, isVerifiable: first.IsVerifiable, mayBeMissing: first.MayBeMissing),
                    $"VelaMath.{rounding}({arguments[0].CheckedCode})",
                    () => $"VelaMath.{rounding}({arguments[0].Code})",
                    location) with { Known = KnownResult(function, type, arguments[0].Known) };
            case "min" or "max":
                if (first.Kept.Count > 0 || values[1]!.Kept.Count > 0)
                {
                    return null;
                }

                // The smaller of infinity and a number is the number, which hides the failure of the other operand.
                var left = first.IsVerifiable ? first.AsStep(NextValueName(), CSharpType(type)) : first;
                var right = values[1]!.IsVerifiable ? values[1]!.AsStep(NextValueName(), CSharpType(type)) : values[1]!;
                var method = function == "min" ? "Min" : "Max";
                return Verified(
                    type,
                    PureValue.Combine($"global::System.Math.{method}({left.Code}, {right.Code})", left, right, mayBeMissing: left.MayBeMissing || right.MayBeMissing, carries: []),
                    $"VelaMath.{method}({arguments[0].CheckedCode}, {arguments[1].CheckedCode})",
                    () => $"VelaMath.{method}({arguments[0].Code}, {arguments[1].Code})",
                    location) with { Known = KnownResult(function, arguments[0].Known, arguments[1].Known) };
            default:
                return null;
        }
    }

    /// <summary>Converts a number to another numeric type, without a check when every value fits.</summary>
    private ExpressionResult ConvertNumeric(VelaType target, ExpressionResult value, SyntaxNode source)
    {
        if (target.IsSameAs(value.Type) || target.IsUnknown || value.Type.IsUnknown)
        {
            return value;
        }

        if (value.IntConstant is int constant && TryFormatWidenedConstant(target, constant, out var literal))
        {
            return new ExpressionResult(target, literal, IsConstant: true)
            {
                Range = HasRange(target) ? ValueRange.Of(constant) : null,
                Known = IsReal(target) ? constant : null
            };
        }

        var method = target.Name switch
        {
            "Int" => "ToInt",
            "UInt" => "ToUInt",
            "Long" => "ToLong",
            "Float" => "ToFloat",
            "Double" => "ToDouble",
            "Decimal" => "ToDecimal",
            _ => null
        };
        if (method is null)
        {
            return new ExpressionResult(target, value.Code);
        }

        var isExact = HasRange(value.Type) && (IsReal(target) || (HasRange(target) && RangeOf(value).IsInside(FullRange(target))));
        if (_optimize && isExact)
        {
            var type = CSharpType(target);
            return new ExpressionResult(target, $"(({type})({value.Code}))")
            {
                CheckedCode = value.IsChecked ? $"(({type})({value.CheckedCode}))" : null!,
                Range = HasRange(target) ? RangeOf(value) : null,
                Pure = PureOf(value) is { } pure ? PureValue.From($"(({type})({pure.Code}))", pure) : null,
                IsNotNegative = IsReal(target) && RangeOf(value).Min >= 0,
                Known = KnownReal(target, value)
            };
        }

        if (_optimize && KnownWhole(target, value.Known) is { } whole)
        {
            return whole;
        }

        var location = SourceLocationCode(source);
        if (_optimize && IsReal(target) && IsReal(value.Type) && PureOf(value) is { } real)
        {
            return Verified(
                target,
                PureValue.From($"(({CSharpType(target)})({real.Code}))", real, checks: 1, isVerifiable: true),
                $"VelaReplay.{method}({value.CheckedCode}, {location})",
                () => $"VelaNumeric.{method}({value.Code}, {location})",
                location) with { Known = Rounded(target, value.Known) };
        }

        return new ExpressionResult(target, $"VelaNumeric.{method}({value.Code}, {location})")
        {
            Range = HasRange(target) && HasRange(value.Type) ? RangeOf(value).Intersect(FullRange(target)) : null
        };
    }

    /// <summary>
    /// Returns the Double or the Float of a whole number that can only have one value, or null when the program has to compute the
    /// number, because an operation fails or calls something. The conversion rounds a Long only once.
    /// </summary>
    private static double? KnownReal(VelaType target, ExpressionResult whole)
    {
        var range = RangeOf(whole);
        return !IsReal(target) || range.Min != range.Max || PureOf(whole) is null ? null
            : target.IsSameAs(VelaType.Float) ? (float)range.Min
            : (double)range.Min;
    }

    /// <summary>
    /// Returns the whole number of a Double or a Float that the compiler knows, or null when the program has to report that it
    /// does not fit. .NET does not do the conversion when it compiles, and dividing by a number that it does not know is slow.
    /// </summary>
    private static ExpressionResult? KnownWhole(VelaType target, double? value)
    {
        (ValueRange Range, string Suffix)? type = target.Name switch
        {
            "Int" => (ValueRange.Int, string.Empty),
            "UInt" => (new ValueRange(0, uint.MaxValue), "U"),
            "Long" => (ValueRange.Long, "L"),
            _ => null
        };

        // The first number that is not a Long is 2^63.
        if (type is not var (range, suffix) || value is not (>= long.MinValue and < 9223372036854775808d) || !range.Contains((long)value.Value))
        {
            return null;
        }

        var whole = (long)value.Value;
        var digits = whole.ToString(CultureInfo.InvariantCulture) + suffix;
        var code = whole < 0 ? $"({digits})" : digits;
        return new ExpressionResult(target, code) { Range = HasRange(target) ? ValueRange.Of(whole) : null, Pure = new PureValue(code) };
    }

    private ExpressionResult Coerce(VelaType expected, ExpressionResult actual, SyntaxNode source) => expected.IsSameAs(actual.Type)
        ? actual
        : expected.IsNumeric && actual.Type.IsNumeric ? ConvertNumeric(expected, actual, source) : new ExpressionResult(expected, CoerceCode(expected, actual, source));

    /// <summary>Returns the value of a variable, which is another name while its assignment waits for a test.</summary>
    private PureValue VariableRead(VariableSymbol variable)
    {
        var code = _group is not null && _group.Locals.TryGetValue(variable, out var pending) ? pending : variable.CSharpCode;
        return new PureValue(code) { Carries = IsReal(variable.Type) && !variable.IsConstant ? [code] : [] };
    }

    /// <summary>Adds what the optimizer needs to know about reading a field.</summary>
    private ExpressionResult FieldRead(ExpressionResult receiver, VelaType type, string owner, string field, bool isMutable)
    {
        var result = new ExpressionResult(type, $"{receiver.Code}.{EscapeIdentifier(field)}");
        if (!_optimize || receiver.Pure is not { } target)
        {
            return result;
        }

        var place = $"{target.Code}.{EscapeIdentifier(field)}";
        if (!isMutable)
        {
            return result with { Pure = PureValue.From(place, target) };
        }

        var memory = owner + "." + field;
        if (_group is not null && _group.Stores.TryGetValue(memory, out var pending) && pending.Place == target.Code)
        {
            return result with { Pure = new PureValue(pending.Value) { Carries = [pending.Value] } };
        }

        return result with { Pure = new PureValue(place) { Reads = [.. target.Reads, memory] } };
    }

    /// <summary>Adds what the optimizer needs to know about reading an element of a list or an array.</summary>
    private ExpressionResult ElementRead(ExpressionResult receiver, ExpressionResult index, VelaType type, SyntaxNode source)
    {
        var read = TestedRead(receiver, index, type, source);
        return LinearElement(source) is not { } element ? read
            : IsTable(receiver.Type) ? LinearRowRead(read, element, receiver.Type, source)
            : LinearRead(read, element, receiver.Type);
    }

    private ExpressionResult TestedRead(ExpressionResult receiver, ExpressionResult index, VelaType type, SyntaxNode source)
    {
        if ((receiver.IsSpan || receiver.Items is not null) && receiver.FixedLength is int length && type.Name is "Int" or "Long" or "Bool" or "UInt"
            && index.Type.IsSameAs(VelaType.Int) && RangeOf(index) is { Min: >= 0 } bounds && bounds.Max < length)
        {
            Decision(source, true, "Proved index in range for a fixed-length primitive array");
            return new ExpressionResult(type, $"{receiver.Items ?? receiver.Code}[{index.Code}]");
        }

        var location = SourceLocationCode(source);
        var result = new ExpressionResult(type, receiver.Items is { } items
            ? $"VelaElements.Get({items}, {index.Code}, {location})"
            : $"{receiver.Code}.Get({index.Code}, {location})");
        if (!_optimize || receiver.Type.Name is not ("Array" or "List") || !IsReal(type) || (receiver.Elements ?? receiver.Pure) is not { } collection
            || index.Wide is { HasTestedFactors: true } || ElementIndex(index) is not { } place)
        {
            return result;
        }

        var checkedCode = $"VelaReplay.Get({receiver.CheckedCode}, {index.CheckedCode}, {location})";
        var memory = receiver.Type + "[]";
        if (_group is not null && _group.Stores.TryGetValue(memory, out var pending) && pending.Place == $"{collection.Code}[{place}]")
        {
            return result with { CheckedCode = checkedCode, Pure = new PureValue(pending.Value) { Carries = [pending.Value] } };
        }

        return result with
        {
            CheckedCode = checkedCode,
            Pure = new PureValue($"VelaElements.Read({receiver.Items ?? collection.Code}, {place})")
            {
                MayBeMissing = true,
                Checks = 1,
                Reads = [.. collection.Reads, .. PureOf(index)?.Reads ?? [], memory]
            }
        };
    }

    private static string ElementWrite(ExpressionResult receiver, string index, string value, string location) => receiver.Items is { } items
        ? $"VelaElements.Set({items}, {index}, {value}, {location})"
        : $"{receiver.Code}.Set({index}, {value}, {location})";

    /// <summary>Returns the code that changes an element and has its new value.</summary>
    private static string ElementPut(ExpressionResult receiver, string index, string value, string location) =>
        $"VelaElements.Put({receiver.Items ?? receiver.Code}, {index}, {value}, {location})";

    /// <summary>
    /// Declares a variable with the elements of an array, which never change place. Reading an element then does not look
    /// for them first, and .NET can move their checks out of a loop.
    /// </summary>
    private void DeclareItems(VariableSymbol variable)
    {
        if (PlainElement(variable.Type) is not { } element || (variable.Mutable && _hasClosures) || !Mentions(_body, variable.Name + "["))
        {
            return;
        }

        variable.Items = "__velaItems" + _valueIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"{CSharpType(element)}[] {variable.Items} = {variable.CSharpCode}.Storage;");
    }

    /// <summary>Returns the type of the elements of an array that always have a value, or null for any other type.</summary>
    private VelaType? PlainElement(VelaType type) =>
        _optimize && type is { Name: "Array", TypeArguments: [var element] } && (element.IsNumeric || element.IsSameAs(VelaType.Bool)) ? element : null;

    /// <summary>Returns the code of what a loop reads, which is the elements themselves when nothing has to test them.</summary>
    private string LoopSource(ExpressionResult collection) =>
        collection.Place == ListPlace.Row ? collection.Code + ".Each()"
        : collection.Items ?? (PlainElement(collection.Type) is null ? collection.Code : $"({collection.Code}).Storage");

    /// <summary>Returns the index of an element that is about to change, which is known to exist if it was read before.</summary>
    private static string VerifiedIndex(ExpressionResult index) => PureOf(index)?.Code
        ?? (index is { IsReadBefore: true, Wide: { } wide } ? $"(int){wide.Code}" : index.Code);

    /// <summary>Adds what the optimizer needs to know about the number of elements of a collection.</summary>
    private ExpressionResult CountRead(ExpressionResult receiver, VelaType type, string property)
    {
        var result = new ExpressionResult(type, $"{receiver.Items ?? receiver.View ?? receiver.Code}.{property}");
        return !_optimize || !IsBuiltInCollection(receiver.Type) ? result : result with
        {
            Range = HasRange(type) ? ValueRange.Count : null,
            Pure = (receiver.Items is null ? receiver.Pure : receiver.Elements ?? receiver.Pure) is not { } collection ? null
                : receiver.Items is { } items ? new PureValue($"{items}.{property}")
                : new PureValue($"{collection.Code}.{property}") { Reads = [.. collection.Reads, receiver.Type + "." + property] }
        };
    }

    /// <summary>Creates an operation on the bits of whole numbers, which cannot fail.</summary>
    private ExpressionResult BitOperation(string symbol, VelaType type, ExpressionResult left, ExpressionResult right, ValueRange? range) =>
        new(type, $"({left.Code} {symbol} {right.Code})", IsConstant: left.IsConstant && right.IsConstant)
        {
            CheckedCode = left.IsChecked || right.IsChecked ? $"({left.CheckedCode} {symbol} {right.CheckedCode})" : null!,
            Range = _optimize && HasRange(type) ? range : null,
            Pure = _optimize && PureOf(left) is { } first && PureOf(right) is { } second && PureValue.CanRunTogether(first, second)
                ? PureValue.Combine($"({first.Code} {symbol} {second.Code})", first, second)
                : null
        };

    /// <summary>Returns the values of an operation on bits, or null when nothing is known about them.</summary>
    private static ValueRange? BitRange(TokenKind operation, ValueRange left, ValueRange right)
    {
        if (operation == TokenKind.Ampersand)
        {
            // Neither the sign nor the size of a mask without sign can grow.
            return (left.Min >= 0, right.Min >= 0) switch
            {
                (true, true) => new ValueRange(0, Math.Min(left.Max, right.Max)),
                (true, false) => new ValueRange(0, left.Max),
                (false, true) => new ValueRange(0, right.Max),
                _ => null
            };
        }

        // The result uses no bit above the highest one of the operands.
        return left.Min >= 0 && right.Min >= 0
            ? new ValueRange(0, long.MaxValue >> (System.Numerics.BitOperations.LeadingZeroCount((ulong)(left.Max | right.Max)) - 1))
            : null;
    }

    /// <summary>Returns code for an index that cannot fail, whose value is exact or larger than any collection.</summary>
    private static string? ElementIndex(ExpressionResult index) => index.Type.IsSameAs(VelaType.Int)
        ? PureOf(index)?.Code ?? index.Wide?.Code
        : null;

    /// <summary>Whether a statement only computes numbers, so that emitting it cannot write other statements first.</summary>
    private bool MayJoinGroup(HirStatement operation, VelaType returnType, bool isTail) => operation switch
    {
        HirBinding binding => IsPlainArithmetic(binding.Initializer),
        HirEvaluate { Expression: AssignmentExpressionSyntax assignment } when !isTail || returnType.IsSameAs(VelaType.Unit) =>
            IsPlainArithmetic(assignment.Target) && IsPlainArithmetic(assignment.Value),
        _ => false
    };

    /// <summary>Whether an expression only computes a value, so nothing can change while the program does it.</summary>
    private bool IsPlainArithmetic(ExpressionSyntax expression) => IsPlainArithmetic(expression, CallsVariable);

    /// <param name="callsVariable">Whether a call can be to a variable of the function that has the expression.</param>
    private bool IsPlainArithmetic(ExpressionSyntax expression, Func<CallExpressionSyntax, bool> callsVariable) => expression switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax => true,
        MemberAccessExpressionSyntax member => IsPlainArithmetic(member.Receiver, callsVariable),
        IndexExpressionSyntax index => IsPlainArithmetic(index.Receiver, callsVariable) && IsPlainArithmetic(index.Index, callsVariable),
        ParenthesizedExpressionSyntax group => IsPlainArithmetic(group.Expression, callsVariable),
        UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation => IsPlainArithmetic(negation.Operand, callsVariable),
        BinaryExpressionSyntax
        {
            OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
                or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret or TokenKind.LessLess or TokenKind.GreaterGreater
        } binary =>
            IsPlainArithmetic(binary.Left, callsVariable) && IsPlainArithmetic(binary.Right, callsVariable),
        CallExpressionSyntax { TypeArguments.Count: 0 } call => IsPlainFunction(call, callsVariable)
            && call.Arguments.All(argument => !argument.IsNamed && IsPlainArithmetic(argument.Expression, callsVariable)),
        _ => false
    };

    private bool IsPlainFunction(CallExpressionSyntax call, Func<CallExpressionSyntax, bool> callsVariable) => !callsVariable(call) && call.Callee switch
    {
        NameExpressionSyntax name when TryGetNumericType(name.Identifier.Text, out _) => true,
        _ when CalledFunction(call) is { } function => IsExpandable(function) && HasPlainDefaults(call, function),
        _ => IsMathFunction(call)
    };

    private bool IsMathFunction(CallExpressionSyntax call) =>
        call.Callee is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } member
        && CalledFunction(call) is null
        && _coreModuleAliases.TryGetValue(alias.Identifier.Text, out var module)
        && module == "vela.core.math"
        && (member.Member.Text is "sqrt" or "abs" or "min" or "max" || (call.Arguments.Count == 1 && member.Member.Text is "round" or "round_even" or "floor" or "ceil" or "truncate"));

    /// <summary>Declares a variable whose value the group verifies later. Returns false when the value cannot wait.</summary>
    private bool TryJoinGroup(string name, VelaType type, ExpressionResult value, SyntaxNode source)
    {
        if (!_optimize || PureOf(value) is not { MayBeMissing: false } pure || (pure.Checks == 0 && _group is null))
        {
            return false;
        }

        var group = JoinGroup(pure, source);
        var cSharpType = CSharpType(type);
        _writer.WriteLine($"{cSharpType} {name} = {pure.Code};");
        group.Checked.Add((cSharpType, $"{name} = {value.CheckedCode};"));
        group.Declared.Add(name);
        AddTest(group, name, pure, type);
        return true;
    }

    private bool TryJoinGroup(PendingStore store, SyntaxNode source)
    {
        if (!_optimize || !IsReal(store.Value.Type) || PureOf(store.Value) is not { MayBeMissing: false } pure || (pure.Checks == 0 && _group is null)
            || (pure.Kept.Count > 0 && !store.IsFixed))
        {
            return false;
        }

        var group = JoinGroup(pure, source);
        var name = NextValueName();
        _writer.WriteLine($"{CSharpType(store.Value.Type)} {name} = {pure.Code};");
        group.Checked.Add((null, store.Replay(store.Value.CheckedCode) + ";"));
        AddTest(group, name, pure, store.Value.Type);
        group.Effects.Add(store.Assign(name) + ";");
        if (store.Local is { } local)
        {
            group.Locals[local] = name;
        }
        else
        {
            group.Stores[store.Memory!] = (store.Place!, name);
        }

        return true;
    }

    /// <summary>Opens a group, or continues the current one if no assignment that waits can change what the value reads.</summary>
    private ArithmeticGroup JoinGroup(PureValue value, SyntaxNode source)
    {
        if (_keptLoop is { } loop)
        {
            // The repetition of a group reads its elements again, and by then their variables can have other ones.
            loop.IsAbandoned = true;
        }

        if (_group is { } current && (value.Kept.Count > 0 || current.Tests.Count + value.Steps.Count >= MaximumGroupTests || value.Reads.Any(current.Stores.ContainsKey)))
        {
            // The names of the values that waited still exist, so the code of this value stays correct. A call cannot run
            // before the failures and the assignments that come before it.
            FlushGroup();
        }

        var group = _group ??= new ArithmeticGroup(SourceLocationCode(source));
        group.Names.UnionWith(_namesUsed?.OfType<VariableSymbol>() ?? []);
        group.Kept.AddRange(value.Kept);
        foreach (var step in value.Steps)
        {
            _writer.WriteLine($"{step.Type} {step.Name} = {step.Code};");
            AddTest(group, step.Name, step.Carries, step.Type == "float");
        }

        return group;
    }

    private static void AddTest(ArithmeticGroup group, string name, PureValue value, VelaType type)
    {
        if (value.IsVerifiable)
        {
            AddTest(group, name, value.Carries, type.IsSameAs(VelaType.Float));
        }
    }

    private static void AddTest(ArithmeticGroup group, string name, IReadOnlyList<string> carries, bool isFloat)
    {
        // The new test finds the failure of the values that this one carries.
        _ = group.Tests.RemoveAll(test => carries.Contains(test.Code));
        group.Tests.Add((name, isFloat));
    }

    /// <summary>Writes the test of the current group and the assignments that waited for it.</summary>
    private void FlushGroup()
    {
        if (_group is not { } group)
        {
            return;
        }

        _group = null;
        if (group.Tests.Count > 0)
        {
            var values = group.Tests.Select(static test => test.Code).ToList();
            var isFloat = group.Tests.TrueForAll(static test => test.IsFloat);

            // The sum of finite values can overflow, so the exact test has the last word. It never runs otherwise.
            var condition = values.Count == 1
                ? $"!VelaNumeric.IsFinite({values[0]})"
                : $"!VelaNumeric.IsFinite({Sum(values, 0, values.Count)}) && !VelaNumeric.IsFinite({ExactTest(values, isFloat)})";
            _writer.WriteLine($"if ({condition})");
            _writer.WriteLine("{");
            _writer.Indent();
            WriteReplay(group);
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        foreach (var effect in group.Effects)
        {
            _writer.WriteLine(effect);
        }
    }

    /// <summary>Writes the repetition of a group, which reports the first failure and never ends normally.</summary>
    /// <remarks>
    /// It is a function that receives its variables. In the same block, .NET would keep in memory every value that is alive
    /// during one of its calls, also when the block does not run.
    /// </remarks>
    private void WriteReplay(ArithmeticGroup group)
    {
        var names = group.Names.Where(variable => !variable.IsConstant && !group.Declared.Contains(variable.CSharpCode)).ToArray();
        var isSeparate = (group.Locals.Count == 0 || (!_hasHandlers && !_hasClosures))
            && _currentObject?.Syntax.Kind != ObjectDeclarationKind.Struct
            && names.All(static variable => IsCSharpName(variable.CSharpCode) || variable.CSharpCode.StartsWith("this", StringComparison.Ordinal));
        if (!isSeparate)
        {
            foreach (var (_, code) in group.Checked)
            {
                _writer.WriteLine(code);
            }

            _writer.WriteLine($"throw VelaReplay.Failure({group.Location});");
            return;
        }

        var name = "__velaReplay" + _valueIdentifier++.ToString(CultureInfo.InvariantCulture);
        var parameters = names.Where(static variable => IsCSharpName(variable.CSharpCode) && variable.CSharpCode != "this")
            .DistinctBy(static variable => variable.CSharpCode).ToArray();
        _writer.WriteLine($"throw {name}({string.Join(", ", parameters.Select(static variable => variable.CSharpCode).Concat(group.Kept.Select(static kept => kept.Name)))});");
        _writer.WriteLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
        _writer.WriteLine($"Exception {name}({string.Join(", ", parameters.Select(static variable => $"{ReplayType(variable)} {variable.CSharpCode}").Concat(group.Kept.Select(static kept => $"{kept.Type} {kept.Name}")))})");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var (type, code) in group.Checked)
        {
            _writer.WriteLine(type is null ? code : $"{type} {code}");
        }

        _writer.WriteLine($"return VelaReplay.Failure({group.Location});");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    // An index of 64 bits stands for an Int, and a function can keep an array or a list in a form of its own, or receive the
    // struct of a function value.
    private static string ReplayType(VariableSymbol variable) => variable switch
    {
        { Value.IsReadBefore: true } => "long",
        { Value.Function: { } create } => create().Type,
        { IsSpan: true } => "VelaLocalInts",
        { IsPacked: true } => "VelaPackedFlags",
        { Place: ListPlace.Table, Type.TypeArguments: [{ TypeArguments: [var element] }] } => $"VelaListTable<{CSharpType(element)}>",
        { Place: ListPlace.Row, Type.TypeArguments: [var element] } => $"VelaListRow<{CSharpType(element)}>",
        _ => CSharpType(variable.Type)
    };

    /// <summary>Whether the code is the name of a variable, and not a value such as the <c>true</c> of a constant.</summary>
    private static bool IsCSharpName(string code) => code.Length > 0 && code is not ("true" or "false") && (char.IsLetter(code[0]) || code[0] is '_' or '@') && code.AsSpan(1).IndexOfAnyExcept(NameCharacters) < 0;

    /// <summary>Writes an assignment that is a statement, now or together with the ones around it.</summary>
    private void WriteAssignment(ExpressionResult assignment, SyntaxNode source, Scope scope)
    {
        if (!TryWriteCounter(assignment, source) && (assignment.Store is not { } store || !TryJoinGroup(store, source)))
        {
            FlushGroup();
            _writer.WriteLine($"{assignment.Statement};");
        }

        if (assignment.Store is { Local: { } variable } known)
        {
            SetRange(scope, variable, known.Value);
        }
    }
}
