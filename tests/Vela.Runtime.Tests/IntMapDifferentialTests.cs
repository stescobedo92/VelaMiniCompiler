namespace Vela.Runtime.Tests;

public sealed class IntMapDifferentialTests
{
    [Fact]
    public void IncrementalReservationsGrowGeometricallyAndRejectImpossibleSizes()
    {
        var map = new VelaIntMap(3);
        var resizes = 0;
        for (var i = 0; i < 2048; i++)
        {
            var version = map.Version;
            map.Reserve(i + 1);
            if (map.Version != version)
            {
                resizes++;
            }

            map.Set(i, i + 1);
        }

        Assert.InRange(resizes, 1, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Reserve(Array.MaxLength));
        for (var i = 0; i < map.Count; i++)
        {
            Assert.Equal(i + 1, map.Find(i));
        }
    }

    // With one multiplication, keys such as i * 46368 pass more than 100 slots each.
    [Theory]
    [InlineData(46368)]
    [InlineData(75025)]
    [InlineData(5777)]
    [InlineData(1288)]
    [InlineData(5473)]
    [InlineData(1)]
    [InlineData(-46368)]
    [InlineData(65536)]
    public void RegularKeysStayNearTheirSlot(int step)
    {
        var map = new VelaIntMap(0);
        for (var i = 0; i < 20000; i++)
        {
            map.Set(i * step, i);
        }

        Assert.Equal(20000, map.Count);
        Assert.InRange(map.AverageProbes(), 0, 4);
    }

    [Fact]
    public void MixedOperationsMatchDictionaryAcrossGrowthAndClear()
    {
        var random = new Random(1407);
        var expected = new Dictionary<int, int>();
        var map = new VelaHashMap<int, int>();
        for (var round = 0; round < 2; round++)
        {
            for (var step = 1; step <= 2048; step++)
            {
                // Revisit keys often enough to update existing entries and reuse removed positions.
                var key = random.Next(-150, 151);
                var amount = random.Next(-100, 101);
                switch (random.Next(7))
                {
                    case 0 or 1:
                        expected[key] = amount;
                        map.Set(key, amount);
                        break;
                    case 2 or 3:
                        Assert.Equal(expected.Remove(key), map.Remove(key));
                        break;
                    case 4:
                        expected[key] = expected.GetValueOrDefault(key, step) + amount;
                        Assert.Equal(expected[key], VelaHashMap.AddOr(map, key, step, amount, "sum"));
                        break;
                    case 5 when expected.TryGetValue(key, out var previous):
                        expected[key] = previous + amount;
                        Assert.Equal(expected[key], VelaHashMap.AddTo(map, key, amount, "sum", "read"));
                        break;
                    default:
                        Assert.Equal(expected.GetValueOrDefault(key, int.MinValue), map.GetOr(key, int.MinValue));
                        break;
                }

                Assert.Equal(expected.Count, map.Count);
                Assert.Equal(expected.TryGetValue(key, out var value), map.TryGet(key).TryGetValue(out var found));
                Assert.Equal(value, found);
                if (step % 256 == 0)
                {
                    var capacity = step / 4;
                    expected.EnsureCapacity(capacity);
                    map.Reserve(capacity);
                    AssertContents(expected, map);
                }
            }

            expected.Clear();
            map.Clear();
            AssertContents(expected, map);
        }
    }

    [Fact]
    public void RemovingFromAWrappedClusterPreservesLookupsAndReuseOrderAcrossReserve()
    {
        // At capacity 8 these keys start at slots 15, 0, 15, 1, 15, 0, 15, 2.
        // The first and third even have the same full hash, but are distinct keys.
        int[] keys = [8, 0, -1_323_752_215, 5, 21, 13, 42, 10];
        var expected = new Dictionary<int, int>(keys.Length);
        var map = new VelaHashMap<int, int>(keys.Length);
        foreach (var key in keys)
        {
            map[key] = expected[key] = ~key;
        }

        AssertContents(expected, map);
        foreach (var key in new[] { 8, 13, 0 })
        {
            Assert.Equal(expected.Remove(key), map.Remove(key));
            Assert.False(map.Contains(key));
            AssertContents(expected, map);
        }

        expected.EnsureCapacity(65);
        map.Reserve(65);
        AssertContents(expected, map);
        foreach (var key in new[] { int.MinValue, 8, int.MaxValue, -1 })
        {
            map[key] = expected[key] = key;
            AssertContents(expected, map);
        }
    }

    [Fact]
    public void ActiveEnumeratorsMatchDictionaryOnOverwriteRemovalAndInsertion()
    {
        var expected = new Dictionary<int, int>();
        var map = new VelaHashMap<int, int>();
        for (var key = 0; key < 4; key++)
        {
            map[key] = expected[key] = key;
        }

        using var reference = expected.GetEnumerator();
        using var entries = map.GetEnumerator();
        Assert.True(reference.MoveNext());
        Assert.True(entries.MoveNext());
        Assert.Equal(expected.Remove(1), map.Remove(1));
        map[2] = expected[2] = 42;
        Assert.True(reference.MoveNext());
        Assert.True(entries.MoveNext());
        Assert.Equal((reference.Current.Key, reference.Current.Value), entries.Current);

        map[4] = expected[4] = 4;
        Assert.Throws<InvalidOperationException>(() => reference.MoveNext());
        Assert.Throws<InvalidOperationException>(() => entries.MoveNext());
    }

    private static void AssertContents(Dictionary<int, int> expected, VelaHashMap<int, int> map)
    {
        Assert.Equal(expected.Count, map.Count);
        Assert.Equal(expected.Select(static pair => (pair.Key, pair.Value)), map);
        Assert.Equal(expected.Keys, map.Keys());
        Assert.Equal(expected.Values, map.Values());
        foreach (var (key, value) in expected)
        {
            Assert.Equal(value, map[key]);
        }
    }
}
