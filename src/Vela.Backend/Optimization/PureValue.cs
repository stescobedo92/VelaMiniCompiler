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

    /// <summary>Creates the value of an operation, with everything its operands need.</summary>
    internal static PureValue Combine(string code, PureValue left, PureValue right, int checks = 0, bool isVerifiable = false, bool mayBeMissing = false, IReadOnlyList<string>? carries = null) => new(code)
    {
        Carries = carries ?? Join(left.Carries, right.Carries),
        IsVerifiable = isVerifiable,
        MayBeMissing = mayBeMissing,
        Checks = left.Checks + right.Checks + checks,
        Steps = Join(left.Steps, right.Steps),
        Reads = Join(left.Reads, right.Reads),
        Kept = Join(left.Kept, right.Kept)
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
        Kept = operand.Kept
    };

    /// <summary>Gives the value a name, under which it is tested.</summary>
    internal PureValue AsStep(string name, string type) => new(name)
    {
        Checks = Checks,
        Steps = [.. Steps, new PureStep(name, type, Code, Carries)],
        Reads = Reads,
        Kept = Kept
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
/// <param name="IsFar">Whether an operand that overflowed was replaced by a number that no Int brings back.</param>
internal sealed record WideIndex(string Code, ValueRange Range, int? Slack, bool IsFar = false)
{
    // No array of .NET has an element at this distance of 2^31 or nearer.
    private const int UnusedIndexes = 56;

    // The number that replaces an overflow is 2^40, so its product with this factor still fits in 64 bits.
    private const int MaximumFactor = 1 << 22;

    /// <summary>Returns the code of the Int that an index with a name has, which uses the name any number of times.</summary>
    /// <param name="checkedCode">The code that computes the Int with a check in each operation, for an index outside any collection.</param>
    internal static string Exact(string name, string checkedCode) =>
        $"((ulong){name} < {(1L << 31) - UnusedIndexes}UL ? (int){name} : {checkedCode})";

    /// <summary>Combines two indexes, or returns null when an overflow could end in a valid index.</summary>
    internal static WideIndex? Combine(Vela.Core.Lexing.TokenKind operation, string symbol, WideIndex left, WideIndex right)
    {
        left = StaysOutside(operation, left, right, isLeft: true) ? left : left.Replaced();
        right = StaysOutside(operation, right, left, isLeft: false) ? right : right.Replaced();
        if (left.CanReach(right) || right.CanReach(left)
            || (operation == Vela.Core.Lexing.TokenKind.Star && ((left.IsFar && !right.IsSmallFactor) || (right.IsFar && !left.IsSmallFactor)))
            || ValueRange.Apply(operation, left.Range, right.Range) is not { } range)
        {
            return null;
        }

        var slack = left.Slack is null || right.Slack is null ? left.Slack ?? right.Slack : Math.Max(left.Slack.Value, right.Slack.Value);
        if (slack is not null && operation == Vela.Core.Lexing.TokenKind.Minus)
        {
            slack += (int)right.Range.Max;
        }

        if (!range.IsInside(ValueRange.Int))
        {
            slack ??= 0;
        }

        return new WideIndex($"({left.Code} {symbol} {right.Code})", range, slack, left.IsFar || right.IsFar);
    }

    private bool IsSmallFactor => Slack is null && Range.Min >= 1 && Range.Max <= MaximumFactor;

    /// <summary>
    /// Tells whether this operand can be so large that it brings back another one that was replaced. An Int cannot, but
    /// another replaced operand can, and so can a product that has overflowed.
    /// </summary>
    private bool CanReach(WideIndex other) => other.IsFar && (IsFar || Slack is not null);

    /// <summary>Tells whether an operand that has overflowed gives a result that is still larger than any index.</summary>
    private static bool StaysOutside(Vela.Core.Lexing.TokenKind operation, WideIndex operand, WideIndex other, bool isLeft)
    {
        // Two factors could take the number that replaced an overflow out of the 64 bits, so each product replaces it again.
        if (operand.IsFar && operation == Vela.Core.Lexing.TokenKind.Star)
        {
            return false;
        }

        return operand.Slack is not { } slack || (operand.Range.Min >= int.MinValue && operation switch
        {
            Vela.Core.Lexing.TokenKind.Plus => other.Range.Min >= 0,
            Vela.Core.Lexing.TokenKind.Minus => isLeft && other.Slack is null && !other.IsFar && other.Range.Min >= 0 && other.Range.Max <= UnusedIndexes - slack,
            Vela.Core.Lexing.TokenKind.Star => operand.Range.Min >= 0 && other.Range.Min >= 1,
            _ => false
        });
    }

    // An operation before the last one can have overflowed and be back below 2^31, but not further than the slack.
    private WideIndex Replaced() => new($"VelaElements.Exact({Code}{(Slack > 0 ? $", {Slack}" : string.Empty)})", Range.Intersect(ValueRange.Int), null, IsFar: true);
}
