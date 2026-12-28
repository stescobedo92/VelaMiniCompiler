using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vela.Runtime;

/// <summary>A single function's temporary integer arrays. The compiler emits a using declaration for each arena.</summary>
public ref struct VelaIntArena
{
    private int[]? _rented;
    private Span<int> _remaining;

    /// <summary>Uses a small block provided by the caller.</summary>
    public VelaIntArena(Span<int> storage) => _remaining = storage;

    /// <summary>Rents one buffer for the entire block.</summary>
    public VelaIntArena(int length)
    {
        _rented = ArrayPool<int>.Shared.Rent(length);
        _remaining = _rented.AsSpan(0, length);
    }

    /// <summary>Carves out a disjoint, zero-initialized window.</summary>
    public VelaLocalInts Take(int length)
    {
        var items = _remaining[..length];
        _remaining = _remaining[length..];
        items.Clear();
        return new VelaLocalInts(items);
    }

    /// <summary>Returns a rented buffer even on exceptional exit.</summary>
    public void Dispose()
    {
        _remaining = default;
        if (_rented is { } buffer)
        {
            _rented = null;
            ArrayPool<int>.Shared.Return(buffer, clearArray: true);
        }
    }
}

/// <summary>Scoped storage for an Int array whose identity cannot be observed.</summary>
public readonly ref struct VelaLocalInts(Span<int> items)
{
    private readonly Span<int> _items = items;

    /// <summary>Number of elements in this window.</summary>
    public int Length => _items.Length;

    /// <summary>Reads a position which the compiler has proved valid.</summary>
    public int this[int index] => _items[index];

    /// <summary>Reads an element, preserving the Vela bounds diagnostic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Get(int index, string location) => _items[Dimensions.Index(index, _items.Length, location)];

    /// <summary>Writes an element after evaluating both arguments.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, int value, string location) => _items[Dimensions.Index(index, _items.Length, location)] = value;
}

/// <summary>Single-owner boolean array. Adjacent flags share a word, so this representation must never escape.</summary>
public sealed class VelaPackedFlags
{
    private readonly ulong[] _words;

    /// <summary>Creates an array with exactly <paramref name="length"/> flags, all false.</summary>
    public VelaPackedFlags(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        _words = new ulong[((long)length + 63) / 64];
        Length = length;
    }

    /// <summary>Length in bits, excluding padding.</summary>
    public int Length { get; }

    /// <summary>Reads one flag.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Get(int index, string location)
    {
        Dimensions.Index(index, Length, location);
        return (_words[index >> 6] & (1UL << index)) != 0;
    }

    /// <summary>Updates a flag without changing other bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, bool value, string location)
    {
        Dimensions.Index(index, Length, location);
        Write(ref _words[index >> 6], 1UL << index, value);
    }

    /// <summary>
    /// Writes the same flag in positions at the same distance, going up or down, without a test for each one. Returns
    /// false, and writes nothing, when a position could be outside. The loop of the program then does the work and reports
    /// the failure in its place.
    /// </summary>
    /// <remarks>
    /// The compiler computes the positions with 64 bits. One whose operations overflow an Int is 2^31 - 56 or more, or
    /// negative, and the compiler does not pack arrays with so many elements.
    /// </remarks>
    /// <param name="first">The first position.</param>
    /// <param name="second">The position after the first one.</param>
    /// <param name="last">The last position.</param>
    /// <param name="value">The flag to write.</param>
    public bool TryFill(long first, long second, long last, bool value)
    {
        if (!VelaFlags.TryPlaces(first, second, last, Length, out var start, out var end, out var step))
        {
            return false;
        }

        Fill(start, end, step, value);
        return true;
    }

