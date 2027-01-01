namespace Vela.Runtime.Tests;

public sealed class HashMapPerformanceSafetyTests
{
    private const string Sum = "counts.vela:8:27";
    private const string Read = "counts.vela:8:5";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedFirstSumDoesNotInsertOrExposeAnEntry(bool input)
    {
        var other = VelaHashMap.ForInput<int, int>();
        var map = input ? VelaHashMap.ForInput<int, int>() : new VelaHashMap<int, int>();
        const int Key = int.MinValue;

        var overflow = Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddOr(map, Key, int.MaxValue, 1, Sum));
        Assert.Equal(Sum, overflow.SourceLocation);
        var missing = Assert.Throws<VelaKeyNotFoundException>(() => VelaHashMap.AddTo(map, Key, 1, Sum, Read));
        Assert.Equal(Read, missing.SourceLocation);
        Assert.Equal("-2147483648", missing.Key);
        Assert.Empty(map);
        Assert.True(map.TryGet(Key).IsNone);

        Assert.Equal(7, VelaHashMap.AddOr(map, Key, 4, 3, Sum));
        Assert.Equal(9, VelaHashMap.AddTo(map, Key, 2, Sum, Read));
        Assert.Equal(9, map.Get(Key, Read));
        Assert.Empty(other);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASearchTellsAMissingKeyFromAValueThatIsZero(bool input)
    {
        var numbers = input ? VelaHashMap.ForInput<int, int>() : new VelaHashMap<int, int>();
        var names = input ? VelaHashMap.ForInput<string, string?>() : new VelaHashMap<string, string?>();
        Assert.False(numbers.TryFind(0, out var number));
        Assert.Equal(0, number);
        Assert.False(names.TryFind("a", out var name));
        Assert.Null(name);

        numbers[0] = 0;
        numbers[-1] = 5;
        names["a"] = null;
        names["b"] = "c";
        Assert.True(numbers.TryFind(0, out number));
        Assert.Equal(0, number);
        Assert.True(numbers.TryFind(-1, out number));
        Assert.Equal(5, number);
        Assert.True(names.TryFind("a", out name));
        Assert.Null(name);
        Assert.True(names.TryFind("b", out name));
        Assert.Equal("c", name);

        Assert.True(numbers.Remove(-1));
        Assert.False(numbers.TryFind(-1, out number));
        Assert.Equal(0, number);
        Assert.Equal(1, numbers.Count);
    }

    [Theory]
    [InlineData(int.MaxValue, 1)]
    [InlineData(int.MinValue, -1)]
    public void OverflowLeavesTheOldValueAndTheMapCanStillChange(int first, int amount)
    {
        var map = new VelaHashMap<int, int>();
        map[-1] = first;
        map[1] = 19;

        Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddOr(map, -1, 0, amount, Sum));
        var failure = Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddTo(map, -1, amount, Sum, Read));
        Assert.Equal(Sum, failure.SourceLocation);
        Assert.Equal(2, map.Count);
        Assert.Equal(first, map[-1]);
        Assert.Equal(19, map[1]);

        map.Reserve(128);
        Assert.Equal(first - amount, VelaHashMap.AddTo(map, -1, -amount, Sum, Read));
        Assert.True(map.Remove(-1));
        Assert.Equal(12, VelaHashMap.AddOr(map, -1, 10, 2, Sum));
        Assert.Equal(12, map[-1]);
        Assert.Equal(19, map[1]);
    }

    [Fact]
    public void ALongSumChecksBothNewAndExistingEntries()
    {
        var map = new VelaHashMap<int, long>();
        map[-1] = long.MinValue;
        Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddOr(map, 0, long.MaxValue, 1, Sum));
        Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddOr(map, -1, 0, -1, Sum));
        Assert.Throws<VelaOverflowException>(() => VelaHashMap.AddTo(map, -1, -1, Sum, Read));
        Assert.Single(map);
        Assert.Equal(long.MinValue, map[-1]);
        Assert.False(map.Contains(0));
        Assert.Equal(long.MinValue + 1, VelaHashMap.AddTo(map, -1, 1, Sum, Read));
    }

    [Fact]
    public void NegativeKeysStayDistinctFromTheirPositiveCounterpartsAcrossGrowth()
    {
        var map = new VelaHashMap<int, int>();
        map.Set(int.MinValue, 11);
        map.Set(int.MaxValue, 13);
        for (var key = -128; key <= 128; key++)
        {
            map[key] = key + 1;
        }

        Assert.Equal(259, map.Count);
        Assert.Equal(11, map.Get(int.MinValue, Read));
        Assert.Equal(13, map.Get(int.MaxValue, Read));
        for (var key = -128; key <= 128; key++)
        {
            Assert.Equal(key + 1, map.GetOr(key, -1000));
        }

        Assert.True(map.Remove(int.MinValue));
        Assert.False(map.Contains(int.MinValue));
        Assert.Equal(1, map[0]);
        map.Clear();
        Assert.Empty(map);
        map[int.MinValue] = 42;
        Assert.Equal(42, map.TryGet(int.MinValue).Value);
        Assert.False(map.Contains(0));
    }
}
