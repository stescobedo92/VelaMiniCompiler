namespace Vela.Runtime.Tests;

public sealed class IntMapDifferentialTests
{
    // The smallest map that puts its index in the order of the keys. It looks at them before it has this many.
    private const int Large = 262144;
    private const int Enough = 4200;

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
    [InlineData(10)]
    [InlineData(64)]
    [InlineData(1024)]
    public void RegularKeysStayNearTheirSlot(int step)
    {
        var map = new VelaIntMap(0);
        for (var i = 0; i < 20000; i++)
        {
            map.Set(i * step, i);
        }

        Assert.Equal(20000, map.Count);
        Assert.All(Enumerable.Range(0, 20000), i => Assert.Equal(i, map.Find(i * step)));
        Assert.InRange(AverageProbes(map, Enumerable.Range(0, 20000).Select(i => i * step)), 0, 4);
    }

    // The golden ratio alone takes each key to another part of the index, so a loop over a large map waits for the memory.
    [Theory]
    [InlineData(0, 140000, 0, 1)]
    [InlineData(Large, 140000, 0, 1)]
    [InlineData(0, 140000, -70000, 1)]
    [InlineData(0, 140000, 70000, -1)]
    [InlineData(0, 270000, 5, 10)]
    [InlineData(0, 270000, 0, 83)]
    [InlineData(0, 270000, -8640000, 64)]
    [InlineData(Large * 2, 140000, 0, 15000)]
    public void RegularKeysOfALargeMapReadTheIndexInOrder(int capacity, int count, int first, int step)
    {
        var map = new VelaIntMap(capacity);
        for (var i = 0; i < count; i++)
        {
            map.Set(first + (i * step), i);
        }

        var slots = Enumerable.Range(0, count).Select(i => map.Search(first + (i * step)).Slot).ToArray();
        var near = slots.Zip(slots.Skip(1)).Count(static pair => Math.Abs(pair.First - pair.Second) <= 2);

        // The other one goes past the end of the index.
        Assert.InRange(near, count - 2, count);
    }

    [Fact]
    public void AbsentKeysSoonFindAnEmptySlotWhateverTheStep()
    {
        const int count = 270000;
        for (var step = 1; step <= 300; step += 13)
        {
            var map = new VelaIntMap(0);
            for (var i = 0; i < count; i++)
            {
                map.Set(i * step, i);
            }

            for (var key = 0; key < 5000; key++)
            {
                var (_, passed) = map.Search((count * step) + key);
                Assert.True(passed <= 3, $"{passed} slots with step {step}");
            }
        }
    }

    [Fact]
    public void AFewOtherKeysDoNotEndTheOrderOfALargeMap()
    {
        const int count = 140000;
        var random = new Random(100);
        var map = new VelaIntMap(0);
        for (var i = 0; i < count; i++)
        {
            map.Set(i % 100 == 50 ? random.Next() : i, i);
        }

        var slots = Enumerable.Range(0, count).Where(static i => i % 100 != 50).Select(i => map.Search(i).Slot).ToArray();
        Assert.InRange(slots.Zip(slots.Skip(1)).Count(static pair => Math.Abs(pair.First - pair.Second) > 4), 0, count / 100);
    }