    /// <summary>Writes in the positions from <paramref name="start"/> to <paramref name="last"/>, which the array has.</summary>
    private void Fill(int start, int last, int step, bool value)
    {
        // Few writes cost less than preparing the masks.
        if (step >= 64 || last - start < 4 * step * step)
        {
            // The counter has 64 bits because it can pass the largest Int after the last write.
            ref var origin = ref MemoryMarshal.GetArrayDataReference(_words);
            for (long position = start; position <= last; position += step)
            {
                Write(ref Unsafe.Add(ref origin, (nint)(position >> 6)), 1UL << (int)position, value);
            }

            return;
        }

        var words = _words.AsSpan(start >> 6, (last >> 6) - (start >> 6) + 1);
        var pattern = 1UL;
        for (var distance = step; distance < 64; distance *= 2)
        {
            pattern |= pattern << distance;
        }

        // The positions inside a word repeat every "step" words, so there are at most 63 masks.
        Span<ulong> masks = stackalloc ulong[Math.Min(words.Length, Math.Max(1, 32 / step) * step)];
        var (offset, advance) = ((start & 63) % step, 64 % step);
        foreach (ref var mask in masks)
        {
            mask = pattern << offset;
            offset -= advance;
            offset += offset < 0 ? step : 0;
        }

        // The masks also cover what comes before the start and after the end in the outer words, which keep it.
        var (head, tail) = (words[0], words[^1]);
        for (var rest = words; !rest.IsEmpty; rest = rest[Math.Min(masks.Length, rest.Length)..])
        {
            Write(rest, masks, value);
        }

        var before = ~(ulong.MaxValue << start);
        words[0] = (head & before) | (words[0] & ~before);
        var after = ~(ulong.MaxValue >> ~last);
        words[^1] = (tail & after) | (words[^1] & ~after);
    }

    // Writes in as many words as both spans have.
    private static void Write(Span<ulong> words, ReadOnlySpan<ulong> masks, bool value)
    {
        words = words[..Math.Min(words.Length, masks.Length)];
        masks = masks[..words.Length];
        var vectors = MemoryMarshal.Cast<ulong, Vector<ulong>>(words);
        var vectorMasks = MemoryMarshal.Cast<ulong, Vector<ulong>>(masks);
        for (var index = 0; index < vectors.Length && index < vectorMasks.Length; index++)
        {
            vectors[index] = value ? vectors[index] | vectorMasks[index] : Vector.AndNot(vectors[index], vectorMasks[index]);
        }

        for (var index = vectors.Length * Vector<ulong>.Count; index < words.Length && index < masks.Length; index++)
        {
            Write(ref words[index], masks[index], value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write(ref ulong word, ulong mask, bool value) => word = value ? word | mask : word & ~mask;
}

/// <summary>Writes many flags of an array at once.</summary>
public static class VelaFlags
{
    /// <summary>Does the same as <see cref="VelaPackedFlags.TryFill"/> in an array with a byte for each flag.</summary>
    /// <param name="flags">The array to write in.</param>
    /// <param name="first">The first position.</param>
    /// <param name="second">The position after the first one.</param>
    /// <param name="last">The last position.</param>
    /// <param name="value">The flag to write.</param>
    public static bool TryFill(this VelaArray<bool> flags, long first, long second, long last, bool value)
    {
        var items = flags.Storage;
        if (!TryPlaces(first, second, last, items.Length, out var start, out var end, out var step))
        {
            return false;
        }

        if (step == 1)
        {
            items.AsSpan(start, end - start + 1).Fill(value);
            return true;
        }

        // The counter has 64 bits because it can pass the largest Int after the last write.
        for (long position = start; position <= end; position += step)
        {
            items[position] = value;
        }

        return true;
    }

    /// <summary>
    /// Finds the lowest and the highest position of a loop that goes up or down, and the distance between two of them.
    /// Returns false when one could be outside the array, or when there is no distance.
    /// </summary>
    internal static bool TryPlaces(long first, long second, long last, int length, out int start, out int end, out int step)
    {
        (start, end, step) = (0, 0, 0);
        if ((ulong)first >= (ulong)length || (ulong)last >= (ulong)length)
        {
            return false;
        }

        // Any second position is safe: a distance that goes around the 64 bits is also larger than the array.
        var (low, high, distance) = first < last ? (first, last, second - first) : (last, first, first - second);
        if (distance <= 0 || distance > high - low)
        {
            return false;
        }

        (start, end, step) = ((int)low, (int)high, (int)distance);
        return true;
    }
}
