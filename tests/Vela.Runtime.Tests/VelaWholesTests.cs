using System.Runtime.Intrinsics;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class VelaWholesTests
{
    private readonly struct Same : IVelaWholes
    {
        public static long GreatestArgument => 1023;

        public static long LeastResult => 0;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct Signed : IVelaWholes
    {
        public static long LeastArgument => -1024;

        public static long GreatestArgument => 1023;

        public static long LeastResult => -1024;

        public static int LeastCount => 19;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct Wide : IVelaWholes
    {
        public static long LeastArgument => -(1L << 40);

        public static long GreatestArgument => (1L << 40) - 1;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct MostlyPositive : IVelaWholes
    {
        public static long LeastArgument => -1024;

        public static long GreatestArgument => int.MaxValue - 1024;

        public static long LeastResult => -1024;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct EachInt : IVelaWholes
    {
        public static long LeastArgument => int.MinValue;

        public static long GreatestArgument => int.MaxValue;

        public static long LeastResult => int.MinValue;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument;
    }

    private readonly struct EachLong : IVelaWholes
    {
        public static long LeastArgument => long.MinValue;

        public static long GreatestArgument => long.MaxValue;

        public static long LeastResult => 0;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument & VelaWholes.Both(255);
    }

    private readonly struct Large : IVelaWholes
    {
        public static long GreatestArgument => 1023;

        public bool CanPair => true;

        public Vector128<long> InvokeBoth(Vector128<long> argument) => argument - VelaWholes.Both(1L << 55);
    }

    private readonly struct Other : IVelaWholes;

    private readonly struct Counted : IVelaWholes
    {
        [ThreadStatic]
        public static int Calls;

        public static long GreatestArgument => 1023;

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
    [InlineData(3, 0)]
    [InlineData(4, 4)]
    [InlineData(15, 12)]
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
        var done = AddInt(ref total, values.AsSpan(), default(Same));
        Assert.Equal(expected, done);
        Assert.Equal(count >= 64, VelaWholes.IsLong<Same>(count));
        Assert.Equal(count >= 19, VelaWholes.IsLong<Signed>(count));
        Assert.False(VelaWholes.IsLong<Other>(count));
        Assert.Equal(5 + values.Take(done).Sum(), total);
        total = 5;
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Other)));
        Assert.Equal(5, total);
    }

    [Fact]
    public void ABatchWithAnotherArgumentIsLeft()
    {
        CheckAnotherArgument<Same>(-1, 1024, long.MinValue, long.MaxValue, int.MinValue, int.MaxValue, 1L << 32);
        CheckAnotherArgument<Signed>(-1025, 1024, long.MinValue, long.MaxValue, int.MinValue, int.MaxValue, 1L << 32, -1L << 32);
        CheckAnotherArgument<Wide>((-1L << 40) - 1, 1L << 40, long.MinValue, long.MaxValue, 1L << 62, -1L << 41);
    }

    /// <summary>Adds to an Int, which the tests keep in a Long.</summary>
    private static int AddInt<TItem, TFunction>(ref long total, Span<TItem> items, TFunction function)
        where TItem : unmanaged, System.Numerics.IBinaryInteger<TItem>
        where TFunction : struct, IVelaWholes
    {
        var sum = checked((int)total);
        var done = VelaWholes.Add(ref sum, items, function);
        total = sum;
        return done;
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
                    var done = VelaWholes.Add(ref total, values.AsSpan(), default(TFunction));
                    Assert.Equal(expected, done);
                    Assert.Equal(done * 2, total);
                    if ((int)special == special)
                    {
                        total = 0;
                        Assert.Equal(expected, AddInt(ref total, Array.ConvertAll(values, static value => (int)value).AsSpan(), default(TFunction)));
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
                    var done = AddInt(ref total, Array.ConvertAll(values, static value => (int)value).AsSpan(), default(Signed));
                    var sum = start;
                    for (var index = 0; index < done; index++)
                    {
                        sum = checked((int)(sum + values[index]));
                    }

                    Assert.Equal(sum, total);
                    Assert.True(done == length / 4 * 4 || Math.Abs(sum) > int.MaxValue - (3 * margin));

                    // The same elements cannot take a Long out of its limits.
                    total = start;
                    Assert.Equal(length / 4 * 4, VelaWholes.Add(ref total, values.AsSpan(), default(Signed)));
                    Assert.Equal(start + values.Take(length / 4 * 4).Sum(), total);
                }
            }
        }
    }

    [Fact]
    public void OnlyTheResultsOfOneSignNeedALimit()
    {
        var random = new Random(68);
        var batches = 0;
        foreach (var length in new[] { 16, 63, 64, 200 })
        {
            foreach (var start in new long[] { int.MinValue, int.MinValue + (64 * 1024), -5, 0, 1L << 30, int.MaxValue - 100_000 })
            {
                for (var round = 0; round < 200; round++)
                {
                    // A few large numbers, of which the normal loop could add some before the sum leaves an Int.
                    var most = random.Next(3) switch { 0 => 1024, 1 => 1 << 24, _ => int.MaxValue - 1024 };
                    var values = new int[length];
                    for (var index = 0; index < length; index++)
                    {
                        values[index] = random.Next(8) == 0 ? random.Next(most) : random.Next(-1024, 100);
                    }

                    var total = start;
                    var done = AddInt(ref total, values.AsSpan(), default(MostlyPositive));
                    var sum = start;
                    foreach (var value in values.AsSpan(0, done))
                    {
                        sum = checked((int)(sum + value));
                    }

                    Assert.Equal(sum, total);
                    batches += done > 0 ? 1 : 0;
                }
            }
        }

        Assert.InRange(batches, 1000, 4000);
    }

    [Fact]
    public void ANegativeResultCanBeAsLargeAsTheSumAllows()
    {
        var random = new Random(1368);
        var (all, some) = (0, 0);
        foreach (var length in new[] { 16, 60, 64, 200 })
        {
            foreach (var start in new long[] { int.MinValue, int.MinValue + (1 << 24), -5, 0, 1L << 30, int.MaxValue - (1 << 24), int.MaxValue })
            {
                foreach (var most in new[] { 1000, 65536, 3_000_000, 30_000_000, int.MaxValue })
                {
                    for (var round = 0; round < 40; round++)
                    {
                        var values = new int[length];
                        for (var index = 0; index < length; index++)
                        {
                            values[index] = random.Next(5) == 0 ? random.Next(-most, 0) : random.Next(Math.Min(most, 1_000_000));
                        }

                        var total = start;
                        var done = AddInt(ref total, values.AsSpan(), default(EachInt));
                        var sum = start;
                        foreach (var value in values.AsSpan(0, done))
                        {
                            sum = checked((int)(sum + value));
                        }

                        Assert.Equal(sum, total);
                        if (start == 0 && most <= 3_000_000)
                        {
                            Assert.Equal(length / 4 * 4, done);
                        }

                        all++;
                        some += done > 0 ? 1 : 0;
                    }
                }
            }
        }

        Assert.InRange(some, all / 3, all / 2);
    }

    [Theory]
    [InlineData(-65536, 65536)]
    [InlineData(-65535, 65536)]
    [InlineData(-65537, 131072)]
    [InlineData(-1, 65536)]
    [InlineData(0, 0)]
    public void ASumNeedsRoomForTheLeastResultInEachPlace(int least, int room)
    {
        foreach (var length in new[] { 16, 64 })
        {
            foreach (var place in new[] { 0, 1, 2, 3, length - 1 })
            {
                var values = new int[length];
                values[place] = least;
                var lowest = int.MinValue + ((long)room * length);
                var total = lowest;
                Assert.Equal(length, AddInt(ref total, values.AsSpan(), default(EachInt)));
                Assert.Equal(lowest + least, total);

                // The last sum is the one that counts at the other end.
                var highest = int.MaxValue - ((long)room * length) - least;
                total = highest;
                Assert.Equal(length, AddInt(ref total, values.AsSpan(), default(EachInt)));
                Assert.Equal(highest + least, total);
                if (room > 0)
                {
                    total = lowest - 1;
                    Assert.Equal(0, AddInt(ref total, values.AsSpan(), default(EachInt)));
                    total = highest + 1;
                    Assert.Equal(0, AddInt(ref total, values.AsSpan(), default(EachInt)));
                    Assert.Equal(highest + 1, total);
                }
            }
        }
    }

    [Fact]
    public void ASumThatLeavesAnIntAndComesBackIsLeft()
    {
        // The normal loop fails before the last element of the batch, or of the shorter row.
        foreach (var length in new[] { 16, 64 })
        {
            CheckReturn<MostlyPositive>(length, -1024);
            CheckReturn<EachInt>(length, -65536);
            CheckReturn<EachInt>(length, -3_000_000);
        }

        static void CheckReturn<TFunction>(int length, int least)
            where TFunction : struct, IVelaWholes
        {
            var values = new int[length];
            values.AsSpan().Fill(least);
            values[^1] = -least * length;
            foreach (var before in new[] { 1, length / 2, length - 2 })
            {
                var start = int.MinValue - ((long)before * least);
                var total = start;
                Assert.Equal(0, AddInt(ref total, values.AsSpan(), default(TFunction)));
                Assert.Equal(start, total);

                // The other way round, it leaves the type at the other end with the first element.
                start = int.MaxValue + ((long)before * least);
                total = start;
                Assert.Equal(0, AddInt(ref total, [values[^1], .. values.AsSpan(0, length - 1)], default(TFunction)));
                Assert.Equal(start, total);
            }
        }
    }

    [Fact]
    public void AnyIntIsAnArgument()
    {
        int[] values = [int.MinValue, int.MaxValue, -1, 0, .. Enumerable.Repeat(int.MinValue, 64), .. Enumerable.Repeat(int.MaxValue, 16)];
        var total = 1L;
        Assert.Equal(values.Length, VelaWholes.Add(ref total, values.AsSpan(), default(EachInt)));
        Assert.Equal(1 + values.Sum(static value => (long)value), total);

        // The sum leaves an Int with the first of them, or could leave it with that number in each place.
        total = 1;
        Assert.Equal(0, AddInt(ref total, values.AsSpan(), default(EachInt)));
        Assert.Equal(1, total);

        // These arguments are more than the ones that an Int can be.
        Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Wide)));

        // A Long can be outside these limits.
        total = 1;
        Assert.Equal(4, VelaWholes.Add(ref total, (long[])[-1, int.MinValue, int.MaxValue, 0, 1L << 31, .. new long[20]], default(EachInt)));
        total = 1;
        Assert.Equal(8, VelaWholes.Add(ref total, (long[])[.. new long[11], int.MinValue - 1L, .. new long[20]], default(EachInt)));
        Assert.Equal(1, total);
    }

    [Fact]
    public void AnyLongIsAnArgument()
    {
        long[] values = [long.MinValue, long.MaxValue, -1, 0, 1L << 32, -1L << 32, .. Enumerable.Repeat(long.MinValue + 3, 64), .. Enumerable.Repeat(long.MaxValue, 30)];
        var total = 1L;
        Assert.Equal(values.Length, VelaWholes.Add(ref total, values.AsSpan(), default(EachLong)));
        Assert.Equal(1 + values.Sum(static value => value & 255), total);
        var small = 1;
        Assert.Equal(values.Length, VelaWholes.Add(ref small, values.AsSpan(), default(EachLong)));
        Assert.Equal(total, small);
    }

    [Theory]
    [InlineData(16, 0, 0)]
    [InlineData(60, 0, 0)]
    [InlineData(60, 58, 28)]
    [InlineData(64, 0, 32)]
    [InlineData(1000, 63, 32)]
    [InlineData(1000, 64, 64)]
    public void AnotherArgumentWastesNoMoreThanABatch(int length, int place, int calls)
    {
        var values = new int[length];
        values[place] = -1;
        var total = 0L;
        Counted.Calls = 0;
        VelaWholes.Add(ref total, values.AsSpan(), default(Counted));
        Assert.Equal(calls, Counted.Calls);
    }

    [Fact]
    public void ASumThatCouldLeaveItsTypeIsLeft()
    {
        var values = new int[256];
        values.AsSpan().Fill(1);
        var total = int.MaxValue - 100L;
        Assert.Equal(64, AddInt(ref total, values.AsSpan(), default(Same)));
        Assert.Equal(int.MaxValue - 36L, total);
        total = int.MaxValue - 64L;
        Assert.Equal(64, AddInt(ref total, values.AsSpan(), default(Same)));
        Assert.Equal(int.MaxValue, total);

        // The last batch has 36 elements.
        total = int.MaxValue - 100L;
        Assert.Equal(100, AddInt(ref total, values.AsSpan(0, 103), default(Same)));
        Assert.Equal(int.MaxValue, total);
        total = int.MaxValue - 99L;
        Assert.Equal(64, AddInt(ref total, values.AsSpan(0, 103), default(Same)));
        Assert.Equal(int.MaxValue - 35L, total);
        total = int.MaxValue - 35L;
        Assert.Equal(0, AddInt(ref total, values.AsSpan(0, 36), default(Same)));
        Assert.Equal(int.MaxValue - 35L, total);

        foreach (var start in new[] { long.MinValue, long.MinValue + 5, long.MaxValue, (1L << 62) + 1 })
        {
            total = start;
            Assert.Equal(0, VelaWholes.Add(ref total, values.AsSpan(), default(Large)));
            Assert.Equal(start, total);
        }

        // Each batch takes 2^61, so the second one would go past the limit.
        total = 0;
        var done = VelaWholes.Add(ref total, new int[640].AsSpan(), default(Large));
        Assert.Equal(128, done);
        Assert.Equal(-(1L << 62), total);
        done = VelaWholes.Add(ref total, new int[16].AsSpan(), default(Large));
        Assert.Equal(0, done);
        Assert.Equal(-(1L << 62), total);
    }
}
