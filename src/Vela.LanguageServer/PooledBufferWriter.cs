using System.Buffers;

namespace Vela.LanguageServer;

/// <summary>Growable <see cref="IBufferWriter{T}"/> over <see cref="ArrayPool{T}.Shared"/>, reused for every outgoing frame.</summary>
internal sealed class PooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    // A buffer grown past this by one large message goes back to the pool instead of staying pinned to the session.
    private const int MaxRetainedCapacity = 1024 * 1024;

    private readonly int _initialCapacity;
    private byte[] _buffer;
    private int _written;

    public PooledBufferWriter(int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialCapacity);
        _initialCapacity = initialCapacity;
        _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
    }

    public int WrittenCount => _written;

    /// <summary>Writable view of the bytes written so far, so reserved space can be patched after the fact.</summary>
    public Memory<byte> WrittenMemory => _buffer.AsMemory(0, _written);

    public void Reset()
    {
        _written = 0;
        if (_buffer.Length > MaxRetainedCapacity)
        {
            var oversized = _buffer;
            _buffer = ArrayPool<byte>.Shared.Rent(_initialCapacity);
            ArrayPool<byte>.Shared.Return(oversized);
        }
    }

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _buffer.Length - _written);
        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = [];
        _written = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void EnsureCapacity(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        var required = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written >= required)
        {
            return;
        }

        var target = Math.Max((long)_buffer.Length * 2, (long)_written + required);
        if (target > Array.MaxLength)
        {
            target = Array.MaxLength;
            if (target - _written < required)
            {
                throw new InvalidOperationException("Outgoing message exceeds the maximum buffer size.");
            }
        }

        var next = ArrayPool<byte>.Shared.Rent((int)target);
        _buffer.AsSpan(0, _written).CopyTo(next);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = next;
    }
}
