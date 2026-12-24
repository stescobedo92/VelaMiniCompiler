using System.Runtime.Intrinsics;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The functions of <c>vela.core.simd</c>, compared with the same calculation for one number at a time.</summary>
public sealed class SimdTests
{
    private const string Line = "test:1";

    private static readonly double[] Special = [0, -0.0, 1, -2.5, 1e300, -1e300, 5e-324, double.MaxValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN];

    // Around one vector and around the four that a sum does at the same time.
    private static readonly int[] Sizes = [0, 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 19, 20, 31, 32, 33, 100, 1003];

    private readonly Random _random = new(20261224);

    private static bool IsFinite(double value) => double.IsFinite(value);

    [Fact]
    public void AnOperationNeverLosesANumberThatIsNotFinite()
    {
        (Func<VelaDouble4, VelaDouble4, VelaDouble4> Four, Func<double, double, double> One)[] operations =
        [
            (static (a, b) => a + b, static (a, b) => a + b),
            (static (a, b) => a - b, static (a, b) => a - b),
            (static (a, b) => a * b, static (a, b) => a * b),
            (static (a, b) => a / b, static (a, b) => a / b),
            (static (a, _) => -a, static (a, _) => -a),
            (VelaSimd.Min, Math.Min),
            (VelaSimd.Max, Math.Max),
            (static (a, _) => VelaSimd.Abs(a), static (a, _) => Math.Abs(a)),
            (static (a, _) => VelaSimd.Sqrt(a), static (a, _) => Math.Sqrt(a)),
            (static (a, _) => VelaSimd.Floor(a), static (a, _) => Math.Floor(a))
        ];
        foreach (var (index, (four, one)) in operations.Index())
        {
            var isBinary = index is not (4 or 7 or 8 or 9);
            foreach (var left in Special)
            {
                foreach (var right in Special)
                {
                    var found = four(VelaSimd.Of(1, left, 2, left), VelaSimd.Of(1, right, right, 2)).ValuesForTest(1);
                    var expected = one(left, right);
                    if (!IsFinite(left) || (isBinary && !IsFinite(right)) || !IsFinite(expected))
                    {
                        Assert.False(IsFinite(found), $"Operation {index} with {left} and {right} gives {found}.");
                    }
                    else
                    {
                        // The sign of a zero is the only thing that can be different.
                        Assert.True(found == expected, $"Operation {index} with {left} and {right} gives {found} and not {expected}.");
                    }
                }
            }
        }
    }

    [Fact]
    public void ANumberThatIsNotFiniteFailsWhenItLeaves()
    {
        var array = Array(8);
        foreach (var value in new[] { double.PositiveInfinity, double.NegativeInfinity, double.NaN })
        {
            for (var position = 0; position < 4; position++)
            {
                var numbers = VelaSimd.Of(position == 0 ? value : 1, position == 1 ? value : 2, position == 2 ? value : 3, position == 3 ? value : 4);
                Assert.Contains("'write of", Assert.Throws<VelaArithmeticException>(() => VelaSimd.Write(array, 2, numbers, Line)).Message, StringComparison.Ordinal);
                Assert.Contains("'sum of", Assert.Throws<VelaArithmeticException>(() => VelaSimd.Sum(numbers, Line)).Message, StringComparison.Ordinal);
                Assert.Contains("'dot of", Assert.Throws<VelaArithmeticException>(() => VelaSimd.Dot(numbers, VelaSimd.Repeat(1), Line)).Message, StringComparison.Ordinal);
                Assert.Contains("'get of", Assert.Throws<VelaArithmeticException>(() => VelaSimd.Get(numbers, position, Line)).Message, StringComparison.Ordinal);
                Assert.Equal((position + 1) % 4 + 1, VelaSimd.Get(numbers, (position + 1) % 4, Line));
            }
        }

        Assert.Equal(Enumerable.Range(0, 8).Select(static index => (double)index), array.Items.ToArray());
    }

