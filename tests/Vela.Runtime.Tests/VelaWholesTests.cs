using System.Runtime.Intrinsics;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class VelaWholesTests
{
    private readonly struct Same : IVelaWholes
    {
        public static long Limit => 1023;

        public static long LeastResult => 0;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct Signed : IVelaWholes
    {
        public static long Limit => 1023;

        public static bool IsSigned => true;

        public static long LeastResult => -1024;

        public static long GreatestResult => 1023;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct EachInt : IVelaWholes
    {
        public static long Limit => int.MaxValue;

        public static bool IsSigned => true;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct Large : IVelaWholes
    {
        public static long Limit => 1023;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument - VelaWholes.Both(1L << 55);
    }

    private readonly struct Other : IVelaWholes;

    private readonly struct Counted : IVelaWholes
    {
        [ThreadStatic]
        public static int Calls;

        public static long Limit => 1023;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument)
        {
            Calls++;
            return argument;
        }
    }

    [Fact]
    public void ADivisionByAConstantIsExact()
    {
        var random = new Random(14);
        foreach (var divisor in new long[] { 1, 2, 3, 5, 7, 10, 64, 641, 1000, 65535, 65537, 1000003, 1073741823, 1073741825, int.MaxValue - 1, int.MaxValue })
        {
            // The same numbers that the compiler writes.
            var shift = 31 + (64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)(divisor - 1)));
            var factor = (long)(((UInt128)1 << shift) / (ulong)divisor) + 1;
            for (var index = 0; index < 20000; index++)
            {
                var multiple = random.NextInt64(int.MaxValue / divisor + 1) * divisor;
                var value = index switch { 0 => 0, 1 => int.MaxValue, _ when index % 3 == 0 => Math.Max(0, multiple - 1), _ when index % 3 == 1 => multiple, _ => random.NextInt64(1L << 31) };
                var numbers = Vector128.Create(value, int.MaxValue - value);
                Assert.Equal(Vector128.Create(value / divisor, (int.MaxValue - value) / divisor), VelaWholes.Quotient(numbers, factor, shift));
                Assert.Equal(Vector128.Create(value % divisor, (int.MaxValue - value) % divisor), VelaWholes.Remainder(numbers, divisor, factor, shift));
            }
        }
    }

    [Fact]
    public void AThreadHasOnePlaceForTheValuesOfALoop()
    {
        double[]? before = null;
        foreach (var count in new[] { 1, 200, 256, 257, 4096, 3 })
        {
            var values = VelaBatch.Saved<double>(count);
            Assert.True(values.Length >= count);
            VelaBatch.Release(values);
            Assert.Same(values, VelaBatch.Saved<double>(1));
            Assert.True(before is null || values.Length >= before.Length);
            before = values;
        }

        // Many values come from the places that all the threads share, and the thread does not keep them.
        var many = VelaBatch.Saved<double>(5000);
        Assert.True(many.Length >= 5000);
        VelaBatch.Release(many);
        Assert.Same(before, VelaBatch.Saved<double>(4096));
    }

    [Fact]
    public void AProductHasTheSignOfItsFactors()
    {
        Assert.Equal(Vector128.Create(-6L, (long)int.MinValue * int.MinValue), VelaWholes.Multiply(Vector128.Create(2L, int.MinValue), Vector128.Create(-3L, int.MinValue)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    [InlineData(15, 0)]
    [InlineData(16, 16)]
    [InlineData(19, 16)]
    [InlineData(20, 20)]
    [InlineData(63, 60)]
    [InlineData(64, 64)]
    [InlineData(67, 64)]
    [InlineData(68, 68)]
    [InlineData(127, 124)]
    [InlineData(300, 300)]
    public void OnlyTheLastElementsAreLeft(int count, int expected)
    {
        var values = Enumerable.Range(0, count).ToArray();
        var total = 5L;
        var done = VelaWholes.Add(ref total, values.AsSpan(), default(Same), isInt: true);
        Assert.Equal(expected, done);
        Assert.Equal(expected > 0, VelaWholes.IsLong(count));
        Assert.Equal(5 + values.Take(done).Sum(), total);
        total = 5;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Other), isInt: false));
        Assert.Equal(5, total);
    }

    [Fact]
    public void ABatchWithAnotherArgumentIsLeft()
    {
        CheckAnotherArgument<Same>(-1, 1024, long.MinValue, long.MaxValue, int.MinValue, int.MaxValue, 1L << 32);
        CheckAnotherArgument<Signed>(-1025, 1024, long.MinValue, long.MaxValue, int.MinValue, int.MaxValue, 1L << 32, -1L << 32);
    }

    private static void CheckAnotherArgument<TFunction>(params long[] others)
        where TFunction : struct, IVelaWholes
    {
        foreach (var length in new[] { 16, 39, 64, 215 })
        {
            foreach (var special in others)
            {
                for (var place = 0; place < length; place++)
                {
                    var values = new long[length];
                    values.AsSpan().Fill(2);
                    values[place] = special;

                    // The normal loop starts at the batch with the element or, after the last batch, at its group of four.
                    var grouped = length / 4 * 4;
                    var expected = place >= grouped ? grouped : place < length / 64 * 64 ? place / 64 * 64 : place / 4 * 4;
                    var total = 0L;
                    var done = VelaWholes.Add(ref total, values.AsSpan(), default(TFunction), isInt: false);
                    Assert.Equal(expected, done);
                    Assert.Equal(done * 2, total);
                    if ((int)special == special)
                    {
                        total = 0;
                        Assert.Equal(expected, VelaWholes.Add(ref total, Array.ConvertAll(values, static value => (int)value).AsSpan(), default(TFunction), isInt: true));
                        Assert.Equal(done * 2, total);
                    }
                }
            }
        }
    }

    [Fact]
    public void ASumOfBothSignsIsTheOneOfTheNormalLoop()
    {
        var random = new Random(44);
        var margin = 64 * 1024;
        foreach (var length in new[] { 16, 21, 63, 64, 90, 300 })
        {
            foreach (var start in new long[] { 0, 1L << 30, int.MaxValue - margin, int.MaxValue - 40000, int.MaxValue, -5, int.MinValue + margin, int.MinValue + 40000, int.MinValue })
            {
                for (var round = 0; round < 50; round++)
                {
                    var values = new long[length];
                    for (var index = 0; index < length; index++)
                    {
                        values[index] = random.Next(-1024, 1024);
                    }

                    // Only a sum that is far from the limits of an Int cannot leave it in the middle of a batch.
                    var total = start;
                    var done = VelaWholes.Add(ref total, Array.ConvertAll(values, static value => (int)value).AsSpan(), default(Signed), isInt: true);
                    var sum = start;
                    for (var index = 0; index < done; index++)
                    {
                        sum = checked((int)(sum + values[index]));
                    }

                    Assert.Equal(sum, total);
                    Assert.True(done == length / 4 * 4 || Math.Abs(sum) > int.MaxValue - (3 * margin));

                    // The same elements cannot take a Long out of its limits.
                    total = start;
                    Assert.Equal(length / 4 * 4, VelaWholes.Add(ref total, values.AsSpan(), default(Signed), isInt: false));
                    Assert.Equal(start + values.Take(length / 4 * 4).Sum(), total);
                }
            }
        }
    }

    [Fact]
    public void AnyIntIsAnArgument()
    {
        int[] values = [int.MinValue, int.MaxValue, -1, 0, .. Enumerable.Repeat(int.MinValue, 64), .. Enumerable.Repeat(int.MaxValue, 16)];
        var total = 1L;
        Assert.Equal(values.Length, VelaWholes.Add(ref total, values.AsSpan(), default(EachInt), isInt: false));
        Assert.Equal(1 + values.Sum(static value => (long)value), total);

        // Without limits for its results, the sum could leave an Int.
        total = 1;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(EachInt), isInt: true));
        Assert.Equal(1, total);

        // A Long can be outside these limits.
        total = 1;
        Assert.Equal(4, VelaWholes.Add(ref total, (long[])[-1, int.MinValue, int.MaxValue, 0, 1L << 31, .. new long[20]], default(EachInt), isInt: false));
        total = 1;
        Assert.Equal(8, VelaWholes.Add(ref total, (long[])[.. new long[11], int.MinValue - 1L, .. new long[20]], default(EachInt), isInt: false));
        Assert.Equal(1, total);
    }

    [Theory]
    [InlineData(16, 0, 0)]
    [InlineData(60, 0, 0)]
    [InlineData(60, 58, 28)]
    [InlineData(64, 0, 0)]
    [InlineData(64, 3, 0)]
    [InlineData(1000, 2, 0)]
    [InlineData(64, 4, 32)]
    public void AnotherArgumentWastesNoMoreThanABatch(int length, int place, int calls)
    {
        var values = new int[length];
        values[place] = -1;
        var total = 0L;
        Counted.Calls = 0;
        VelaWholes.Add(ref total, values.AsSpan(), default(Counted), isInt: false);
        Assert.Equal(calls, Counted.Calls);
    }

    [Fact]
    public void ASumThatCouldLeaveItsTypeIsLeft()
    {
        var values = new int[256];
        values.AsSpan().Fill(1);
        var total = int.MaxValue - 100L;
        Assert.Equal(64, VelaWholes.Add(ref total, values.AsSpan(), default(Same), isInt: true));
        Assert.Equal(int.MaxValue - 36L, total);
        total = int.MaxValue - 64L;
        Assert.Equal(64, VelaWholes.Add(ref total, values.AsSpan(), default(Same), isInt: true));
        Assert.Equal(int.MaxValue, total);

        // The last batch has 36 elements.
        total = int.MaxValue - 100L;
        Assert.Equal(100, VelaWholes.Add(ref total, values.AsSpan(0, 103), default(Same), isInt: true));
        Assert.Equal(int.MaxValue, total);
        total = int.MaxValue - 99L;
        Assert.Equal(64, VelaWholes.Add(ref total, values.AsSpan(0, 103), default(Same), isInt: true));
        Assert.Equal(int.MaxValue - 35L, total);
        total = int.MaxValue - 35L;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(0, 36), default(Same), isInt: true));
        Assert.Equal(int.MaxValue - 35L, total);

        // With results of both signs, an Int could leave its limits and come back.
        total = 0;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Large), isInt: true));
        foreach (var start in new[] { long.MinValue, long.MinValue + 5, long.MaxValue, (1L << 62) + 1 })
        {
            total = start;
            Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Large), isInt: false));
            Assert.Equal(start, total);
        }

        // Each batch takes 2^61, so the second one would go past the limit.
        total = 0;
        var done = VelaWholes.Add(ref total, new int[640].AsSpan(), default(Large), isInt: false);
        Assert.Equal(128, done);
        Assert.Equal(-(1L << 62), total);
        done = VelaWholes.Add(ref total, new int[16].AsSpan(), default(Large), isInt: false);
        Assert.Equal(0, done);
        Assert.Equal(-(1L << 62), total);
    }
}
