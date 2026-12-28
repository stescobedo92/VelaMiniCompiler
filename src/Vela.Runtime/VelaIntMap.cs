using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The storage of an ordinary map of Int to Int. The pairs stay next to each other, in iteration order. Only the
/// index is sparse. Each slot holds a one-based position and as many low bits of the hash as fit alongside it.
/// Most collisions therefore need no trip to the pairs. Maps of untrusted input keep their own keyed comparer.
/// </summary>
internal sealed class VelaIntMap
{
    // A new key that passes more slots than these shows that the keys follow a pattern that the short hash does not spread.
    private const int MaximumProbes = 16;

    private static readonly uint[] EmptyIndex = [0];

    private (int Key, int Value)[] _entries = [];
    private uint[] _slots = EmptyIndex;
    private int _tagBits;
    private int _used;
    private bool _isMixed;

    // Reuse the most recently removed position first, just as Dictionary does. The holes themselves link the free list.
    private BitSet? _holes;
    private int _free = -1;

    internal VelaIntMap(int capacity) => Reserve(capacity);

    internal int Count { get; private set; }

    internal int Version { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref int Find(int key)
    {
        var position = Locate(key, Hash(key));
        return ref position >= 0 ? ref _entries[position].Value : ref Unsafe.NullRef<int>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Set(int key, int value)
    {
        var hash = Hash(key);
        var position = Locate(key, hash);
        if (position >= 0)
        {
            _entries[position].Value = value;
        }
        else
        {
            Insert(key, value, hash, ~position);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int AddOr(int key, int first, int amount, string location)
    {
        var hash = Hash(key);
        var position = Locate(key, hash);
        if (position >= 0)
        {
            ref var value = ref _entries[position].Value;
            return value = VelaNumeric.Add(value, amount, location);
        }

        var added = VelaNumeric.Add(first, amount, location);
        Insert(key, added, hash, ~position);
        return added;
    }

    // The high bits choose the initial slot; the low bits identify a candidate, never a match on their own.
    // One multiplication keeps consecutive keys apart without a single collision, but leaves others, such as i * 46368, next
    // to each other. The map mixes the bits once more when it finds such keys.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Hash(int key)
    {
        var product = (uint)key * 0x9E3779B97F4A7C15UL;
        return (uint)((_isMixed ? (product ^ (product >> 32)) * 0xD6E8FEB86659FD93UL : product) >> 32);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Home(uint hash, int length) => (int)(((ulong)hash * (uint)length) >> 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Next(int slot, int length) => slot + 1 == length ? 0 : slot + 1;

    // A hit returns the position of the pair. A miss returns the complement of the empty slot, ready for insertion.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Locate(int key, uint hash)
    {
        var slots = _slots;
        var tagBits = _tagBits;
        var mask = (1u << tagBits) - 1;
        var slot = Home(hash, slots.Length);
        while (slots[slot] is var packed && packed != 0)
        {
            if (((packed ^ hash) & mask) == 0)
            {
                var position = (int)(packed >> tagBits) - 1;
                if (_entries[position].Key == key)
                {
                    return position;
                }
            }

            slot = Next(slot, slots.Length);
        }

        return ~slot;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pack(int position, uint hash, int tagBits) => ((uint)(position + 1) << tagBits) | (hash & ((1u << tagBits) - 1));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Insert(int key, int value, uint hash, int slot)
    {
        if (!_isMixed && Distance(hash, slot, _slots.Length) > MaximumProbes)
        {
            (hash, slot) = Mix(key);
        }

        int position;
        if (_free >= 0)
        {
            position = _free;
            _free = _entries[position].Value;
            _holes!.Clear(position);
        }
        else
        {
            if (_used == _entries.Length)
            {
                slot = Grow(hash);
            }

            position = _used++;
        }

        _entries[position] = (key, value);
        _slots[slot] = Pack(position, hash, _tagBits);
        Count++;
        Version++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Grow(uint hash)
    {
        Reserve(_used == 0 ? 4 : _used + 1);
        return EmptySlot(_slots, hash);
    }

    /// <summary>Changes to the longer hash, and returns it with the slot of a new key.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (uint Hash, int Slot) Mix(int key)
    {
        _isMixed = true;
        Array.Clear(_slots);
        Index(_slots, _tagBits);
        var hash = Hash(key);
        return (hash, EmptySlot(_slots, hash));
    }

    /// <summary>Returns how many slots a search passes from the initial one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Distance(uint hash, int slot, int length)
    {
        var distance = slot - Home(hash, length);
        return distance >= 0 ? distance : distance + length;
    }

    /// <summary>Puts the positions of all the pairs in an empty index.</summary>
    private void Index(uint[] slots, int tagBits)
    {
        for (var position = 0; position < _used; position++)
        {
            if (_free >= 0 && _holes!.Contains(position))
            {
                continue;
            }

            var hash = Hash(_entries[position].Key);
            slots[EmptySlot(slots, hash)] = Pack(position, hash, tagBits);
        }
    }

    private static int EmptySlot(uint[] slots, uint hash)
    {
        var slot = Home(hash, slots.Length);
        while (slots[slot] != 0)
        {
            slot = Next(slot, slots.Length);
        }

        return slot;
    }

    internal void Reserve(int capacity)
    {
        if (capacity <= _entries.Length)
        {
            return;
        }

        // Keep one empty slot even at the array size limit, so a miss always terminates.
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(capacity, Array.MaxLength);

        // Honor a first estimate exactly. Later reserve(count + 1) calls must not rebuild the index
        // for every insertion. The limit leaves room for the empty slot used to terminate a miss.
        capacity = Math.Max(capacity, (int)Math.Min(2L * _entries.Length, Array.MaxLength - 1));
        var entries = GC.AllocateUninitializedArray<(int, int)>(capacity);
        _entries.AsSpan(0, _used).CopyTo(entries);
        var slots = new uint[Math.Min(2L * capacity, Array.MaxLength)];
        var tagBits = BitOperations.LeadingZeroCount((uint)capacity);
        Index(slots, tagBits);
        _holes?.Reserve(capacity);
        _entries = entries;
        _slots = slots;
        _tagBits = tagBits;
        Version++;
    }

    internal bool Remove(int key)
    {
        var slots = _slots;
        var length = slots.Length;
        var slot = Home(Hash(key), length);
        while (slots[slot] != 0)
        {
            var position = (int)(slots[slot] >> _tagBits) - 1;
            if (_entries[position].Key == key)
            {
                (_holes ??= new BitSet(_entries.Length)).Set(position);
                _entries[position].Value = _free;
                _free = position;
                Count--;
                CloseGap(slot);
                return true;
            }

            slot = Next(slot, length);
        }

        return false;
    }

    // Only move a slot when its probe passed through the gap. The cluster can wrap around the end of the array.
    private void CloseGap(int gap)
    {
        var slots = _slots;
        var length = slots.Length;
        for (var slot = Next(gap, length); slots[slot] != 0; slot = Next(slot, length))
        {
            var position = (int)(slots[slot] >> _tagBits) - 1;
            var home = Home(Hash(_entries[position].Key), length);
            if (gap < slot ? home <= gap || home > slot : home <= gap && home > slot)
            {
                slots[gap] = slots[slot];
                gap = slot;
            }
        }

        slots[gap] = 0;
    }

    internal void Clear()
    {
        if (_used > 0)
        {
            Array.Clear(_slots);
            _holes?.Clear();
            _free = -1;
            _used = Count = 0;
        }
    }

    /// <summary>Returns how many slots a search passes before the one of each key, on average.</summary>
    internal double AverageProbes()
    {
        long probes = 0;
        for (var slot = 0; slot < _slots.Length; slot++)
        {
            if (_slots[slot] != 0)
            {
                probes += Distance(Hash(_entries[(int)(_slots[slot] >> _tagBits) - 1].Key), slot, _slots.Length);
            }
        }

        return Count == 0 ? 0 : (double)probes / Count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool MoveNext(int version, ref int position, out (int Key, int Value) current)
    {
        if (version != Version)
        {
            throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
        }

        while (position < _used)
        {
            var index = position++;
            if (_free < 0 || !_holes!.Contains(index))
            {
                current = _entries[index];
                return true;
            }
        }

        current = default;
        return false;
    }
}
