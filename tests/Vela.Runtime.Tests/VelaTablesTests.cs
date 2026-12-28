using System.Numerics;
using Xunit;

namespace Vela.Runtime.Tests;

public sealed class VelaTablesTests
{
    private static readonly int[] _counts = [1, 7, 16, 100, 8191, 8192, 8199, 20000];

    private static TState Follow<TState, TItem>(TState state, TState[] table, TItem[] items)
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        foreach (var item in items)
        {
            state = (state >> 8) ^ table[byte.CreateTruncating(state) ^ byte.CreateTruncating(item)];
        }

        return state;
    }

    /// <summary>Returns a table in which the entry of two mixed numbers is the mix of their entries.</summary>
    private static T[] MixedTable<T>(Random random, bool canBeNegative)
        where T : unmanaged, IBinaryInteger<T>
    {
        var table = new T[256];
        for (var bit = 1; bit < 256; bit *= 2)
        {
            var entry = T.CreateTruncating(random.NextInt64(long.MinValue, long.MaxValue));
            entry = !canBeNegative && T.IsNegative(entry) ? ~entry : entry;
            for (var index = 0; index < bit; index++)
            {
                table[bit + index] = table[index] ^ entry;
            }
        }

        return table;
    }

    private static void Compare<TState, TItem>(TState state, TState[] table, TItem[] items)
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        var followed = state;
        Assert.True(VelaTables.TryFollow(ref followed, table.AsSpan(), items.AsSpan(), isSigned: false));
        Assert.Equal(Follow(state, table, items), followed);
    }

    private static void CompareAll<TState, TItem>()
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        var random = new Random(14);
        foreach (var count in _counts)
        {
            var items = Enumerable.Range(0, count).Select(_ => TItem.CreateTruncating(random.NextInt64(long.MinValue, long.MaxValue))).ToArray();
            foreach (var state in new[] { TState.Zero, TState.One, TState.CreateTruncating(long.MaxValue), TState.CreateTruncating(0x123456789ABCDEF0), TState.CreateTruncating(-1) })
            {
                Compare(state, MixedTable<TState>(random, canBeNegative: false), items);
                Compare(state, MixedTable<TState>(random, canBeNegative: true), items);
                Compare(state, [.. Enumerable.Range(0, 256).Select(_ => TState.CreateTruncating(random.NextInt64(long.MinValue, long.MaxValue)))], items);

                // One entry is enough for a table to be another one.
                var changed = MixedTable<TState>(random, canBeNegative: false);
                changed[random.Next(3) * 127] ^= TState.One;
                Compare(state, changed, items);
            }
        }
    }

    [Fact]
    public void TheStepsAreTheOnesOfTheLoop()
    {
        CompareAll<uint, uint>();
        CompareAll<uint, int>();
        CompareAll<int, int>();
        CompareAll<long, long>();
        CompareAll<long, int>();
    }

    [Fact]
    public void NothingChangesWhenAStepCouldFail()
    {
        var table = new uint[256];
        table.AsSpan().Fill(3);
        var state = 77u;
        Assert.False(VelaTables.TryFollow(ref state, table.AsSpan(0, 255), new int[20].AsSpan(), isSigned: true));
        Assert.False(VelaTables.TryFollow(ref state, table.AsSpan(), Span<int>.Empty, isSigned: true));
        for (var place = 0; place < 40; place++)
        {
            var items = new int[40];
            items[place] = -1;
            Assert.False(VelaTables.TryFollow(ref state, table.AsSpan(), items.AsSpan(), isSigned: true));
            Assert.Equal(77u, state);
        }

        Assert.True(VelaTables.TryFollow(ref state, table.AsSpan(), new int[40].AsSpan(), isSigned: true));
        Assert.NotEqual(77u, state);
    }
}
