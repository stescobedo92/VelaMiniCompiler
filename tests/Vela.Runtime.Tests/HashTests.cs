using System.Runtime.InteropServices;
using Vela.Runtime;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class HashTests
{
    private const int Count = 10_000;

    [Fact]
    public void KeysWithSeveralValues_DoNotShareTheirHash()
    {
        // .NET gives each of these numbers the hash 0, so it gives one hash to all the tuples, options and results.
        var numbers = Enumerable.Range(0, Count).Select(static index => ((long)index << 32) | (uint)index).ToArray();
        Assert.Single(numbers.Select(static number => (number, 1).GetHashCode()).Distinct());

        AreDifferent(static number => VelaHash.Combine(VelaHash.Hash(number)));
        AreDifferent(static number => VelaHash.Combine(VelaHash.Hash(number), 1));
        AreDifferent(static number => VelaHash.Combine(1, VelaHash.Hash(number)));
        AreDifferent(static number => VelaHash.Combine(1, 2, VelaHash.Hash(number)));
        AreDifferent(static number => VelaHash.Combine(1, 2, 3, VelaHash.Hash(number)));
        AreDifferent(static number => VelaHash.Hash(VelaInstant.FromMicroseconds(number).Value));
        AreDifferent(static number => Option.Some(number).GetHashCode());
        AreDifferent(static number => Option.Some((number, 1)).GetHashCode());
        AreDifferent(static number => Result.Ok<long, string>(number).GetHashCode());
        AreDifferent(static number => Result.Fail<string, long>(number).GetHashCode());

        // No program has written a comparer for these.
        AreDifferent(static number => VelaKeyComparer<(long, int)>.Instance!.GetHashCode((number, 1)));
        AreDifferent(static number => VelaKeyComparer<(int, (string, long))>.Instance!.GetHashCode((1, ("a", number))));
        AreDifferent(static number => VelaKeyComparer<(int, int, int, int, int, int, int, long)>.Instance!.GetHashCode((1, 2, 3, 4, 5, 6, 7, number)));

        void AreDifferent(Func<long, int> hash) => HaveManyHashes(numbers.Select(hash));
    }

    [Fact]
    public void KeysWithTheSameSum_DoNotShareTheirHash()
    {
        // The position of each value counts.
        AreDifferent(static index => VelaHash.Combine(index, -index));
        AreDifferent(static index => VelaHash.Combine(index, -index, 0));
        AreDifferent(static index => VelaHash.Combine(0, index, -index, 0));
        AreDifferent(static index => VelaHash.Combine(0, 0, index, -index));
        AreDifferent(static index => VelaKeyComparer<(int, int)>.Instance!.GetHashCode((index, -index)));

        static void AreDifferent(Func<int, int> hash) => HaveManyHashes(Enumerable.Range(0, Count).Select(hash));
    }

    [Fact]
    public void ValuesBehindAnInterface_DoNotShareTheirHash()
    {
        var numbers = Enumerable.Range(0, Count).Select(static index => ((long)index << 32) | (uint)index).ToArray();
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(number)));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(BitConverter.Int64BitsToDouble(number))));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(new decimal((int)number, (int)number, 0, false, 0))));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(new Guid(MemoryMarshal.AsBytes<long>([number, 0])))));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(VelaInstant.FromMicroseconds(number).Value)));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>((number, 1))));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>((1, 2, 3, 4, 5, 6, 7, number))));
        HaveManyHashes(numbers.Select(static number => VelaHash.Hash<object>(((number, 1), "a"))));

        // Each of these keys is a list of types that have the same value.
        HaveManyHashes(Enumerable.Range(0, Count).Select(static index =>
        {
            IFilter filter = new Leaf(7);
            for (var position = 0; position < 14; position++)
            {
                filter = ((index >> position) & 1) == 0 ? new Not(filter) : new Negative(filter);
            }

            return VelaHash.Hash(filter);
        }));

        AreTheSame(0.0, -0.0);
        AreTheSame(1.5m, 1.50m);
        AreTheSame((0.0, 1.5m, "a"), (-0.0, 1.50m, new string('a', 1)));
        AreTheSame(((string?)null, 1), ((string?)null, 1));
        AreTheSame(new Leaf(7), new Leaf(7));
        Assert.Equal(0, VelaHash.Hash<object?>(null));

        static void AreTheSame(object first, object second)
        {
            Assert.Equal(first, second);
            Assert.Equal(VelaHash.Hash(first), VelaHash.Hash(second));
        }
    }

    [Fact]
    public void VectorsOfNumbers_DoNotShareTheirHash()
    {
        // The two halves of each number are the same, so .NET gives all of them the hash 0.
        var numbers = Enumerable.Range(0x3FF0_0000, Count).Select(static half => BitConverter.Int64BitsToDouble(((long)half << 32) | (uint)half)).ToArray();
        Assert.Single(numbers.Select(static number => number.GetHashCode()).Distinct());
        HaveManyHashes(numbers.Select(static number => VelaSimd.Of(number, 0, 0, 0).GetHashCode()));
        HaveManyHashes(numbers.Select(static number => VelaSimd.Of(1, 2, 3, number).GetHashCode()));
        HaveManyHashes(numbers.Select(static number => VelaSimd.Repeat(number).GetHashCode()));
        Assert.Equal(VelaSimd.Of(0.0, 1, double.NaN, 3).GetHashCode(), VelaSimd.Of(-0.0, 1, double.NaN, 3).GetHashCode());
        Assert.Equal(16, Enumerable.Range(0, 16).Select(static index => VelaSimd.Less(VelaSimd.Repeat(0), VelaSimd.Of(index & 1, index & 2, index & 4, index & 8)).GetHashCode()).Distinct().Count());
    }

    [Fact]
    public void EqualKeysWithSeveralValues_AreTheSameKey()
    {
        var otherNaN = BitConverter.Int64BitsToDouble(0x7FF8000000001234);
        AreTheSame((0.0, 1.5m), (-0.0, 1.50m));
        AreTheSame((double.NaN, 1), (otherNaN, 1));
        AreTheSame(((0f, 1), "a"), ((-0f, 1), new string('a', 1)));
        AreTheSame<(string?, int?)>((null, null), (null, null));
        AreTheSame(Option.Some(0.0), Option.Some(-0.0));
        AreTheSame(Option.Some(1.5m), Option.Some(1.50m));
        AreTheSame(Option.Some((0.0, 1.5m)), Option.Some((-0.0, 1.50m)));
        AreTheSame(Option.None<int>(), default);
        AreTheSame(Result.Ok<double, string>(0.0), Result.Ok<double, string>(-0.0));
        AreTheSame(Result.Fail<int, decimal>(1.5m), Result.Fail<int, decimal>(1.50m));

        static void AreTheSame<TKey>(TKey first, TKey second) where TKey : notnull
        {
            Assert.Equal(first, second);
            var set = new VelaHashSet<TKey> { first };
            Assert.False(set.Add(second), $"{first} {second}");
            Assert.True(set.Contains(second));
        }
    }

    [Fact]
    public void ATupleHasTheSameHashEachTime_WhenTheProgramPreparesIt()
    {
        // Nothing else in these tests uses these types, because the runtime looks for a comparer only once.
        Assert.True(VelaHash.AddTuple<byte, sbyte>());
        Assert.True(VelaHash.AddTuple<byte, sbyte>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short, ushort>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short, ushort, char>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short, ushort, char, float>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short, ushort, char, float, uint>());
        Assert.True(VelaHash.AddTuple<byte, sbyte, short, ushort, char, float, uint, long>());

        IsAKey(static index => ((byte)index, (sbyte)(index >> 8)));
        IsAKey(static index => ((byte)index, (sbyte)(index >> 8), (short)index));
        IsAKey(static index => ((byte)1, (sbyte)2, (short)3, (ushort)index));
        IsAKey(static index => ((byte)1, (sbyte)2, (short)3, (ushort)4, (char)index));
        IsAKey(static index => ((byte)1, (sbyte)2, (short)3, (ushort)4, '5', (float)index));
        IsAKey(static index => ((byte)1, (sbyte)2, (short)3, (ushort)4, '5', (float)index, 7u));
        IsAKey(static index => ((byte)1, (sbyte)2, (short)3, (ushort)4, '5', 6f, 7u, (long)index));

        static void IsAKey<TKey>(Func<int, TKey> create) where TKey : notnull
        {
            var comparer = VelaKeyComparer<TKey>.Instance!;
            HaveManyHashes(Enumerable.Range(0, Count).Select(index => comparer.GetHashCode(create(index))));
            Assert.Equal(comparer.GetHashCode(create(5)), VelaHash.Hash(create(5)));
            Assert.True(comparer.Equals(create(5), create(5)));
            Assert.False(comparer.Equals(create(5), create(6)));

            var before = GC.GetAllocatedBytesForCurrentThread();
            var key = create(5);
            for (var time = 0; time < 100; time++)
            {
                comparer.GetHashCode(key);
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100);
        }
    }

    // A secret that is new in each run can give some keys the same hash, so this only looks for a group that grows.
    private static void HaveManyHashes(IEnumerable<int> hashes) => Assert.InRange(hashes.Distinct().Count(), Count / 10, Count);

    private interface IFilter;

    private readonly record struct Leaf(int Value) : IFilter;

    private sealed record Not(IFilter Inner) : IFilter
    {
        public override int GetHashCode() => VelaHash.Combine(VelaHash.Hash(Inner));
    }

    private sealed record Negative(IFilter Inner) : IFilter
    {
        public override int GetHashCode() => VelaHash.Combine(VelaHash.Hash(Inner));
    }
}
