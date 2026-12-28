using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>
/// Follows a table: each step takes the low byte of a number, mixes it with the next element and looks for the result in a
/// table of 256 entries, <c>state = (state >> 8) ^ table[(state ^ item) &amp; 255]</c>. Checksums and some hashes do this.
/// </summary>
/// <remarks>
/// <para>
/// Every step waits for the one before, because its index comes from the last entry. This code keeps the entry and the rest
/// of the number apart, so a step waits only for the low byte of the entry.
/// </para>
/// <para>
/// In many tables the entry of <c>a ^ b</c> is the one of <c>a</c> mixed with the one of <c>b</c>. A step then changes each
/// byte of the number on its own, and eight steps are the mix of eight entries from tables made for that, which can be read
/// at the same time. The program looks at the table to know it, so the result is the same with any other table.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaTables
{
    private const int Entries = 256;
    private const int MinimumItems = 16;

    // Making seven tables takes as long as a few thousand steps.
    private const int MinimumItemsOfMixedSteps = 8192;

    /// <summary>Tells whether a loop has enough steps to look at the table first.</summary>
    /// <param name="count">The number of steps.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(long count) => count >= MinimumItems;

    /// <summary>Does all the steps of a loop, or none.</summary>
    /// <param name="state">The number that the steps change.</param>
    /// <param name="table">The entries, or nothing if there are not enough.</param>
    /// <param name="items">The elements of the loop, or nothing if an index is wrong.</param>
    /// <param name="isSigned">Whether the program converts the elements to a type without negative numbers.</param>
    /// <returns>Whether the steps are done. If not, the normal loop does them and reports the failure.</returns>
    public static bool TryFollow<TState, TItem>(ref TState state, Span<TState> table, Span<TItem> items, bool isSigned)
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        if (table.Length < Entries || items.IsEmpty || !BitConverter.IsLittleEndian || (isSigned && HasNegative(items)))
        {
            return false;
        }

        ref var entries = ref MemoryMarshal.GetReference(table);
        if (items.Length >= MinimumItemsOfMixedSteps && !TState.IsNegative(state) && IsMixed(table[..Entries]))
        {
            var mixed = items.Length & ~7;
            state = Mixed(state, table[..Entries], items[..mixed]);
            items = items[mixed..];
        }

        state = Each(state, ref entries, items);
        return true;
    }

    private static bool HasNegative<TItem>(ReadOnlySpan<TItem> items)
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        var all = TItem.Zero;
        ref var start = ref MemoryMarshal.GetReference(items);
        var position = 0;
        if (Vector.IsHardwareAccelerated && items.Length >= Vector<TItem>.Count)
        {
            var several = Vector<TItem>.Zero;
            for (; position <= items.Length - Vector<TItem>.Count; position += Vector<TItem>.Count)
            {
                several |= Vector.LoadUnsafe(ref start, (nuint)position);
            }

            for (var index = 0; index < Vector<TItem>.Count; index++)
            {
                all |= several[index];
            }
        }

        for (; position < items.Length; position++)
        {
            all |= items[position];
        }

        return TItem.IsNegative(all);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TState Each<TState, TItem>(TState state, ref TState table, ReadOnlySpan<TItem> items)
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        // The number is always rest ^ entry, and low is the low byte of the entry.
        var rest = state;
        var entry = TState.Zero;
        var low = 0u;
        foreach (var item in items)
        {
            var index = (nuint)((uint)(byte)(uint.CreateTruncating(rest) ^ uint.CreateTruncating(item)) ^ low);
            rest = (rest ^ entry) >> 8;

            // The place is written twice. A variable with it would be one more instruction to wait for in each step.
            entry = Unsafe.Add(ref table, index);
            low = Unsafe.As<TState, byte>(ref Unsafe.Add(ref table, index));
        }

        return rest ^ entry;
    }

    /// <summary>Whether the entry of two mixed numbers is the mix of their entries.</summary>
    private static bool IsMixed<TState>(ReadOnlySpan<TState> table)
        where TState : unmanaged, IBinaryInteger<TState>
    {
        // Each number is its lowest bit mixed with the others, so the first entry has to be zero. A negative one would keep
        // its sign when it moves.
        var isMixed = true;
        for (var index = 1; index < table.Length; index++)
        {
            isMixed &= table[index] == (table[index & (index - 1)] ^ table[index & -index]) & !TState.IsNegative(table[index]);
        }

        return isMixed;
    }

    /// <summary>Does the steps eight by eight.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SkipLocalsInit]
    private static TState Mixed<TState, TItem>(TState state, ReadOnlySpan<TState> table, ReadOnlySpan<TItem> items)
        where TState : unmanaged, IBinaryInteger<TState>
        where TItem : unmanaged, IBinaryInteger<TItem>
    {
        // The entries that a byte reaches after one step, after two, and so on until eight.
        Span<TState> tables = stackalloc TState[8 * Entries];
        table.CopyTo(tables);
        for (var index = Entries; index < tables.Length; index++)
        {
            var before = tables[index - Entries];
            tables[index] = (before >> 8) ^ table[byte.CreateTruncating(before)];
        }

        ref var start = ref MemoryMarshal.GetReference(tables);
        ref var item = ref MemoryMarshal.GetReference(items);
        ref var end = ref Unsafe.Add(ref item, items.Length);
        while (Unsafe.IsAddressLessThan(ref item, ref end))
        {
            var bytes = ulong.CreateTruncating(state);
            var first = Entry(ref start, 7, uint.CreateTruncating(bytes) ^ Low(ref item, 0)) ^ Entry(ref start, 6, uint.CreateTruncating(bytes >> 8) ^ Low(ref item, 1));
            first ^= Entry(ref start, 5, uint.CreateTruncating(bytes >> 16) ^ Low(ref item, 2)) ^ Entry(ref start, 4, uint.CreateTruncating(bytes >> 24) ^ Low(ref item, 3));
            var (fifth, sixth, seventh, eighth) = (Low(ref item, 4), Low(ref item, 5), Low(ref item, 6), Low(ref item, 7));
            if (Unsafe.SizeOf<TState>() == sizeof(ulong))
            {
                fifth ^= uint.CreateTruncating(bytes >> 32);
                sixth ^= uint.CreateTruncating(bytes >> 40);
                seventh ^= uint.CreateTruncating(bytes >> 48);
                eighth ^= uint.CreateTruncating(bytes >> 56);
            }

            state = first ^ (Entry(ref start, 3, fifth) ^ Entry(ref start, 2, sixth)) ^ (Entry(ref start, 1, seventh) ^ Entry(ref start, 0, eighth));
            item = ref Unsafe.Add(ref item, 8);
        }

        return state;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Low<TItem>(ref TItem item, int position)
        where TItem : unmanaged, IBinaryInteger<TItem> => uint.CreateTruncating(Unsafe.Add(ref item, position));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TState Entry<TState>(ref TState tables, int steps, uint index)
        where TState : unmanaged => Unsafe.Add(ref tables, (nuint)(uint)((steps * Entries) + (byte)index));
}
