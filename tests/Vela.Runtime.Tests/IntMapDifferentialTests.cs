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

    // The multipliers are public, so somebody can look for keys that they put together.
    private static uint ShortHash(int key) => (uint)(((uint)key * 0x9E3779B97F4A7C15UL) >> 32);

    private static uint OldLongHash(int key)
    {
        var product = (uint)key * 0x9E3779B97F4A7C15UL;
        return (uint)(((product ^ (product >> 32)) * 0xD6E8FEB86659FD93UL) >> 32);
    }

    private static IEnumerable<int> KeysWithSmall(Func<int, uint> hash) => Enumerable.Range(0, int.MaxValue).Where(key => hash(key) < uint.MaxValue / 1_000);

    [Fact]
    public void ChosenKeysStayNearTheirSlot()
    {
        var map = new VelaIntMap(0);
        foreach (var key in KeysWithSmall(ShortHash).Take(100).Concat(KeysWithSmall(OldLongHash).Take(20_000)))
        {
            map.Set(key, key);
        }

        Assert.InRange(map.Count, 20_000, 20_100);
        Assert.InRange(map.AverageProbes(), 0, 4);
    }

    [Fact]
    public void ALongGroupOfKeysDoesNotSlowTheOtherSearches()
    {
        // Each key is in its first slot, but the slots are next to each other.
        const int Count = 100_000;
        var keys = new int?[Count];
        var absent = new List<int>();
        for (var key = 0; absent.Count < 1_000 || keys.Contains(null); key++)
        {
            var slot = (int)(((ulong)ShortHash(key) * (2 * Count)) >> 32);
            if (slot < Count && keys[slot] is null)
            {
                keys[slot] = key;
            }
            else if (slot < 1_000)
            {
                absent.Add(key);
            }
        }

        var map = new VelaHashMap<int, int>(Count);
        foreach (var key in keys)
        {
            map.Set(key!.Value, 1);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var round = 0; round < 100; round++)
        {
            Assert.DoesNotContain(absent, map.Contains);
            Assert.DoesNotContain(absent, map.Remove);
        }

        foreach (var key in keys)
        {
            Assert.True(map.Remove(key!.Value));
        }

        Assert.Equal(0, map.Count);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1_000);
    }

    [Fact]
    public void AKeyAtTheLimitOfASearchIsFound()
    {
        const int Slots = 2_000;
        const int Limit = 16;
        var bySlot = Enumerable.Range(0, 200_000).ToLookup(static key => (int)(((ulong)ShortHash(key) * Slots) >> 32));
        foreach (var first in new[] { 0, 700, Slots - 5 })
        {
            // The last key of the first group is 16 slots after its own, and each key of the last group one slot after.
            int[][] groups =
            [
                [Key(0, 0), .. Enumerable.Range(1, Limit - 1).Select(slot => Key(slot, 0)), Key(0, 1)],
                [.. Enumerable.Range(0, Limit + 1).Select(order => Key(0, order)), .. Enumerable.Range(0, Limit).Select(order => Key(Limit, order))],
                [Key(0, 0), Key(0, 1), .. Enumerable.Range(1, 39).Select(slot => Key(slot, 0))]
            ];
            foreach (var keys in groups)
            {
                foreach (var removed in keys)
                {
                    var map = new VelaHashMap<int, int>(Slots / 2);
                    foreach (var key in keys.Concat(keys))
                    {
                        map.Set(key, key);
                    }

                    Assert.Equal(keys.Length, map.Count);
                    Assert.True(map.Remove(removed));
                    Assert.All(keys, key => Assert.Equal(key != removed, map.Contains(key)));
                }
            }

            int Key(int slot, int order) => bySlot[(first + slot) % Slots].ElementAt(order);
        }
    }

    [Fact]
    public void AMapThatGrowsWithoutAPlaceForAKeyKeepsAllOfThem()
    {
        const int Capacity = 100;
        const int Slots = 4 * Capacity;
        const int First = 100;
        const int Group = 17;
        var bySlot = Enumerable.Range(0, 200_000).ToLookup(static key => (int)(((ulong)ShortHash(key) * Slots) >> 32));
        int[] group = [.. Enumerable.Range(First, Group).Select(slot => bySlot[slot].First())];
        int[] others = [.. Enumerable.Range(0, Capacity).Select(index => bySlot[First + 40 + (2 * index)].First())];
        var late = bySlot[First].ElementAt(1);
        var extra = bySlot[First + 30].First();
        var map = new VelaIntMap(Capacity);
        foreach (var key in others)
        {
            map.Set(key, key);
        }

        // The last position gets a key of the group and the first ones the rest, so the new index has almost all the keys when it
        // has no place for one.
        Assert.True(map.Remove(others[^1]));
        map.Set(late, late);
        for (var index = Group - 1; index >= 0; index--)
        {
            Assert.True(map.Remove(others[index]));
        }

        foreach (var key in group)
        {
            map.Set(key, key);
        }

        // The map is full, so this key makes it grow.
        map.Set(extra, extra);

        int[] expected = [.. others[Group..^1], .. group, late, extra];
        Assert.Equal(expected.Length, map.Count);
        Assert.InRange(map.AverageProbes(), 0, 4);
        Assert.All(expected, key => Assert.Equal(key, map.Find(key)));
        Assert.All(expected, key => Assert.True(map.Remove(key)));
        Assert.Equal(0, map.Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(20)]
    [InlineData(200)]
    [InlineData(2_000)]
    public void OperationsWithKeysOfNearSlotsMatchDictionary(int nearness)
    {
        var random = new Random(nearness);
        int[] keys = [.. Enumerable.Range(0, int.MaxValue).Where(key => ShortHash(key) < uint.MaxValue / (uint)nearness).Take(300)];
        for (var round = 0; round < 20; round++)
        {
            var expected = new Dictionary<int, int>();
            var map = new VelaHashMap<int, int>(random.Next(200));
            for (var step = 0; step < 1_000; step++)
            {
                var key = keys[random.Next(keys.Length)];
                if (random.Next(step < 500 ? 4 : 2) == 0)
                {
                    Assert.Equal(expected.Remove(key), map.Remove(key));
                }
                else
                {
                    map.Set(key, expected[key] = step);
                }

                Assert.Equal(expected.Count, map.Count);
            }

            Assert.All(keys, key => Assert.Equal(expected.GetValueOrDefault(key, -1), map.GetOr(key, -1)));
            AssertContents(expected, map);
            map.Reserve(1_000);
            AssertContents(expected, map);
        }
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