    [Fact]
    public void ReadsAndWritesStayInsideTheCollection()
    {
        foreach (var size in new[] { 0, 1, 3, 4, 5, 9 })
        {
            var array = Array(size);
            var list = List(size);
            foreach (var start in new[] { int.MinValue, -4, -1, 0, 1, 2, 5, 6, size - 4, size - 3, size, int.MaxValue - 3, int.MaxValue })
            {
                if (start >= 0 && start <= size - 4)
                {
                    Assert.Equal(VelaSimd.Of(array.Items[start], array.Items[start + 1], array.Items[start + 2], array.Items[start + 3]), VelaSimd.Read(array, start, Line));
                    Assert.Equal(VelaSimd.Read(array, start, Line), VelaSimd.Read(list, start, Line));
                    continue;
                }

                var expected = start < 0 ? start : Math.Max(start, size);
                Assert.Equal(expected, Assert.Throws<VelaIndexOutOfRangeException>(() => VelaSimd.Read(array, start, Line)).Index);
                Assert.Equal(expected, Assert.Throws<VelaIndexOutOfRangeException>(() => VelaSimd.Read(list, start, Line)).Index);
                Assert.Equal(expected, Assert.Throws<VelaIndexOutOfRangeException>(() => VelaSimd.Write(array, start, VelaSimd.Repeat(1), Line)).Index);
                Assert.Equal(expected, Assert.Throws<VelaIndexOutOfRangeException>(() => VelaSimd.Write(list, start, VelaSimd.Repeat(1), Line)).Index);
            }
        }

        var changed = List(6);
        VelaSimd.Write(changed, 1, VelaSimd.Of(9, 8, 7, 6), Line);
        Assert.Equal([0, 9, 8, 7, 6, 5], changed.Items.ToArray());
        Assert.Throws<VelaIndexOutOfRangeException>(static () => VelaSimd.Get(VelaSimd.Repeat(1), 4, Line));
        Assert.Throws<VelaIndexOutOfRangeException>(static () => VelaSimd.Get(VelaSimd.Repeat(1), -1, Line));
    }

    [Fact]
    public void TheOrderOfASumDoesNotDependOnTheProcessor()
    {
        foreach (var size in Sizes)
        {
            var (left, right) = (Numbers(size), Numbers(size));
            Assert.Equal(InFourGroups(size, index => left.Items[index]), VelaSimd.Sum(left, Line));
            Assert.Equal(InFourGroups(size, index => left.Items[index] * right.Items[index]), VelaSimd.Dot(left, right, Line));
            var (list, other) = (List(size), List(size));
            Assert.Equal(size * (size - 1) / 2.0, VelaSimd.Sum(list, Line));
            Assert.Equal(Enumerable.Range(0, size).Sum(static index => (double)index * index), VelaSimd.Dot(list, other, Line));
        }

        Assert.Throws<VelaIoException>(static () => VelaSimd.Dot(Array(3), Array(4), Line));
        var large = Array(5);
        large.Items.Fill(double.MaxValue);
        Assert.Throws<VelaArithmeticException>(() => VelaSimd.Sum(large, Line));
        Assert.Throws<VelaArithmeticException>(() => VelaSimd.Dot(large, large, Line));
    }

    [Fact]
    public void TheSmallestAndTheLargestCanBeAnywhere()
    {
        Assert.True(VelaSimd.Smallest(Array(0)).IsNone);
        Assert.True(VelaSimd.Largest(List(0)).IsNone);
        foreach (var size in Sizes.Where(static size => size is > 0 and < 50))
        {
            for (var position = 0; position < size; position++)
            {
                var (array, list) = (Array(size), List(size));
                (array.Items[position], list.Items[position]) = (-7, 1e9);
                Assert.Equal(-7, VelaSimd.Smallest(array).Value);
                Assert.Equal(1e9, VelaSimd.Largest(list).Value);
            }
        }

        // The answer is the same in the processors that choose between 0 and -0 in another way.
        var zeros = Array(8);
        zeros.Items.Fill(-0.0);
        Assert.False(double.IsNegative(VelaSimd.Smallest(zeros).Value));
        Assert.False(double.IsNegative(VelaSimd.Largest(zeros).Value));
    }

