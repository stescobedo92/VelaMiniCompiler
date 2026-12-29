using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The storage of an ordinary map of Int to Int. The pairs stay next to each other, in iteration order. Only the
/// index is sparse. Each slot holds a one-based position and as many bits of the hash as fit alongside it.
/// Most collisions therefore need no trip to the pairs.
/// </summary>
/// <remarks>
/// The first hash is short and the same in every process, so somebody can choose keys that it puts together. That is why it has
/// a limit: no key is further than that from its initial slot, and no search looks beyond it. A key that does not fit changes
/// the map to another hash. Only the last one has no limit, and it depends on a secret of the process.
/// </remarks>
internal sealed class VelaIntMap
{
    // A shorter index fits in the caches of the processor, so its order hardly matters, and the golden ratio finds sooner that a
    // key is absent. With this many slots, the index and the pairs take 2 MB each.
    private const int RegularLength = 524288;

    // Between the keys of a longer step there are others that the map does not have. In order, the search for one of them finds
    // more full slots than with the golden ratio, and only from this length on the time that it saves in memory makes up for it.
    // It does not always do it in an index that is almost empty, where the golden ratio finds an empty slot at once.
    private const int SpreadLength = 1048576;

    // A map that starts with a large index looks at its keys when it has this many: enough to see several rows of most boards, and
    // few pairs to put in another slot. One that grows to such an index with more keys looks at them then.
    private const int FirstLook = 4096;

    // The map looks at this many of them to know if they are regular.
    private const int Sample = 64;

    // Each hash is a multiplier. Its low bits say how many slots a key can pass from its initial one:
    //   Golden       16  Every map starts with it.
    //   InOrder       6  For the keys of a loop, in a large map.
    //   GoldenAgain  16  After InOrder. The map does not look at its keys again until it grows.
    //   Mix           -  After Golden or GoldenAgain. It has no limit.
    // A key that must pass more slots shows that the hash does not spread the keys of the map well, so the map changes it.
    private const ulong ReachBits = 31;
    private const ulong RegularReach = 6;
    private const ulong Mixes = ReachBits;

    // The decimals of the golden ratio, multiplied by 2^64, with a reach of 16 slots.
    private const ulong Golden = 0x9E3779B97F4A7C10;

    // The same hash. The bit after the reach only tells one from the other.
    private const ulong GoldenAgain = Golden + ReachBits + 1;

    private const int NoSlot = int.MaxValue;

    private static readonly uint[] EmptyIndex = [0];

    private (int Key, int Value)[] _entries = [];
    private uint[] _slots = EmptyIndex;

    private ulong _multiplier = Golden;

    // The bits of a slot that hold the position. The ones above them are of the hash.
    private uint _positions;
    private int _used;

    // Reuse the most recently removed position first, just as Dictionary does. The holes themselves link the free list.
    private BitSet? _holes;
    private int _free = -1;

    internal VelaIntMap(int capacity) => Reserve(capacity);

    internal int Count { get; private set; }

