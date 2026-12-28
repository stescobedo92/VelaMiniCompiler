namespace Vela.Backend.Optimization;

/// <summary>
/// C# code that computes a value and does nothing else: it changes no state and cannot fail, so it can run earlier, twice
/// or not at all. A wrong result, such as an infinite sum, is found afterwards. If it has <see cref="Kept"/> operands, such
/// as the result of a call, it has to run once and in its place.
/// </summary>
internal sealed class PureValue(string code)
{
    internal string Code { get; } = code;

    /// <summary>
    /// Gets whether a result that is not finite proves that the checked operations fail. Every operation keeps an infinite
    /// or missing operand, except a division by one and a minimum or maximum, whose operands become <see cref="Steps"/>.
    /// </summary>
    internal bool IsVerifiable { get; init; }

    /// <summary>
    /// Gets whether the value is an element, or a selection of elements, that no operation has used. It is NaN when the
    /// index is wrong, but it can also be a NaN that the element holds, so a test of the value proves nothing.
    /// </summary>
    internal bool MayBeMissing { get; init; }

    /// <summary>Gets how many tests the checked code makes to compute the same value.</summary>
    internal int Checks { get; init; }

    /// <summary>Gets the intermediate results that need a name, because they are tested apart from the final result.</summary>
    internal IReadOnlyList<PureStep> Steps { get; init; } = [];

    /// <summary>Gets the memory that the value depends on and that an assignment to another object could change.</summary>
    internal IReadOnlyList<string> Reads { get; init; } = [];

    /// <summary>
    /// Gets the variables that keep the operands that something else computed, such as a call. The repetition that reports
    /// a failure uses them instead of computing the operands again.
    /// </summary>
    internal IReadOnlyList<KeptOperand> Kept { get; init; } = [];

    /// <summary>
    /// Gets the variables that make this value infinite or NaN when they are. A test of this value also tests them.
    /// </summary>
    internal IReadOnlyList<string> Carries { get; init; } = [];

    /// <summary>
    /// Gets whether the value calls methods of the program. They only compute, but no expression shows what they read, so the
    /// value cannot leave its statement nor its iteration.
    /// </summary>
    internal bool CallsMethods { get; init; }

    /// <summary>Creates the value of an operation, with everything its operands need.</summary>
    internal static PureValue Combine(string code, PureValue left, PureValue right, int checks = 0, bool isVerifiable = false, bool mayBeMissing = false, IReadOnlyList<string>? carries = null) => new(code)
    {
        Carries = carries ?? Join(left.Carries, right.Carries),
        IsVerifiable = isVerifiable,
        MayBeMissing = mayBeMissing,
        Checks = left.Checks + right.Checks + checks,
        Steps = Join(left.Steps, right.Steps),
        Reads = Join(left.Reads, right.Reads),
        Kept = Join(left.Kept, right.Kept),
        CallsMethods = left.CallsMethods || right.CallsMethods
    };

    /// <summary>
    /// Tells whether two operands can run together. What an operand keeps can change memory and can fail, so nothing that
    /// comes before it can wait for a test, and nothing around it can read that memory at another time.
    /// </summary>
    internal static bool CanRunTogether(PureValue left, PureValue right) =>
        (right.Kept.Count == 0 || (left.Checks == 0 && left.Reads.Count == 0))
        && (left.Kept.Count == 0 || right.Steps.Count == 0);

    /// <summary>Creates the value of an operation with one operand.</summary>
    internal static PureValue From(string code, PureValue operand, int checks = 0, bool isVerifiable = false, bool mayBeMissing = false) => new(code)
    {
        Carries = operand.Carries,
        IsVerifiable = isVerifiable,
        MayBeMissing = mayBeMissing,
        Checks = operand.Checks + checks,
        Steps = operand.Steps,
        Reads = operand.Reads,
        Kept = operand.Kept,
        CallsMethods = operand.CallsMethods
    };

    /// <summary>Gives the value a name, under which it is tested.</summary>
    internal PureValue AsStep(string name, string type) => new(name)
    {
        Checks = Checks,
        Steps = [.. Steps, new PureStep(name, type, Code, Carries)],
        Reads = Reads,
        Kept = Kept,
        CallsMethods = CallsMethods
    };

    private static IReadOnlyList<T> Join<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) =>
        right.Count == 0 ? left : left.Count == 0 ? right : [.. left, .. right];
}

