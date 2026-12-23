using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Vela.Runtime;

namespace Vela.Grpc.Protobuf;

/// <summary>How the value of a field is written.</summary>
public enum ProtoWire
{
    /// <summary>A whole number that takes from 1 to 10 bytes.</summary>
    Varint = 0,

    /// <summary>Eight bytes.</summary>
    Fixed64 = 1,

    /// <summary>A length and that number of bytes.</summary>
    Length = 2,

    /// <summary>Four bytes.</summary>
    Fixed32 = 5
}

/// <summary>
/// Writes a Protobuf message from its end to its start. The length of a nested message goes before its content, so this
/// order needs neither a first pass to measure it nor a second buffer.
/// </summary>
public ref struct ProtoWriter
{
    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private byte[] _buffer;
    private int _position;
    private int _depth;

    internal ProtoWriter(int capacity)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(capacity);
        _position = _buffer.Length;
    }

    /// <summary>Gets the number of bytes written so far.</summary>
    public readonly int Count => _buffer.Length - _position;

    internal readonly ReadOnlySpan<byte> Written => _buffer.AsSpan(_position);

    internal void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        _position = 0;
    }

    /// <summary>Writes a field, unless it has the default value of its type.</summary>
    public void Field<TCodec, T>(int number, T value) where TCodec : struct, IProtoCodec<T>
    {
        if (!TCodec.IsDefault(value))
        {
            TCodec.Write(ref this, value);
            Tag(number, TCodec.Wire);
        }
    }

    /// <summary>Writes a field that can be absent. A present field is written even with its default value.</summary>
    public void Optional<TCodec, T>(int number, Option<T> value) where TCodec : struct, IProtoCodec<T>
    {
        if (value.TryGetValue(out var present))
        {
            Always<TCodec, T>(number, present);
        }
    }

    /// <summary>Writes a field even if it has its default value.</summary>
    public void Always<TCodec, T>(int number, T value) where TCodec : struct, IProtoCodec<T>
    {
        TCodec.Write(ref this, value);
        Tag(number, TCodec.Wire);
    }

    /// <summary>Writes a list. Numbers share one length, as proto3 requires.</summary>
    public void Repeated<TCodec, T>(int number, VelaVector<T> values) where TCodec : struct, IProtoCodec<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return;
        }

        var start = Count;
        for (var index = values.Count - 1; index >= 0; index--)
        {
            TCodec.Write(ref this, values[index]);
            if (TCodec.Wire == ProtoWire.Length)
            {
                Tag(number, ProtoWire.Length);
            }
        }

        if (TCodec.Wire != ProtoWire.Length)
        {
            Length(start);
            Tag(number, ProtoWire.Length);
        }
    }

    /// <summary>Writes a map as a list of entries with a key and a value.</summary>
    public void Map<TKeyCodec, TKey, TValueCodec, TValue>(int number, VelaHashMap<TKey, TValue> values)
        where TKeyCodec : struct, IProtoCodec<TKey> where TValueCodec : struct, IProtoCodec<TValue> where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var (key, value) in values)
        {
            var start = Enter();
            Always<TValueCodec, TValue>(2, value);
            Always<TKeyCodec, TKey>(1, key);
            Leave(start);
            Tag(number, ProtoWire.Length);
        }
    }

    /// <summary>Starts a nested message and returns its end for <see cref="Leave"/>.</summary>
    /// <exception cref="ProtoException">No reader would accept so many levels.</exception>
    public int Enter() => ++_depth <= ProtoReader.MaximumDepth ? Count : throw ProtoReader.TooDeep();

    /// <summary>Ends a nested message with its length.</summary>
    public void Leave(int start)
    {
        Length(start);
        _depth--;
    }

    /// <summary>Writes the length of everything written since <paramref name="start"/>.</summary>
    public void Length(int start) => Varint((ulong)(Count - start));

    /// <summary>Writes the number and the format of a field.</summary>
    public void Tag(int number, ProtoWire wire) => Varint(((ulong)(uint)number << 3) | (uint)wire);

    /// <summary>Writes a whole number, with seven bits in each byte.</summary>
    public void Varint(ulong value)
    {
        if (value < 0x80)
        {
            Take(1)[0] = (byte)value;
            return;
        }

        var target = Take((BitOperations.Log2(value) / 7) + 1);
        for (var index = 0; index < target.Length - 1; index++)
        {
            target[index] = (byte)(value | 0x80);
            value >>= 7;
        }

        target[^1] = (byte)value;
    }

    /// <summary>Writes four bytes.</summary>
    public void Fixed32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);

    /// <summary>Writes eight bytes.</summary>
    public void Fixed64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Take(8), value);

    /// <summary>Writes a length and those bytes.</summary>
    public void Bytes(scoped ReadOnlySpan<byte> value)
    {
        value.CopyTo(Take(value.Length));
        Varint((ulong)value.Length);
    }

    /// <summary>Writes text as UTF-8.</summary>
    public void Text(scoped ReadOnlySpan<char> value)
    {
        var length = Utf8.GetByteCount(value);
        Utf8.GetBytes(value, Take(length));
        Varint((ulong)length);
    }

    /// <summary>Writes a value as text, without an intermediate string.</summary>
    public void Formatted<T>(T value, ReadOnlySpan<char> format) where T : IUtf8SpanFormattable
    {
        Span<byte> text = stackalloc byte[64];
        value.TryFormat(text, out var written, format, System.Globalization.CultureInfo.InvariantCulture);
        Bytes(text[..written]);
    }

    private Span<byte> Take(int count)
    {
        if (_position < count)
        {
            Grow(count);
        }

        _position -= count;
        return _buffer.AsSpan(_position, count);
    }

    private void Grow(int count)
    {
        var written = Count;
        var larger = ArrayPool<byte>.Shared.Rent((int)Math.Max(checked(written + count), Math.Min(_buffer.Length * 2L, Array.MaxLength)));
        _buffer.AsSpan(_position).CopyTo(larger.AsSpan(larger.Length - written));
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = larger;
        _position = larger.Length - written;
    }
}