    internal int Version { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref int Find(int key)
    {
        var position = Locate(key, Hash(key, _multiplier));
        return ref position >= 0 ? ref _entries[position].Value : ref Unsafe.NullRef<int>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Set(int key, int value)
    {
        var hash = Hash(key, _multiplier);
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
        var hash = Hash(key, _multiplier);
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

    // The high half chooses the initial slot; the low half identifies a candidate, never a match on its own.
    // The golden ratio keeps consecutive keys apart almost without collisions, but takes each one to another part of the
    // index, and leaves others, such as i * 46368, next to each other. There are two more hashes for these cases: one that
    // keeps the order of the regular keys of a large map, and one that mixes the bits once more for any others.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Hash(int key, ulong multiplier)
    {
        var product = (uint)key * multiplier;
        return IsMixed(multiplier) ? (product ^ (product >> 32)) * multiplier : product;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Home(ulong hash, int length) => (int)(((hash >> 32) * (uint)length) >> 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Next(int slot, int length) => slot + 1 == length ? 0 : slot + 1;

    /// <summary>Returns how many slots a search passes from the initial one, also around the end of the array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Passed(ulong hash, int slot, int length)
    {
        var passed = slot - Home(hash, length);
        return passed >= 0 ? passed : passed + length;
    }

    // A hit returns the position of the pair. A miss returns the complement of the empty slot, ready for insertion, or that of
    // NoSlot if there is none within reach. Almost all searches end in the first three slots. A count of the slots that they
    // pass would take a noticeable part of their time, so only the others do it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Locate(int key, ulong hash)
    {
        var slots = _slots;
        var slot = Home(hash, slots.Length);
        if (EndsAt(slot, slots[slot], key, hash, out var result))
        {
            return result;
        }

        slot = Next(slot, slots.Length);
        if (EndsAt(slot, slots[slot], key, hash, out result))
        {
            return result;
        }

        slot = Next(slot, slots.Length);
        return EndsAt(slot, slots[slot], key, hash, out result) ? result : LocateFar(key, hash, slot);
    }

    /// <summary>Goes on with a search after its third slot, within the reach of the hash.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int LocateFar(int key, ulong hash, int slot)
    {
        var slots = _slots;
        for (var left = Reach(_multiplier) - 2; left > 0; left--)
        {
            slot = Next(slot, slots.Length);
            if (EndsAt(slot, slots[slot], key, hash, out var result))
            {
                return result;
            }
        }

        return ~NoSlot;
    }

    /// <summary>Returns whether a search ends in a slot, because it is empty or has the key.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool EndsAt(int slot, uint packed, int key, ulong hash, out int result)
    {
        if (packed == 0)
        {
            result = ~slot;
            return true;
        }

        result = (int)(packed & _positions) - 1;
        return (packed ^ (uint)hash) <= _positions && _entries[result].Key == key;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pack(int position, ulong hash, uint positions) => (uint)(position + 1) | ((uint)hash & ~positions);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Insert(int key, int value, ulong hash, int slot)
    {
        var position = _free;
        if (position < 0 && (_used == _entries.Length || _used == FirstLook))
        {
            (hash, slot) = Grow(key);
        }
        else if (slot == NoSlot)
        {
            (hash, slot) = ChangeHash(key);
        }

        if (position >= 0)
        {
            _free = _entries[position].Value;
            _holes!.Clear(position);
        }
        else
        {
            position = _used++;
        }

        _entries[position] = (key, value);
        _slots[slot] = Pack(position, hash, _positions);
        Count++;
        Version++;
    }

    /// <summary>Grows a full map, or looks at the first keys of a large one. Returns the hash and the slot of a new key.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (ulong Hash, int Slot) Grow(int key)
    {
        if (_used == _entries.Length)
        {
            Reserve(_used == 0 ? 4 : _used + 1);
        }
        else if (_multiplier == Golden && TryInOrder(_slots.Length, out var inOrder))
        {
            ClearPairs();
            _multiplier = Index(_slots, _positions, inOrder);
        }

        var hash = Hash(key, _multiplier);
        var slot = EmptySlot(_slots, hash, _multiplier);
        return _slots[slot] == 0 ? (hash, slot) : ChangeHash(key);
    }

    /// <summary>Changes the hash until a new key fits. Returns its hash and its slot.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (ulong Hash, int Slot) ChangeHash(int key)
    {
        while (true)
        {
            var next = NextHash(_multiplier);
            Array.Clear(_slots);
            _multiplier = Index(_slots, _positions, next);
            var hash = Hash(key, _multiplier);
            var slot = EmptySlot(_slots, hash, _multiplier);
            if (_slots[slot] == 0)
            {
                return (hash, slot);
            }
        }
    }

    // Keys that only look regular, such as the cells of a few rows, do not fit in order. The golden ratio still suits them.
    private static ulong NextHash(ulong multiplier) =>
        (multiplier & ReachBits) == RegularReach ? GoldenAgain : VelaHash.Word | Mixes;

    /// <summary>Chooses the first hash to try in a larger index.</summary>
    private ulong ChooseHash(int length)
    {
        if (_used >= FirstLook && TryInOrder(length, out var inOrder))
        {
            return inOrder;
        }

        return IsMixed(_multiplier) ? _multiplier : Golden;
    }

    /// <summary>Returns whether an index of this length should keep the keys in order, and the hash that does it.</summary>
    private bool TryInOrder(int length, out ulong multiplier)
    {
        multiplier = 0;
        if (length < RegularLength || !AreKeysRegular(out var step) || (length < SpreadLength && Math.Abs(step) != 1))
        {
            return false;
        }

        multiplier = InOrder(length, step);
        return true;
    }

    /// <summary>
    /// Returns whether the keys are the ones of a loop with a constant step, in order. About one in seven can be missing,
    /// and one in a hundred can be any other key.
    /// </summary>
    private bool AreKeysRegular(out long step)
    {
        // The first keys of a map are often special cases, so three in the middle say which is the step. It is the shorter one,
        // in case the key between two of them is missing. A removed key counts too, and can be in several places.
        var middle = _used / 2;
        long origin = _entries[middle].Key;
        step = long.MinMagnitude(origin - _entries[middle - 1].Key, _entries[middle + 1].Key - origin);
        var followed = 0;
        var expected = 0;
        for (var i = 0; i < Sample - 1; i++)
        {
            var position = (int)((long)i * (_used - 1) / (Sample - 1));
            long key = _entries[position].Key;
            followed += _entries[position + 1].Key - key == step ? 1 : 0;
            var distance = (long)position - middle;
            var margin = Math.Abs(step) * ((Math.Abs(distance) / 5) + 4);
            var line = origin + (step * distance);
            expected += key >= line - margin && key <= line + margin ? 1 : 0;
        }

        return step != 0 && followed >= Sample * 3 / 4 && expected >= Sample - 3;
    }

    /// <summary>Puts the positions of all the pairs in an empty index. Returns the first hash with which all of them fit.</summary>
    private ulong Index(uint[] slots, uint positions, ulong multiplier)
    {
        while (!TryIndex(slots, positions, multiplier))
        {
            multiplier = NextHash(multiplier);
            Array.Clear(slots);
        }

        return multiplier;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryIndex(uint[] slots, uint positions, ulong multiplier)
    {
        var entries = _entries.AsSpan(0, _used);
        var holes = _free >= 0 ? _holes : null;
        for (var position = 0; position < entries.Length; position++)
        {
            if (holes is not null && holes.Contains(position))
            {
                continue;
            }

            var hash = Hash(entries[position].Key, multiplier);
            var slot = Home(hash, slots.Length);
            if (slots[slot] != 0)
            {
                slot = EmptySlot(slots, hash, multiplier);
                if (slots[slot] != 0)
                {
                    return false;
                }
            }

            slots[slot] = Pack(position, hash, positions);
        }

        return true;
    }

    /// <summary>Empties the index of a large map with few pairs, without a visit to the rest of its memory.</summary>
    private void ClearPairs()
    {
        for (var position = 0; position < _used; position++)
        {
            // There is no empty slot between the initial one of a key and its own.
            var slot = Home(Hash(_entries[position].Key, _multiplier), _slots.Length);
            for (; _slots[slot] != 0; slot = Next(slot, _slots.Length))
            {
                _slots[slot] = 0;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsMixed(ulong multiplier) => (multiplier & ReachBits) == Mixes;

    // No key is further than this from its initial slot, so a search can stop there although the next slot is not empty.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Reach(ulong multiplier) =>
        IsMixed(multiplier) ? int.MaxValue : (int)(multiplier & ReachBits);

    /// <summary>Returns the first empty slot for a hash, or the last one within reach.</summary>
    private static int EmptySlot(uint[] slots, ulong hash, ulong multiplier)
    {
        var slot = Home(hash, slots.Length);
        for (var left = Reach(multiplier); slots[slot] != 0 && left > 0; left--)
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
        var positions = uint.MaxValue >> BitOperations.LeadingZeroCount((uint)capacity);
        var multiplier = _used == 0 && _multiplier == Golden ? Golden : Index(slots, positions, ChooseHash(slots.Length));
        _holes?.Reserve(capacity);
        _entries = entries;
        _slots = slots;
        _multiplier = multiplier;
        _positions = positions;
        Version++;
    }

    internal bool Remove(int key)
    {
        var slots = _slots;
        var slot = Home(Hash(key, _multiplier), slots.Length);
        for (var left = Reach(_multiplier); slots[slot] != 0 && left >= 0; left--)
        {
            var position = (int)(slots[slot] & _positions) - 1;
            if (_entries[position].Key == key)
            {
                (_holes ??= new BitSet(_entries.Length)).Set(position);
                _entries[position].Value = _free;
                _free = position;
                Count--;
                CloseGap(slot);
                return true;
            }

            slot = Next(slot, slots.Length);
        }

        return false;
    }

    // Only move a slot when its probe passed through the gap. No key that is out of reach of the gap can have done so.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CloseGap(int gap)
    {
        var slots = _slots;
        var reach = Reach(_multiplier);
        var slot = gap;
        for (var distance = 1; distance <= reach; distance++)
        {
            slot = Next(slot, slots.Length);
            var packed = slots[slot];
            if (packed == 0)
            {
                break;
            }

            var hash = Hash(_entries[(int)(packed & _positions) - 1].Key, _multiplier);
            if (Passed(hash, slot, slots.Length) >= distance)
            {
                slots[gap] = packed;
                gap = slot;
                distance = 0;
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
            _used = 0;
            Count = 0;
        }
    }

    /// <summary>For tests: returns the slot where the search of a key ends, and how many it passes before that one.</summary>
    internal (int Slot, int Passed) Search(int key)
    {
        var hash = Hash(key, _multiplier);
        var position = Locate(key, hash);
        if (position == ~NoSlot)
        {
            return (NoSlot, Reach(_multiplier));
        }

        var slot = ~position;
        if (position >= 0)
        {
            slot = Home(hash, _slots.Length);
            while ((int)(_slots[slot] & _positions) - 1 != position)
            {
                slot = Next(slot, _slots.Length);
            }
        }

        return (slot, Passed(hash, slot, _slots.Length));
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

    /// <summary>
    /// Returns the hash of regular keys, which is proportional to them. A loop over the keys i * step then reads the index in
    /// order, and goes back to its start if the map has more steps than fit.
    /// </summary>
    private static ulong InOrder(int length, long step)
    {
        // With 1.6 slots for each step, the search of an absent key soon finds an empty slot, and there is still room for the
        // whole loop although a fifth of its keys are missing.
        var turn = Math.Abs(step) * (length / 1.618);
        var multiplier = (ulong)(ulong.MaxValue / turn);

        // The slots of near keys are next to each other, so the bits of the hash in them must tell those keys apart. With a low
        // half of -2^24, they are the low bits of the key. The hash takes a negative key as that number plus 2^32, so this also
        // leaves 1/256 of the index between -1 and 0. A small multiplier would lose too much of its value.
        if (multiplier >= 1UL << 37)
        {
            multiplier = (multiplier & ~(ulong)uint.MaxValue) | 0xFF000000;
        }

        return (multiplier & ~ReachBits) | RegularReach;
    }
}
