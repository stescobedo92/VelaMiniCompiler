using System.Runtime.Intrinsics;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class VelaWholesTests
{
    private readonly struct Same : IVelaWholes
    {
        public static long Limit => 1023;

        public static bool IsNotNegative => true;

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

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    [InlineData(24, 24)]
    [InlineData(256, 256)]
    [InlineData(279, 256)] // Each of the last 23 numbers has its test.
    [InlineData(280, 256, 280)]
    [InlineData(600, 256, 512, 600)]
    public void ASumHasBatchesWhileManyNumbersAreLeft(int count, params int[] ends)
    {
        Assert.Equal(ends.Length > 0, VelaBatch.IsLongSum(count));
        var done = 0;
        foreach (var end in ends)
        {
            done = VelaBatch.EndOfSum(done, count);
            Assert.Equal(end, done);
        }

        Assert.Equal(0, VelaBatch.EndOfSum(done, count));
        Assert.Equal(int.MaxValue, VelaBatch.EndOfSum(int.MaxValue - 100, int.MaxValue));
    }

    [Fact]
    public void AProductHasTheSignOfItsFactors()
    {
        Assert.Equal(Vector128.Create(-6L, (long)int.MinValue * int.MinValue), VelaWholes.Multiply(Vector128.Create(2L, int.MinValue), Vector128.Create(-3L, int.MinValue)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(300)]
    public void OnlyWholeBatchesAreAdded(int count)
    {
        var values = Enumerable.Range(0, count).ToArray();
        var total = 5L;
        var done = VelaWholes.Add(ref total, values.AsSpan(), default(Same), isInt: true);
        Assert.Equal(count / 64 * 64, done);
        Assert.Equal(5 + values.Take(done).Sum(), total);
        total = 5;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Other), isInt: false));
        Assert.Equal(5, total);
    }

    [Fact]
    public void ABatchWithAnotherArgumentIsLeft()
    {
        foreach (var special in new long[] { -1, 1024, long.MinValue, long.MaxValue, 1L << 32 })
        {
            for (var place = 0; place < 192; place++)
            {
                var values = new long[192];
                values.AsSpan().Fill(2);
                values[place] = special;
                var total = 0L;
                var done = VelaWholes.Add(ref total, values.AsSpan(), default(Same), isInt: false);
                Assert.Equal(place / 64 * 64, done);
                Assert.Equal(done * 2, total);
            }
        }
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
    }
}
