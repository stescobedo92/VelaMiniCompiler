using System.Buffers;
using System.Runtime.CompilerServices;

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
public sealed class VelaPackedFlags(int length)
{
    private readonly ulong[] _words = new ulong[((long)length + 63) / 64];

    /// <summary>Length in bits, excluding padding.</summary>
    public int Length { get; } = length;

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
        ref var word = ref _words[index >> 6];
        var mask = 1UL << index;
        word = value ? word | mask : word & ~mask;
    }
}