/// <summary>A variable with the value of an operand.</summary>
internal readonly record struct KeptOperand(string Type, string Name);

/// <summary>A named intermediate result.</summary>
internal readonly record struct PureStep(string Name, string Type, string Code, IReadOnlyList<string> Carries);

/// <summary>
/// An index computed with 64 bits, where the operations that could overflow an Int are exact. If one of them does overflow,
/// the index is outside any collection, so reading the element reveals the failure.
/// </summary>
/// <param name="Range">The values of the index when no operation has overflowed, and of the last operation if it does.</param>
/// <param name="Slack">
/// How far below 2^31 an index that has overflowed can be, or null when no operation can overflow. When only the last
/// operation has overflowed, the index can also be less than -2^31, as <paramref name="Range"/> tells.
/// </param>
/// <param name="Far">
/// The largest factor of the number that replaces an operand that has overflowed, or 0 when no operand is replaced. Later
/// operations do not bring that number back.
/// </param>
internal sealed record WideIndex(string Code, ValueRange Range, int? Slack, long Far = 0)
{
    // No array of .NET has an element at this distance of 2^31 or nearer.
    private const int UnusedIndexes = 56;

    // The number that replaces an overflow is 2^40, so its product with this factor still fits in 64 bits.
    private const long MaximumFactor = 1L << 22;

    // What the other operands can add to or take from the number that replaces an overflow.
    private static readonly ValueRange _reach = new(-(1L << 38), 1L << 38);

    /// <summary>
    /// Gets the same index with a test of each number that can hide an overflow, which costs more. An index with a slack does
    /// not tell an overflow from a valid number just below 2^31. This one never has a slack above 0.
    /// </summary>
    private WideIndex? Tested { get; init; }

    /// <summary>
    /// Gets whether the index tests the factors of a product one by one. That is good for the first and the last index of a
    /// loop, but the index of each element costs less with the single test of <see cref="ExpressionResult.Code"/>.
    /// </summary>
    internal bool HasTestedFactors { get; private init; }

    private bool IsFar => Far > 0;

    /// <summary>Returns the code of the Int that an index with a name has, which uses the name any number of times.</summary>
    /// <param name="checkedCode">The code that computes the Int with a check in each operation, for an index outside any collection.</param>
    internal static string Exact(string name, string checkedCode) =>
        $"((ulong){name} < {(1L << 31) - UnusedIndexes}UL ? (int){name} : {checkedCode})";

    /// <summary>Returns the index after it is stored in a variable. Its operands may change later, so it no longer reads them.</summary>
    internal WideIndex Named(string name) => new(name, Range, Slack, Far);

    /// <summary>Combines two indexes, or returns null when an overflow could end in a valid index.</summary>
    internal static WideIndex? Combine(Vela.Core.Lexing.TokenKind operation, string symbol, WideIndex left, WideIndex right)
    {
        if (Prepare(operation, left, right, isLeft: true) is not { } first || Prepare(operation, right, first, isLeft: false) is not { } second
            || ValueRange.Apply(operation, first.Range, second.Range) is not { } range)
        {
            return null;
        }

        var far = Math.Max(first.Far, second.Far);
        if (operation == Vela.Core.Lexing.TokenKind.Star)
        {
            if ((first.IsFar && !first.CanMultiplyBy(second)) || (second.IsFar && !second.CanMultiplyBy(first)))
            {
                return Multiply(left, right);
            }

            far *= first.IsFar ? second.Range.Max : first.Range.Max;
        }
        else if (first.CanReach(second) || second.CanReach(first))
        {
            return null;
        }

        var firstLoss = Loss(operation, second);
        var secondLoss = Loss(operation, first);
        var firstSlack = first.Slack is { } ofFirst ? ofFirst + (int)firstLoss : (int?)null;
        var secondSlack = second.Slack is { } ofSecond ? ofSecond + (int)secondLoss : (int?)null;
        var slack = firstSlack > secondSlack ? firstSlack : secondSlack ?? firstSlack;
        if (!range.IsInside(ValueRange.Int))
        {
            slack ??= 0;
        }

        return new WideIndex($"({first.Code} {symbol} {second.Code})", range, slack, far)
        {
            HasTestedFactors = first.HasTestedFactors || second.HasTestedFactors,
            Tested = slack > 0 && first.WithoutSlack(firstLoss) is { } testedFirst && second.WithoutSlack(secondLoss) is { } testedSecond
                ? Combine(operation, symbol, testedFirst, testedSecond)
                : null
        };
    }

