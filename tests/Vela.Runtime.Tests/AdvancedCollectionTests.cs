using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class AdvancedCollectionTests
{
    [Fact]
    public void OrderedMap_PreservesFirstInsertionOrderWhenUpdating()
    {
        var map = new VelaOrderedMap<string, int>();
        map.Set("second", 2);
        map.Set("first", 1);
        map.Set("second", 22);

        Assert.Equal(2, map.Count);
        Assert.Equal([("second", 22), ("first", 1)], map.ToArray());
        Assert.Equal("second", map.FirstKey().Value);
        Assert.Equal("first", map.LastKey().Value);
        Assert.True(map.Remove("second"));
        Assert.Equal([("first", 1)], map.ToArray());
    }

    [Fact]
    public void MultiMap_GroupsValuesAndReturnsSnapshots()
    {
        var map = new VelaMultiMap<string, string>();
        map.Add("admins", "Ada");
        map.Add("users", "Grace");
        map.Add("admins", "Mira");

        Assert.Equal(2, map.Count);
        Assert.Equal(3, map.ValueCount());
        Assert.Equal(["Ada", "Mira"], map.GetAll("admins").ToArray());
        Assert.Equal(["admins", "users"], map.Keys().ToArray());
        Assert.True(map.Contains("admins", "Mira"));
        Assert.True(map.RemoveOne("admins", "Ada"));
        Assert.Equal(["Mira"], map.GetAll("admins").ToArray());
        Assert.True(map.RemoveAll("users"));
        Assert.Equal([("admins", "Mira")], map.ToArray());
    }

    [Fact]
    public void LruCache_TouchChangesEvictionVictim()
    {
        var cache = new VelaLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        Assert.Equal(1, cache.TryGet("a").Value);
        cache.Set("c", 3);

        Assert.Equal(2, cache.Count);
        Assert.Equal(2, cache.Capacity);
        Assert.True(cache.Contains("a"));
        Assert.False(cache.Contains("b"));
        Assert.Equal([("c", 3), ("a", 1)], cache.ToArray());
    }

    [Fact]
    public void Trie_FindsExactKeysPrefixesAndLongestMatch()
    {
        var trie = new VelaTrie<int>();
        trie.Set("car", 3);
        trie.Set("card", 4);
        trie.Set("care", 5);
        trie.Set("dog", 6);

        Assert.Equal(4, trie.Count);
        Assert.Equal(4, trie.TryGet("card").Value);
        Assert.True(trie.TryGet("ca").IsNone);
        Assert.Equal(["car", "card", "care"], trie.KeysWithPrefix("car").ToArray());
        Assert.Equal("card", trie.LongestPrefix("cardinal").Value);
        Assert.True(trie.Remove("card"));
        Assert.False(trie.Contains("card"));
        Assert.Equal([("car", 3), ("care", 5), ("dog", 6)], trie.ToArray());
    }

    [Fact]
    public void UnionFind_UnionsBySizeAndCompressesPaths()
    {
        var sets = new VelaUnionFind<string>();
        Assert.True(sets.MakeSet("a"));
        Assert.False(sets.MakeSet("a"));
        Assert.True(sets.Union("a", "b"));
        Assert.True(sets.Union("b", "c"));
        Assert.False(sets.Union("a", "c"));

        Assert.Equal(3, sets.Count);
        Assert.Equal(1, sets.SetCount());
        Assert.True(sets.Connected("a", "c"));
        Assert.False(sets.Connected("a", "missing"));
        Assert.True(sets.Find("missing").IsNone);
        Assert.Equal(sets.Find("a").Value, sets.Find("c").Value);
        Assert.Equal(["a", "b", "c"], sets.ToArray());
    }
}
