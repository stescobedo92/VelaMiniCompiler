using System.Globalization;
using Vela.Core.Lexing;

namespace Vela.Backend.Optimization;

/// <summary>
/// An index that changes by the same amount each time that a variable of a loop grows by one, such as
/// <c>row * width + column</c>. It is made of Ints with <c>+</c>, <c>-</c> and <c>*</c>, and the variable is never multiplied
/// by itself.
/// </summary>
/// <remarks>
/// <para>
/// The value of every operation goes in one direction from the lowest value of the variable to the highest one. If the results
/// of both fit in an Int, the ones between them do too, and the same is true of the limits of an array.
/// </para>
/// <para>
/// The program computes both values with 64 bits. An operation can only multiply or add numbers that fit in an Int, so its
/// result is exact. Where nothing proves that an operand fits, the program tests it.
/// </para>
/// </remarks>
internal sealed class LinearIndex
{
    // No array of .NET is longer, so no index that exists is larger.
    private static readonly ValueRange Element = new(0, 0x7FFF_FFC7 - 1);

    // A name can have another index inside, and that one another, so the code could double with each name.
    private const int MaximumLength = 400;

    private readonly TokenKind _operation;
    private readonly LinearIndex? _left;
    private readonly LinearIndex? _right;
    private readonly bool _testsLeft;
    private readonly bool _testsRight;
    private readonly string? _code;

    // About how many characters the code has.
    private readonly int _length;

    private LinearIndex(string? code, string? variable, ValueRange range, IndexTerms @fixed, IndexTerms slope)
    {
        _code = code;
        Variable = variable;
        Range = range;
        VariableRange = range;
        Fixed = @fixed;
        Slope = slope;
        _length = code?.Length ?? 0;
    }

    private LinearIndex(TokenKind operation, LinearIndex left, LinearIndex right, ValueRange range, bool testsLeft, bool testsRight, IndexTerms @fixed, IndexTerms slope)
        : this(null, left.Variable ?? right.Variable, range, @fixed, slope)
    {
        (_operation, _left, _right, _testsLeft, _testsRight) = (operation, left, right, testsLeft, testsRight);
        VariableRange = left.Variable is null ? right.VariableRange : left.VariableRange;
        _length = left._length + right._length + 1;
    }

    /// <summary>Gets the name of the variable that the operations use, or null when they use none.</summary>
    internal string? Variable { get; }

    /// <summary>Gets the values that the variable can have.</summary>
    internal ValueRange VariableRange { get; }

    /// <summary>Gets what the index adds to the part that changes.</summary>
    internal IndexTerms Fixed { get; }

    /// <summary>Gets how much the index changes when the variable grows by one.</summary>
    internal IndexTerms Slope { get; }

    /// <summary>
    /// Gets the values that the index can have for any value of the variable when it is computed with 64 bits and the tests of its
    /// operands have passed.
    /// </summary>
    internal ValueRange Range { get; }

    /// <summary>Creates a variable that changes in the loop.</summary>
    internal static LinearIndex OfVariable(string name, ValueRange range) => new(null, name, range.Intersect(ValueRange.Int), IndexTerms.Zero, IndexTerms.Of(1));

    internal static LinearIndex OfNumber(int value) => new(Literal(value), null, ValueRange.Of(value), IndexTerms.Of(value), IndexTerms.Zero);

    /// <summary>Creates an Int that does not change in the loop.</summary>
    /// <param name="code">C# code that cannot fail and changes nothing.</param>
    internal static LinearIndex OfName(string code, ValueRange range) => new(IndexTerms.Wide(code), null, range.Intersect(ValueRange.Int), IndexTerms.Of(code), IndexTerms.Zero);