    /// <summary>Multiplies two indexes and tests both, because an unknown factor could hide an overflow: it can be zero or very large.</summary>
    private static WideIndex? Multiply(WideIndex left, WideIndex right)
    {
        var first = left.Slack > 0 ? left.Tested : left;
        var second = right.Slack > 0 ? right.Tested : right;
        if (first is null || second is null
            || ValueRange.Apply(Vela.Core.Lexing.TokenKind.Star, first.Range.Intersect(ValueRange.Int), second.Range.Intersect(ValueRange.Int)) is not { } range)
        {
            return null;
        }

        return new WideIndex($"VelaElements.Multiply({first.Code}, {second.Code})", range, range.IsInside(ValueRange.Int) ? null : 0, Far: 1)
        {
            HasTestedFactors = true
        };
    }

    /// <summary>Tells whether a product with another operand leaves the number that replaces an overflow in 64 bits, and not smaller.</summary>
    private bool CanMultiplyBy(WideIndex factor) =>
        !factor.IsFar && factor.Slack is null && factor.Range.Min >= 1 && factor.Range.Max <= MaximumFactor / Far;

    /// <summary>Tells whether this operand could bring back another one that was replaced.</summary>
    private bool CanReach(WideIndex other) => other.IsFar && (IsFar || !Range.IsInside(_reach));

    /// <summary>Returns the operand as the operation can use it, or null when nothing would reveal its overflow.</summary>
    private static WideIndex? Prepare(Vela.Core.Lexing.TokenKind operation, WideIndex operand, WideIndex other, bool isLeft)
    {
        if (StaysOutside(operation, operand, other, isLeft))
        {
            return operand;
        }

        // Twice a number just below 2^31 is larger than any Int, so that product needs no more tests.
        var isRevealed = operation == Vela.Core.Lexing.TokenKind.Star && other is { Slack: null, IsFar: false, Range.Min: >= 2 };
        if (operand.Slack > 0 && !isRevealed)
        {
            return operand.Tested is { } tested ? Prepare(operation, tested, other, isLeft) : null;
        }

        return operand.Replaced();
    }

    /// <summary>Tells whether an operand that has overflowed gives a result that is still larger than any index.</summary>
    private static bool StaysOutside(Vela.Core.Lexing.TokenKind operation, WideIndex operand, WideIndex other, bool isLeft)
    {
        // A long sum could bring back the number that replaces an overflow, and a product could take it out of the 64 bits.
        if (operand.IsFar && (!operand.Range.IsInside(_reach) || (operation == Vela.Core.Lexing.TokenKind.Star && !operand.CanMultiplyBy(other))))
        {
            return false;
        }

        return operand.Slack is not { } slack || (operand.Range.Min >= int.MinValue && operation switch
        {
            Vela.Core.Lexing.TokenKind.Plus => Loss(operation, other) <= UnusedIndexes - slack,
            Vela.Core.Lexing.TokenKind.Minus => isLeft && other.Slack is null && !other.IsFar && other.Range.Min >= 0 && Loss(operation, other) <= UnusedIndexes - slack,
            Vela.Core.Lexing.TokenKind.Star => operand.Range.Min >= 0 && other.Range.Min >= 1,
            _ => false
        });
    }

    /// <summary>Returns how much an operation with another operand can take from an index.</summary>
    private static Int128 Loss(Vela.Core.Lexing.TokenKind operation, WideIndex other) => operation switch
    {
        Vela.Core.Lexing.TokenKind.Plus => Int128.Max(0, -(Int128)other.Range.Min),
        Vela.Core.Lexing.TokenKind.Minus => Int128.Max(0, other.Range.Max),
        _ => 0
    };

    /// <summary>Returns the index that tells an overflow from any valid number, also after an operation that takes <paramref name="loss"/> from it.</summary>
    private WideIndex? WithoutSlack(Int128 loss)
    {
        var tested = Slack > 0 ? Tested : this;
        return loss > 0 && tested is { Slack: 0 } ? tested.Replaced() : tested;
    }

    private WideIndex Replaced() => new($"VelaElements.Exact({Code})", Range.Intersect(ValueRange.Int), null, Far: 1) { HasTestedFactors = HasTestedFactors };
}