    // The first keys of the map decide its hash, which has a different reach.
    [Theory]
    [InlineData(500, 0, 16)]
    [InlineData(4000, 0, 16)]
    [InlineData(Large, Enough, 6)]
    public void KeysAtTheLimitOfTheReachAreNotLost(int capacity, int regular, int reach)
    {
        var length = capacity * 2;
        foreach (var from in new[] { capacity, length - reach })
        {
            var keys = KeysByHome(capacity, regular, from - 1, reach * 3);
            var start = Enumerable.Range(from, reach).First(slot => keys.ContainsKey(slot) && keys.ContainsKey((slot + 1) % length));
            var map = new VelaIntMap(capacity);
            AddRegular(map, regular);
            for (var i = 0; i < reach; i++)
            {
                map.Set(KeyForSlot(keys, (start + i) % length), i);
            }

            var same = keys[start];
            map.Set(same[1], 101);
            map.Set(same[1], 101);
            Assert.Equal(regular + reach + 1, map.Count);
            Assert.Equal(reach, map.Search(same[1]).Passed);
            Assert.Equal(101, map.Find(same[1]));

            // The key at the limit takes the slot of the first one.
            Assert.True(map.Remove(same[0]));
            Assert.Equal(0, map.Search(same[1]).Passed);
            Assert.Equal(101, map.Find(same[1]));
            map.Set(same[0], 100);
            map.Set(same[2], 102);
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(100 + i, map.Find(same[i]));
            }
        }
    }

    [Theory]
    [InlineData(500, 0)]
    [InlineData(4000, 0)]
    [InlineData(Large, Enough)]
    public void RemovalMovesARunThatIsLongerThanTheReach(int capacity, int regular)
    {
        const int count = 60;
        foreach (var from in new[] { capacity, (capacity * 2) - (count / 2) })
        {
            var keys = KeysByHome(capacity, regular, from - 1, count * 2);
            var start = Enumerable.Range(from, count / 4).First(slot => keys.ContainsKey(slot) && keys.ContainsKey(slot + 1));
            var map = new VelaIntMap(capacity);
            AddRegular(map, regular);
            map.Set(keys[start][0], 0);

            // Each one takes the slot after its own, because the one before has it.
            var run = Enumerable.Range(start, count).Select(slot => KeyForSlot(keys, slot % (capacity * 2), 1)).ToArray();
            foreach (var key in run)
            {
                map.Set(key, ~key);
            }

            Assert.True(map.Remove(keys[start][0]));
            Assert.Equal(regular + count, map.Count);
            Assert.All(run, key => Assert.Equal(~key, map.Find(key)));
        }
    }

    // The slots within reach have room for seven keys.
    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(12)]
    public void GrowthKeepsKeysThatShareASlotOfTheLargerIndex(int count)
    {
        // The map finds out that its keys are regular when it grows, but the first ones do not fit in that hash.
        var same = Same(HomeOf(Large, Enough), 1000000, count);
        var map = new VelaIntMap(0);
        foreach (var key in same)
        {
            map.Set(key, ~key);
        }

        AddRegular(map, Enough);
        map.Reserve(Large);
        Assert.All(same, key => Assert.Equal(~key, map.Find(key)));
        Assert.All(same, key => Assert.True(map.Remove(key)));
        Assert.Equal(Enough, map.Count);
    }

    [Theory]
    [InlineData(1000, 2000, 0, 16)]
    [InlineData(4000, 8000, 0, 16)]
    [InlineData(4000, Large, Enough, 6)]
    public void AbsentKeysDoNotPassAWholeRunOfFullSlots(int count, int capacity, int regular, int reach)
    {
        var keys = KeysByHome(capacity, regular, capacity - 1, count + 1);
        var run = Enumerable.Range(capacity, count).Select(slot => KeyForSlot(keys, slot)).ToArray();
        new Random(17).Shuffle(run);
        var map = new VelaIntMap(capacity);
        AddRegular(map, regular);
        var expected = Enumerable.Range(2000, regular).ToDictionary(static key => key, static key => key);
        foreach (var key in run)
        {
            map.Set(key, ~key);
            expected.Add(key, ~key);
        }

        var absent = Enumerable.Range(capacity, count / 2).Where(keys.ContainsKey).Select(slot => keys[slot][^1]).ToArray();
        foreach (var key in absent)
        {
            Assert.Equal(reach, map.Search(key).Passed);
            Assert.True(IsAbsent(map, key));
            Assert.False(map.Remove(key));
        }

        foreach (var key in absent)
        {
            map.Set(key, ~key);
            expected.Add(key, ~key);
        }

        Assert.Equal(expected.Count, map.Count);
        Assert.All(expected, pair => Assert.Equal(pair.Value, map.Find(pair.Key)));
        Assert.All(expected.Keys, key => Assert.True(map.Remove(key)));
        Assert.Equal(0, map.Count);
    }

    [Fact]
    public void AKeyThatDoesNotFitInTheLargerIndexIsNotLost()
    {
        // The larger index is the first one in the order of the keys. The slots within reach have room for seven of these keys,
        // which are far from the others, and the last one makes the map grow.
        var same = Same(HomeOf(Large, Enough), 1200000, 8);
        var map = new VelaIntMap(Large / 2);
        int[] keys = [.. same[..7], .. Enumerable.Range(2000, (Large / 2) - 7), same[7]];
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, keys);
    }

    [Fact]
    public void AKeyThatFitsInNeitherOfTwoHashesIsNotLost()
    {
        // The last key starts at the same slot as seven others in the hash of regular keys, and as seventeen in the golden ratio.
        // All the others fit in both.
        var regular = HomeOf(Large, Enough);
        var golden = HomeOf(Large, 0);
        var ordered = Same(regular, 1000000, 8);
        var last = ordered[0];
        var together = Same(golden, last, 18);
        Assert.All(ordered[1..], key => Assert.True(Math.Abs(golden(key) - golden(last)) > 100));
        Assert.All(together[1..], key => Assert.True(Math.Abs(regular(key) - regular(last)) > 100));
        Assert.Equal(18, together.DistinctBy(regular).Count());
        int[] keys = [.. ordered[1..], .. together[1..], last];
        var map = new VelaIntMap(Large);
        AddRegular(map, Enough);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, [.. keys, .. Enumerable.Range(2000, Enough)]);
    }

    [Fact]
    public void ThePairsOfAMapThatLeavesTheOrderCanNeedTheLastHash()
    {
        // The last key does not fit in order any more, and the first eighteen do not fit in the golden ratio.
        int[] keys = [.. Same(HomeOf(Large, 0), 1000001, 18), .. Same(HomeOf(Large, Enough), 1500000, 8)];
        var map = new VelaIntMap(Large);
        AddRegular(map, Enough);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, [.. keys, .. Enumerable.Range(2000, Enough)]);
    }

    [Fact]
    public void TheFirstLookCanFindRegularKeysThatDoNotFitInOrder()
    {
        var keys = Same(HomeOf(Large, Enough), 1000000, 8);
        var map = new VelaIntMap(Large);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AddRegular(map, Enough);
        AssertRemovesAll(map, [.. keys, .. Enumerable.Range(2000, Enough)]);
    }

    [Fact]
    public void GrowthFindsTheHashThatFitsWhenTwoDoNot()
    {
        // The first keys have a step of 5, which leaves the smaller index with the golden ratio. In the larger one, eight keys start at the same
        // slot in the order of a step of 3, and twenty in the golden ratio.
        var loop = Enumerable.Range(0, Large - 28 + 1).Select(static i => 2000 + (i * 3) + (Math.Min(i, Enough) * 2)).ToArray();
        int[] others = [.. Same(HomeOf(Large * 2, Enough, 3), 1000000, 8), .. Same(HomeOf(Large * 2, 0), 2000001, 20)];
        int[] keys = [.. loop[..Enough], .. others.Except(loop), .. loop[Enough..]];
        var map = new VelaIntMap(Large);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, keys);
    }

    [Theory]
    [InlineData(64, 40, 46368)]
    [InlineData(4000, 40, 46368)]
    public void AMapThatChangesItsHashForgetsTheSlotsOfTheOtherOne(int capacity, int count, int step)
    {
        // The first keys are together in the golden ratio, and the last ones make the map change to another hash.
        var run = Enumerable.Range(capacity, 5).SelectMany(slot => KeysAt(HomeOf(capacity, 0), slot, 3)).ToArray();
        var keys = run.Concat(Enumerable.Range(1, count).Select(i => i * step)).ToArray();
        var map = new VelaIntMap(capacity);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, keys);
    }

    // The run of two of the first keys can go past the end of the index.
    [Theory]
    [InlineData((Large * 2) - 1)]
    [InlineData(1000)]
    public void TheFirstLookForgetsTheSlotsOfTheOtherHash(int slot)
    {
        const int alone = 400000;
        var map = new VelaIntMap(Large);
        int[] first = [.. KeysAt(HomeOf(Large, 0), alone, 1), .. KeysAt(HomeOf(Large, 0), slot, 2)];
        foreach (var key in first)
        {
            map.Set(key, ~key);
        }

        AddRegular(map, Enough);
        AssertRemovesAll(map, [.. first, .. Enumerable.Range(2000, Enough)]);
        var home = HomeOf(Large, Enough);
        foreach (var old in new[] { alone, slot, (slot + 1) % (Large * 2) })
        {
            // The search of this key would find the slot.
            var key = KeysAt(home, old, 1).Single();
            Assert.Equal((old, 0), map.Search(key));
        }
    }

    [Fact]
    public void TheFirstLookForgetsTheSlotOfTheLastKey()
    {
        const int last = 1500000000;
        var map = new VelaIntMap(Large);
        AddRegular(map, 4095);
        map.Set(last, last);
        var old = map.Search(last).Slot;
        AddRegular(map, Enough);
        var key = KeysAt(HomeOf(Large, Enough), old, 1).Single();
        Assert.Equal((old, 0), map.Search(key));
        Assert.Equal(last, map.Find(last));
    }

    [Theory]
    [InlineData("all", 1, Large)]
    [InlineData("backwards", 7, Large * 2)]
    [InlineData("one in ten is missing", 1, Large)]
    [InlineData("after a few others", 3, Large * 2)]
    [InlineData("one in three is missing", 0, Large)]
    [InlineData("steps up to four", 0, Large * 2)]
    [InlineData("steps around ten", 0, Large * 2)]
    [InlineData("two loops at a time", 0, Large * 2)]
    [InlineData("rows of twenty", 0, Large)]
    [InlineData("rows of eighty", 0, Large)]
    [InlineData("random, then all", 0, Large)]
    [InlineData("random", 0, Large * 2)]
    public void OnlyKeysInTheOrderOfALoopChangeTheHash(string pattern, int step, int space)
    {
        var count = (space / 2) + 100;
        var random = new Random(64);
        var numbers = new int[count];
        for (var i = 1; i < count; i++)
        {
            numbers[i] = pattern switch
            {
                "backwards" => -i * 7,
                "one in ten is missing" => i + ((i + 1) / 9),
                "after a few others" => i < 3 ? random.Next() : i * 3,
                "one in three is missing" => i + (i / 2),
                "steps up to four" => numbers[i - 1] + random.Next(1, 5),
                "steps around ten" => numbers[i - 1] + random.Next(9, 12),
                "two loops at a time" => (i % 2 * 1000000) + (i / 2),
                "rows of twenty" => (i / 20 * 40) + (i % 20),
                "rows of eighty" => (i / 80 * 150) + (i % 80),
                "random" => random.Next(),
                "random, then all" => i < count / 3 ? random.Next() : i,
                _ => i,
            };
        }

        // The hash of a map shows in the slot where a search starts.
        var expected = HomeOf(space, Enough, Math.Max(step, 1));
        foreach (var capacity in new[] { 0, space })
        {
            var map = new VelaIntMap(capacity);
            foreach (var key in numbers)
            {
                map.Set(key, ~key);
            }

            var home = HomeOf(map, space);
            if (step > 0)
            {
                AssertHomes(expected, home);
            }
            else
            {
                Assert.Contains(Enumerable.Range(0, 10), key => Math.Abs(home(key + 1) - home(key)) > 2);
            }

            Assert.All(numbers.Where(static (_, i) => i % 100 == 0), key => Assert.Equal(~key, map.Find(key)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMapWhoseKeysOnlyLookedRegularDoesNotLookAgainUntilItGrows(bool isEmpty)
    {
        var golden = HomeOf(Large, 0);
        var home = HomeOf(Large, Enough);
        var others = Same(home, 1000000, 8);
        var map = new VelaIntMap(Large);
        for (var round = 0; round < 2; round++)
        {
            AddRegular(map, Enough);
            AssertHomes(round == 0 ? home : golden, HomeOf(map, Large));

            // The slots within reach have no room for the last one.
            foreach (var key in others)
            {
                map.Set(key, ~key);
            }

            AssertHomes(golden, HomeOf(map, Large));
            map.Clear();
        }

        if (isEmpty)
        {
            map.Reserve(Large * 2);
        }

        AddRegular(map, Large + 1);
        AssertHomes(HomeOf(Large * 2, Enough), HomeOf(map, Large * 2));
    }

    [Fact]
    public void OnlyTheKeysThatALargeMapHasChooseItsHash()
    {
        // With fewer slots, the order of the keys does not matter.
        var small = new VelaIntMap(Large - 1);
        AddRegular(small, Enough);
        AssertHomes(HomeOf(Large - 1, 0), HomeOf(small, Large - 1));
        small = new VelaIntMap(0);
        AddRegular(small, Large / 2);
        AssertHomes(HomeOf(Large / 2, 0), HomeOf(small, Large / 2));

        // With a longer step, the index needs more of them.
        small = new VelaIntMap((Large * 2) - 1);
        AddRegular(small, Enough, 2);
        AssertHomes(HomeOf((Large * 2) - 1, 0), HomeOf(small, (Large * 2) - 1));
        small = new VelaIntMap(0);
        AddRegular(small, Large, 2);
        AssertHomes(HomeOf(Large, 0), HomeOf(small, Large));

        var map = new VelaIntMap(Large);
        AddRegular(map, Enough);
        map.Clear();
        map.Reserve(Large * 2);
        AssertHomes(HomeOf(Large * 2, 0), HomeOf(map, Large * 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Large)]
    public void ALargeMapLooksAtItsKeysWhenItHasEnough(int capacity)
    {
        var map = new VelaIntMap(capacity);
        AddRegular(map, 100);
        map.Reserve(Large);
        AddRegular(map, 4096);
        AssertHomes(HomeOf(Large, 0), HomeOf(map, Large));
        AddRegular(map, 4097);
        AssertHomes(HomeOf(Large, Enough), HomeOf(map, Large));
    }

    // The place of a removed key still has it.
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(9)]
    public void GrowthForgetsTheRemovedKeys(int removed)
    {
        var map = new VelaIntMap(10);
        for (var key = 0; key < 10; key++)
        {
            map.Set(key, key);
        }

        Assert.True(map.Remove(removed));
        map.Reserve(100);
        Assert.True(IsAbsent(map, removed));
        Assert.False(map.Remove(removed));
        AssertRemovesAll(map, [.. Enumerable.Range(0, 10).Where(key => key != removed)]);
    }

    [Fact]
    public void RemovedKeysAreNotALoopWithoutAStep()
    {
        const int moving = -1;
        var map = new VelaIntMap(0);
        AddRegular(map, Enough);
        map.Set(moving, 0);

        // Each round takes the key to the place of another one, and leaves it in its old one too.
        for (var key = 2000 + Enough - 1; key >= 2000; key--)
        {
            Assert.True(map.Remove(moving));
            Assert.True(map.Remove(key));
            map.Set(moving, key);
        }

        Assert.Equal(1, map.Count);
        map.Reserve(Large * 2);
        AssertHomes(HomeOf(Large * 2, 0), HomeOf(map, Large * 2));
        Assert.Equal(2000, map.Find(moving));
    }

    [Fact]
    public void AFullMapGrowsBeforeItChangesItsHash()
    {
        // One key more than fit within the reach of a slot. A larger index has two slots for them.
        const int capacity = 1000;
        var home = HomeOf(capacity, 0);
        var larger = HomeOf(capacity * 2, 0);
        var same = Same(home, 1000000, 18).OrderBy(larger).ToArray();
        var others = Enumerable.Range(0, 2 * capacity).Where(key => Math.Abs(home(key) - home(same[0])) > 100).Take(capacity - 17);
        int[] keys = [.. same[..17], .. others, same[17]];
        var map = new VelaIntMap(capacity);
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertHomes(larger, HomeOf(map, capacity * 2));
        AssertRemovesAll(map, keys);
    }

    [Fact]
    public void AKeyWithoutAPlaceCanTakeTheOneOfARemovedKey()
    {
        const int capacity = 1000;
        var home = HomeOf(capacity, 0);
        var same = Same(home, 1000000, 18);
        var map = new VelaIntMap(capacity);
        map.Set(5, ~5);
        foreach (var key in same[..17])
        {
            map.Set(key, ~key);
        }

        Assert.True(map.Remove(5));
        map.Set(same[17], ~same[17]);
        Assert.Contains(Enumerable.Range(0, 100), key => HomeOf(map, capacity)(key) != home(key));
        AssertRemovesAll(map, same);
    }

    [Fact]
    public void AFullMapThatReusesItsHolesDoesNotGrow()
    {
        const int capacity = 1000;
        var map = new VelaIntMap(capacity);
        AddRegular(map, capacity);
        for (var key = 2000; key < 2100; key++)
        {
            Assert.True(map.Remove(key));
            map.Set(-key, key);
        }

        Assert.Equal(capacity, map.Count);
        AssertHomes(HomeOf(capacity, 0), HomeOf(map, capacity));
    }

    [Fact]
    public void ALoopAroundZeroKeepsBothPartsTogether()
    {
        const int length = Large * 2;
        var map = new VelaIntMap(Large);
        for (var key = -5000; key < 5000; key++)
        {
            map.Set(key, key);
        }

        var home = HomeOf(map, Large);
        Assert.InRange(home(1) - home(0), 1, 2);
        Assert.InRange((home(0) - home(-1) + length) % length, 1, length / 200);
    }

    // The multiplier of these steps has other low bits, which must not change the reach.
    [Theory]
    [InlineData(209)]
    [InlineData(320)]
    public void TheOrderHasItsReachWithAnyStep(int step)
    {
        var map = new VelaIntMap(Large * 2);
        AddRegular(map, Enough, step);
        var home = HomeOf(Large * 2, Enough, step);
        AssertHomes(home, HomeOf(map, Large * 2));
        foreach (var key in Same(home, 100000000, 8))
        {
            map.Set(key, key);
            Assert.InRange(map.Search(key).Passed, 0, 6);
        }
    }

    [Fact]
    public void TheLastHashDependsOnTheProcess()
    {
        var multiplier = VelaHash.Word | 31;
        var map = new VelaIntMap(1000);
        _ = AddUntilTheLastHash(map);
        AssertHash(1000);

        // The map keeps it, although no pair needs it any more.
        map.Clear();
        map.Reserve(3000);
        AssertHash(3000);

        void AssertHash(int capacity)
        {
            var home = HomeOf(map, capacity);
            for (var key = 0; key < 100; key++)
            {
                var product = (ulong)key * multiplier;
                var hash = ((product ^ (product >> 32)) * multiplier) >> 32;
                Assert.Equal((int)((hash * (ulong)capacity * 2) >> 32), home(key));
            }
        }
    }

    [Fact]
    public void TheLastHashHasNoLimit()
    {
        // All these start at the same slot, more than the ones that a multiplier can say.
        var map = new VelaIntMap(1000);
        var first = AddUntilTheLastHash(map);
        var home = HomeOf(map, 1000);
        var same = Enumerable.Range(10000000, 200000).Where(key => home(key) == home(10000000)).Take(50).ToArray();
        foreach (var key in same)
        {
            map.Set(key, ~key);
        }

        Assert.InRange(map.Search(same[^1]).Passed, 49, 200);

        // The last one is still far from its first slot when it goes.
        Assert.True(map.Remove(same[^1]));
        Assert.True(IsAbsent(map, same[^1]));
        AssertRemovesAll(map, [.. first, .. same[..^1]]);
    }

    [Fact]
    public void RemovalWithTheLastHashMovesAKeyFromFarAway()
    {
        var map = new VelaIntMap(1000);
        _ = AddUntilTheLastHash(map);
        map.Clear();

        // The first and the last key start at the same slot. The others are in their own ones, between the two.
        var home = HomeOf(map, 1000);
        var run = Enumerable.Range(500, 40).Select(slot => KeysAt(home, slot, 2)).ToArray();
        int[] keys = [.. run.Select(static pair => pair[0]), run[0][1]];
        foreach (var key in keys)
        {
            map.Set(key, ~key);
        }

        AssertRemovesAll(map, keys);
    }

    // These keys stay in one of the three hashes, or make a large map change once or twice.
    [Theory]
    [InlineData("consecutive", 0)]
    [InlineData("consecutive", Large)]
    [InlineData("around zero", 0)]
    [InlineData("around zero", Large)]
    [InlineData("step of 64", 0)]
    [InlineData("step of 46368", 0)]
    [InlineData("rows", 0)]
    [InlineData("rows", Large)]
    [InlineData("random", 0)]
    [InlineData("random", Large)]
    [InlineData("consecutive, then random", 0)]
    [InlineData("consecutive, then random", Large)]
    public void LargeMapsMatchDictionaryWithEachHash(string pattern, int capacity)
    {
        const int count = 50000;
        var random = new Random(4096);
        var numbers = Enumerable.Range(0, count * 2).Select(_ => random.Next(int.MinValue, int.MaxValue)).ToArray();
        Func<int, int> keyAt = pattern switch
        {
            "consecutive" => static i => i,
            "around zero" => static i => i - (count / 2),
            "step of 64" => static i => i * 64,
            "step of 46368" => static i => i * 46368,
            "rows" => static i => (i / 100 * 65536) + (i % 100),
            "random" => i => numbers[i],
            _ => i => i < count / 2 ? i : numbers[i],
        };
        var expected = new Dictionary<int, int>(capacity);
        var map = new VelaHashMap<int, int>(capacity);
        for (var i = 0; i < count; i++)
        {
            var key = keyAt(i);
            map[key] = expected[key] = i;
            if (i % 3 == 0)
            {
                var removed = keyAt(random.Next(i + 1));
                Assert.Equal(expected.Remove(removed), map.Remove(removed));
            }

            var other = keyAt(random.Next(count * 2));
            Assert.Equal(expected.GetValueOrDefault(other, int.MinValue), map.GetOr(other, int.MinValue));
            if (i % 12500 == 12499)
            {
                AssertContents(expected, map);
            }
        }

        expected.EnsureCapacity(Math.Max(capacity * 2, Large));
        map.Reserve(Math.Max(capacity * 2, Large));
        AssertContents(expected, map);
        foreach (var key in expected.Keys.ToArray())
        {
            Assert.True(expected.Remove(key));
            Assert.True(map.Remove(key));
            Assert.False(map.Contains(key));
        }

        map[1] = expected[1] = 1;
        AssertContents(expected, map);
    }

    // The multipliers are public, so somebody can look for keys that they put together.
    private static uint ShortHash(int key) => (uint)(((uint)key * 0x9E3779B97F4A7C10UL) >> 32);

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
        int[] keys = [.. KeysWithSmall(ShortHash).Take(100), .. KeysWithSmall(OldLongHash).Take(20_000)];
        foreach (var key in keys)
        {
            map.Set(key, key);
        }

        Assert.InRange(map.Count, 20_000, 20_100);
        Assert.InRange(AverageProbes(map, keys), 0, 4);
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
        Assert.InRange(AverageProbes(map, expected), 0, 4);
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
    public void ClearForgetsTheHolesOfAMapWithoutPairs()
    {
        var expected = new Dictionary<int, int>();
        var map = new VelaHashMap<int, int>();
        for (var key = 0; key < 4; key++)
        {
            map[key] = expected[key] = key;
        }

        for (var key = 0; key < 4; key++)
        {
            Assert.Equal(expected.Remove(key), map.Remove(key));
        }

        expected.Clear();
        map.Clear();
        for (var key = 10; key < 14; key++)
        {
            map[key] = expected[key] = key;
        }

        AssertContents(expected, map);
    }

    // At capacity 8, the keys 8, -1342177272, 21 and 42 start at slot 15, 0 and 13 at slot 0, 5 at slot 1, and 10 at slot 2.
    // The first two even have the same bits of the hash in their slots. The search of the second one finds the other in its
    // first slot, in the next one or in the third.
    [Theory]
    [InlineData(8, 0, -1_342_177_272, 5, 21, 13, 42, 10)]
    [InlineData(42, 8, -1_342_177_272, 0, 5, 21, 13, 10)]
    [InlineData(42, 21, 8, -1_342_177_272, 0, 5, 13, 10)]
    public void RemovingFromAWrappedClusterPreservesLookupsAndReuseOrderAcrossReserve(params int[] keys)
    {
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

    private static void AssertRemovesAll(VelaIntMap map, int[] keys)
    {
        Assert.Equal(keys.Length, map.Count);
        Assert.All(keys, key => Assert.False(IsAbsent(map, key)));
        foreach (var key in keys)
        {
            Assert.True(map.Remove(key));
            Assert.True(IsAbsent(map, key));
            Assert.False(map.Remove(key));
        }

        // Now the index is empty, so every search ends in its first slot.
        Assert.Equal(0, map.Count);
        Assert.All(keys.Concat(Enumerable.Range(10000, 20000)), key => Assert.Equal(0, map.Search(key).Passed));
    }

    private static double AverageProbes(VelaIntMap map, IEnumerable<int> keys) => keys.Average(key => map.Search(key).Passed);

    private static bool IsAbsent(VelaIntMap map, int key) => System.Runtime.CompilerServices.Unsafe.IsNullRef(ref map.Find(key));

    private static void AddRegular(VelaIntMap map, int count, int step = 1)
    {
        for (var key = 2000; key < 2000 + (count * step); key += step)
        {
            map.Set(key, key);
        }
    }

    /// <summary>Adds keys that are together in the golden ratio, and returns them.</summary>
    private static int[] AddUntilTheLastHash(VelaIntMap map)
    {
        var keys = Enumerable.Range(0, 100).Select(static i => i * 46368).ToArray();
        foreach (var key in keys)
        {
            map.Set(key, key);
        }

        return keys;
    }

    /// <summary>
    /// Returns some keys by the slot where their search starts, for a part of the slots, which can go past the end. The map has this
    /// capacity and its first keys are regular.
    /// </summary>
    private static Dictionary<int, int[]> KeysByHome(int capacity, int regular, int from, int count)
    {
        var home = HomeOf(capacity, regular);
        return Enumerable.Range(100000, 40 * capacity)
            .Where(key => (home(key) - from + (capacity * 2)) % (capacity * 2) < count)
            .GroupBy(home)
            .ToDictionary(static group => group.Key, static group => group.ToArray());
    }

    /// <summary>Returns the function from a key to the slot where its search starts, in a map of this capacity whose first keys are regular.</summary>
    private static Func<int, int> HomeOf(int capacity, int regular, int step = 1)
    {
        var map = new VelaIntMap(capacity);
        AddRegular(map, regular, step);
        return HomeOf(map, capacity);
    }

    private static Func<int, int> HomeOf(VelaIntMap map, int capacity) => key =>
    {
        var length = capacity * 2;
        var (slot, passed) = map.Search(key);
        return (slot - passed + length) % length;
    };

    private static void AssertHomes(Func<int, int> expected, Func<int, int> actual) =>
        Assert.All(Enumerable.Range(0, 100), key => Assert.Equal(expected(key), actual(key)));

    /// <summary>Returns a key and the next ones that start at the same slot.</summary>
    private static int[] Same(Func<int, int> home, int first, int count) => KeysAt(home, home(first), count, first);

    /// <summary>Returns the first keys, from a given one on, that start at a slot.</summary>
    private static int[] KeysAt(Func<int, int> home, int slot, int count, int first = 1000000) =>
        [.. Enumerable.Range(first, int.MaxValue - first).Where(key => home(key) == slot).Take(count)];

    /// <summary>Returns a key that starts at a slot or, if there is none because the hash leaves it empty, at the one before.</summary>
    private static int KeyForSlot(Dictionary<int, int[]> keys, int slot, int index = 0) =>
        keys.TryGetValue(slot, out var same) ? same[index] : keys[slot - 1][^2];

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
