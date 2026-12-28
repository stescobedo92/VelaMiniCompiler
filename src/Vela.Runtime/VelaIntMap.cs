using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The storage of an ordinary map of Int to Int. The pairs stay next to each other, in iteration order. Only the
/// index is sparse. Each slot holds a one-based position and as many low bits of the hash as fit alongside it.
/// Most collisions therefore need no trip to the pairs.
/// </summary>
/// <remarks>
/// The first hash is short and the same in every process, so somebody can choose keys that it puts together. While the map
/// uses it, no key is more than <see cref="MaximumProbes"/> slots after its initial one, and no search looks further. A key
/// that does not fit changes the map to a hash that depends on a secret of the process.
/// </remarks>
internal sealed class VelaIntMap
{
    private const int MaximumProbes = 16;

    // What a search returns when the short hash has no place for the key. It is the complement of a slot that no index has.
    private const int NoPlace = ~int.MaxValue;

    private static readonly uint[] EmptyIndex = [0];

    private (int Key, int Value)[] _entries = [];
    private uint[] _slots = EmptyIndex;
    private int _tagBits;
    private int _used;

    // Zero while the map uses the short hash.
    private ulong _multiplier;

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
    // to each other.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Hash(int key)
    {
        var product = (uint)key * 0x9E3779B97F4A7C15UL;
        var multiplier = _multiplier;
        return (uint)((multiplier == 0 ? product : (product ^ (product >> 32)) * multiplier) >> 32);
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
        var probes = 0;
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

            if (++probes > MaximumProbes && _multiplier == 0)
            {
                return NoPlace;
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
        if (slot == ~NoPlace || (_free < 0 && _used == _entries.Length))
        {
            (hash, slot) = MakePlace(key);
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
            position = _used++;
        }

        _entries[position] = (key, value);
        _slots[slot] = Pack(position, hash, _tagBits);
        Count++;
        Version++;
    }

    /// <summary>Makes room for a new key in the pairs and in the index, and returns its hash and its slot.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (uint Hash, int Slot) MakePlace(int key)
    {
        if (_free < 0 && _used == _entries.Length)
        {
            Reserve(_used == 0 ? 4 : _used + 1);
        }

        var hash = Hash(key);
        var slot = EmptySlot(_slots, hash);
        if (slot < 0)
        {
            _multiplier = VelaHash.Word;
            Array.Clear(_slots);
            Index(_slots, _tagBits);
            hash = Hash(key);
            slot = EmptySlot(_slots, hash);
        }

        return (hash, slot);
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
            var slot = EmptySlot(slots, hash);
            if (slot < 0)
            {
                _multiplier = VelaHash.Word;
                Array.Clear(slots);
                position = -1;
                continue;
            }

            slots[slot] = Pack(position, hash, tagBits);
        }
    }

    /// <summary>Returns the slot of a new key, or a negative number when the short hash has no place for it.</summary>
    private int EmptySlot(uint[] slots, uint hash)
    {
        var slot = Home(hash, slots.Length);
        var probes = 0;
        while (slots[slot] != 0)
        {
            if (++probes > MaximumProbes && _multiplier == 0)
            {
                return -1;
            }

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
        _holes?.Reserve(capacity);
        Index(slots, tagBits);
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
        for (var probes = 0; slots[slot] != 0 && (probes <= MaximumProbes || _multiplier != 0); probes++)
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
    // With the short hash, no key further from the gap than the limit can pass through it.
    private void CloseGap(int gap)
    {
        var slots = _slots;
        var length = slots.Length;
        var probes = 0;
        for (var slot = Next(gap, length); slots[slot] != 0 && (++probes <= MaximumProbes || _multiplier != 0); slot = Next(slot, length))
        {
            var position = (int)(slots[slot] >> _tagBits) - 1;
            var home = Home(Hash(_entries[position].Key), length);
            if (gap < slot ? home <= gap || home > slot : home <= gap && home > slot)
            {
                slots[gap] = slots[slot];
                gap = slot;
                probes = 0;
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
                var distance = slot - Home(Hash(_entries[(int)(_slots[slot] >> _tagBits) - 1].Key), _slots.Length);
                probes += distance >= 0 ? distance : distance + _slots.Length;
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