    /// <summary>
    /// Returns the result of an operation, or null when it does not change by the same amount each time that one variable does, or
    /// when its code is too long.
    /// </summary>
    internal static LinearIndex? Combine(TokenKind operation, LinearIndex left, LinearIndex right)
    {
        if ((left.Variable is not null && right.Variable is not null && left.Variable != right.Variable) || left._length + right._length >= MaximumLength)
        {
            return null;
        }

        var (slope, value) = operation switch
        {
            TokenKind.Plus => (IndexTerms.Add(left.Slope, right.Slope, 1), IndexTerms.Add(left.Fixed, right.Fixed, 1)),
            TokenKind.Minus => (IndexTerms.Add(left.Slope, right.Slope, -1), IndexTerms.Add(left.Fixed, right.Fixed, -1)),
            TokenKind.Star when left.Slope.IsZero => (IndexTerms.Multiply(left.Fixed, right.Slope), IndexTerms.Multiply(left.Fixed, right.Fixed)),
            TokenKind.Star when right.Slope.IsZero => (IndexTerms.Multiply(left.Slope, right.Fixed), IndexTerms.Multiply(left.Fixed, right.Fixed)),
            _ => (null, null)
        };
        if (slope is null || value is null)
        {
            return null;
        }

        // Not every index with the same value for any name is a number: in "m * m - m * m" the product can overflow.
        if (left is { _left: null, Constant: { } first } && right is { _left: null, Constant: { } second })
        {
            // C# does not compile a constant that overflows. The program fails when it computes this one.
            return ValueRange.Apply(operation, ValueRange.Of(first), ValueRange.Of(second)) is { } number && number.IsInside(ValueRange.Int) ? OfNumber((int)number.Min) : null;
        }

        // A product of two Ints and a sum with it fit in 64 bits, but not every sum of products does. Its operands have to be Ints.
        var range = ValueRange.Apply(operation, left.Range, right.Range);
        var testsLeft = range is null && !left.Range.IsInside(ValueRange.Int);
        var testsRight = range is null && !right.Range.IsInside(ValueRange.Int);
        range ??= ValueRange.Apply(operation, left.Range.Intersect(ValueRange.Int), right.Range.Intersect(ValueRange.Int));
        return range is { } reached ? new LinearIndex(operation, left, right, reached, testsLeft, testsRight, value, slope) : null;
    }

    private long? Constant => Variable is null ? Fixed.Constant : null;

    /// <summary>Returns the code that computes the index with 64 bits.</summary>
    /// <param name="variable">The code of the variable, which is a Long.</param>
    internal string Code(string variable) => _left is null || _right is null ? _code ?? variable
        : $"({_left.Code(variable)} {Symbol} {_right.Code(variable)})";

    /// <summary>
    /// Adds the tests that show that no operation of the index overflows for a value of the variable, for which the index is
    /// the one of an element. They do not include the test of the index itself.
    /// </summary>
    internal void AddElementTests(string variable, List<string> tests) => AddTests(variable, Element, tests);

    /// <summary>Adds the tests that show that the index and all its operations fit in an Int for a value of the variable.</summary>
    internal void AddNumberTests(string variable, List<string> tests)
    {
        if (!Range.IsInside(ValueRange.Int))
        {
            AddTest(variable, tests);
        }

        AddTests(variable, Range.Intersect(ValueRange.Int), tests);
    }

    /// <param name="known">The values that the result has when the other tests pass.</param>
    private void AddTests(string variable, ValueRange known, List<string> tests)
    {
        if (_left is null || _right is null)
        {
            return;
        }

        // What an operand adds can only be so far from the result.
        var (left, right) = _operation switch
        {
            TokenKind.Plus => (ValueRange.Apply(TokenKind.Minus, known, _right.Range), ValueRange.Apply(TokenKind.Minus, known, _left.Range)),
            TokenKind.Minus => (ValueRange.Apply(TokenKind.Plus, known, _right.Range), ValueRange.Apply(TokenKind.Minus, _left.Range, known)),
            _ => (null, null)
        };
        AddOperandTests(_left, left, _testsLeft, variable, tests);
        AddOperandTests(_right, right, _testsRight, variable, tests);
    }

    private static void AddOperandTests(LinearIndex operand, ValueRange? known, bool isTested, string variable, List<string> tests)
    {
        var range = known is { } reached ? operand.Range.Intersect(reached) : operand.Range;
        if (isTested || !range.IsInside(ValueRange.Int))
        {
            operand.AddTest(variable, tests);
        }

        operand.AddTests(variable, range.Intersect(ValueRange.Int), tests);
    }

    private void AddTest(string variable, List<string> tests)
    {
        var test = $"VelaLoops.IsInt({Code(variable)})";
        if (!tests.Contains(test))
        {
            tests.Add(test);
        }
    }

    private string Symbol => _operation switch
    {
        TokenKind.Plus => "+",
        TokenKind.Minus => "-",
        _ => "*"
    };