    [Fact]
    public void ComparisonsGiveOneAnswerForEachNumber()
    {
        for (var round = 0; round < 200; round++)
        {
            var (left, right) = (Pick(), Pick());
            Check(VelaSimd.Less(left, right), static (a, b) => a < b);
            Check(VelaSimd.LessOrEqual(left, right), static (a, b) => a <= b);
            Check(VelaSimd.Equal(left, right), static (a, b) => a == b);
            Check(!VelaSimd.Less(left, right), static (a, b) => !(a < b));
            Check(VelaSimd.Less(left, right) | VelaSimd.Equal(left, right), static (a, b) => a < b || a == b);
            Check(VelaSimd.LessOrEqual(left, right) & !VelaSimd.Equal(left, right), static (a, b) => a <= b && a != b);

            void Check(VelaMask4 mask, Func<double, double, bool> one)
            {
                var expected = Enumerable.Range(0, 4).Select(index => one(left.ValuesForTest(index), right.ValuesForTest(index))).ToArray();
                Assert.Equal($"Mask4({string.Join(", ", expected)})", mask.ToString());
                Assert.Equal(expected.Any(static answer => answer), VelaSimd.Any(mask));
                Assert.Equal(expected.All(static answer => answer), VelaSimd.All(mask));
                Assert.Equal(expected.Count(static answer => answer), VelaSimd.CountTrue(mask));
                var chosen = VelaSimd.Select(mask, left, right);
                Assert.All(expected.Index(), item => Assert.Equal((item.Item ? left : right).ValuesForTest(item.Index), chosen.ValuesForTest(item.Index)));
            }
        }
    }

    private static double InFourGroups(int size, Func<int, double> item)
    {
        var groups = new double[16];
        var index = 0;
        for (; index <= size - 16; index += 16)
        {
            for (var lane = 0; lane < 16; lane++)
            {
                groups[lane] += item(index + lane);
            }
        }

        for (; index <= size - 4; index += 4)
        {
            for (var lane = 0; lane < 4; lane++)
            {
                groups[lane] += item(index + lane);
            }
        }

        var four = Enumerable.Range(0, 4).Select(lane => groups[lane] + groups[lane + 4] + (groups[lane + 8] + groups[lane + 12])).ToArray();
        var total = four[0] + four[2] + (four[1] + four[3]);
        for (; index < size; index++)
        {
            total += item(index);
        }

        return total;
    }

    private VelaDouble4 Pick() => VelaSimd.Of(One(), One(), One(), One());

    private double One() => _random.Next(3) == 0 ? Special[_random.Next(Special.Length)] : _random.Next(4);

    private VelaArray<double> Numbers(int size)
    {
        var array = Array(size);
        foreach (ref var item in array.Items)
        {
            item = (_random.NextDouble() - 0.5) * Math.Pow(10, _random.Next(-8, 9));
        }

        return array;
    }

    private static VelaArray<double> Array(int size)
    {
        var array = new VelaArray<double>(size);
        for (var index = 0; index < size; index++)
        {
            array.Items[index] = index;
        }

        return array;
    }

    private static VelaVector<double> List(int size)
    {
        var list = new VelaVector<double>();
        for (var index = 0; index < size; index++)
        {
            list.Append(index);
        }

        return list;
    }
}

internal static class SimdTestValues
{
    /// <summary>Reads a number without the check of <c>simd.get</c>.</summary>
    public static double ValuesForTest(this VelaDouble4 value, int position) => value.Values.GetElement(position);
}
