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

        // Two of ten thousand random keys share their hash once in a hundred times.
        void AreDifferent(Func<long, int> hash) => Assert.InRange(numbers.Select(hash).Distinct().Count(), Count - 10, Count);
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

        static void AreDifferent(Func<int, int> hash) =>
            Assert.InRange(Enumerable.Range(0, Count).Select(hash).Distinct().Count(), Count - 10, Count);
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
    public void ATypeOfTuple_KeepsItsFirstComparer()
    {
        // Nothing else in these tests uses this type, because the runtime reads its comparer only once.
        VelaHash.Add(new Comparer(7));
        VelaHash.Add(new Comparer(8));
        Assert.Equal(7, VelaKeyComparer<(byte, sbyte)>.Instance!.GetHashCode((1, 2)));
        Assert.Equal(7, VelaHash.Hash(((byte)1, (sbyte)2)));
        Assert.True(VelaKeyComparer<(byte, sbyte)>.Instance!.Equals((1, 2), (1, 2)));
        Assert.False(VelaKeyComparer<(byte, sbyte)>.Instance!.Equals((1, 2), (1, 3)));
    }

    private sealed class Comparer(int hash) : VelaTupleComparer<(byte, sbyte)>
    {
        public override int GetHashCode((byte, sbyte) key) => hash;
    }
}