    internal static string Literal(long value) => value < 0
        ? $"({value.ToString(CultureInfo.InvariantCulture)}L)"
        : value.ToString(CultureInfo.InvariantCulture) + "L";
}

/// <summary>A sum of products of names, whose order does not matter: <c>(row - 1) * width</c> is <c>row * width - width</c>.</summary>
internal sealed class IndexTerms
{
    // Generated code has no line breaks inside an expression.
    private const char Separator = '\n';

    // A product of sums has all the products of their parts.
    private const int MaximumProducts = 16;

    // How many times the sum has each product. The names of a product are in order, and the number has none.
    private readonly SortedDictionary<string, long> _products;

    private IndexTerms(SortedDictionary<string, long> products) => _products = products;

    internal static IndexTerms Zero { get; } = new(new(StringComparer.Ordinal));

    internal bool IsZero => _products.Count == 0;

    /// <summary>Gets the number that the sum is, or null when it has names.</summary>
    internal long? Constant => _products.Count == 0 ? 0 : _products.Count == 1 && _products.TryGetValue(string.Empty, out var number) ? number : null;

    /// <summary>Gets the number that the sum adds to its names.</summary>
    internal long Offset => _products.GetValueOrDefault(string.Empty);

    /// <summary>Whether two sums always have the same value.</summary>
    internal bool IsSame(IndexTerms other) => Offset == other.Offset && IsNear(other);

    /// <summary>Whether two sums only differ in the number that they add.</summary>
    internal bool IsNear(IndexTerms other) => Named.SequenceEqual(other.Named);

    private IEnumerable<KeyValuePair<string, long>> Named => _products.Where(static product => product.Key.Length > 0);

    /// <summary>Whether the sum is only an Int with a name, plus a number.</summary>
    internal bool IsName => Named.ToArray() is [{ Value: 1 } name] && !name.Key.Contains(Separator);

    /// <summary>Gets the C# code of the sum, which wraps around 64 bits.</summary>
    internal string Code => Offset == 0 && !IsZero ? NamesCode : Constant is { } number ? LinearIndex.Literal(number) : $"{LinearIndex.Literal(Offset)} + {NamesCode}";

    /// <summary>Gets the C# code of the sum without the number that it adds to its names.</summary>
    internal string NamesCode => string.Join(" + ", Named.Select(static product =>
        (product.Value == 1 ? string.Empty : LinearIndex.Literal(product.Value) + " * ") + string.Join(" * ", product.Key.Split(Separator).Select(Wide))));

    internal static IndexTerms Of(long number) => number == 0 ? Zero : new(new(StringComparer.Ordinal) { [string.Empty] = number });

    internal static IndexTerms Of(string name) => new(new(StringComparer.Ordinal) { [name] = 1 });

    /// <summary>Returns the code of an Int with 64 bits.</summary>
    internal static string Wide(string code) => $"(long){code}";

    /// <summary>Returns the first sum plus the second one a number of times, or null when a number does not fit in 64 bits or the sum is too long.</summary>
    internal static IndexTerms? Add(IndexTerms left, IndexTerms right, long times)
    {
        var products = new SortedDictionary<string, long>(left._products, StringComparer.Ordinal);
        foreach (var (names, count) in right._products)
        {
            if (!TryAdd(products, names, (Int128)count * times))
            {
                return null;
            }
        }

        return products.Count > MaximumProducts ? null : new IndexTerms(products);
    }

    internal static IndexTerms? Multiply(IndexTerms left, IndexTerms right)
    {
        var products = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (first, firstCount) in left._products)
        {
            foreach (var (second, secondCount) in right._products)
            {
                var names = first.Length == 0 ? second : second.Length == 0 ? first
                    : string.Join(Separator, first.Split(Separator).Concat(second.Split(Separator)).Order(StringComparer.Ordinal));
                if (!TryAdd(products, names, (Int128)firstCount * secondCount))
                {
                    return null;
                }
            }
        }

        return products.Count > MaximumProducts ? null : new IndexTerms(products);
    }

    private static bool TryAdd(SortedDictionary<string, long> products, string names, Int128 count)
    {
        var sum = products.GetValueOrDefault(names) + count;
        if (sum < long.MinValue || sum > long.MaxValue)
        {
            return false;
        }

        if (sum == 0)
        {
            _ = products.Remove(names);
        }
        else
        {
            products[names] = (long)sum;
        }

        return true;
    }
}
