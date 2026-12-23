using System.Buffers.Binary;
using System.Text;
using Vela.Runtime;

namespace Vela.Grpc.Protobuf;

/// <summary>A message whose bytes or values are not valid. The other side sees the text.</summary>
public sealed class ProtoException(string message) : Exception(message);

/// <summary>Reads the fields of a Protobuf message in the order in which they arrive.</summary>
public ref struct ProtoReader
{
    // Protobuf implementations accept 100 levels. The limit protects the stack.
    private const int MaximumDepth = 100;

    // An empty message takes two bytes, but its record and its lists can take hundreds.
    private const int MemoryFactor = 32;
    private const long FreeMemory = 16 * 1024 * 1024;
    private const int MessagesBetweenChecks = 256;

    private readonly ReadOnlySpan<byte> _data;
    private int _position;
    private int _end;
    private int _depth;
    private int _number;
    private int _wire;
    private int _messages;
    private long _allocated;

    internal ProtoReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _end = data.Length;
    }

    /// <summary>Moves to the next field of the current message.</summary>
    /// <param name="number">The number of the field.</param>
    /// <returns><see langword="false"/> at the end of the message.</returns>
    public bool Next(out int number)
    {
        if (_position == _end)
        {
            number = 0;
            return false;
        }

        ReadTag();
        number = _number;
        return true;
    }

    /// <summary>Reads the value of the current field.</summary>
    public T Value<TCodec, T>() where TCodec : struct, IProtoCodec<T>
    {
        if (_wire != (int)TCodec.Wire)
        {
            throw new ProtoException($"The field {_number} has another type.");
        }

        return TCodec.Read(ref this);
    }

    /// <summary>Adds the current field to a list. Numbers can arrive one by one or together.</summary>
    public void Repeated<TCodec, T>(VelaVector<T> values) where TCodec : struct, IProtoCodec<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        if (TCodec.Wire == ProtoWire.Length || _wire != (int)ProtoWire.Length)
        {
            values.Append(Value<TCodec, T>());
            return;
        }

        var end = Enter();
        while (_position < _end)
        {
            values.Append(TCodec.Read(ref this));
        }

        Leave(end);
    }

    /// <summary>Adds the current field, which is an entry, to a map.</summary>
    public void Map<TKeyCodec, TKey, TValueCodec, TValue>(VelaHashMap<TKey, TValue> values)
        where TKeyCodec : struct, IProtoCodec<TKey> where TValueCodec : struct, IProtoCodec<TValue> where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(values);
        if (_wire != (int)ProtoWire.Length)
        {
            throw new ProtoException($"The field {_number} has another type.");
        }

        var end = Enter();
        var (key, value, hasKey, hasValue) = (default(TKey), default(TValue), false, false);
        while (Next(out var number))
        {
            switch (number)
            {
                case 1:
                    (key, hasKey) = (Value<TKeyCodec, TKey>(), true);
                    break;
                case 2:
                    (value, hasValue) = (Value<TValueCodec, TValue>(), true);
                    break;
                default:
                    Skip();
                    break;
            }
        }

        Leave(end);
        values.Set(hasKey ? key! : TKeyCodec.Empty, hasValue ? value! : TValueCodec.Empty);
    }

    /// <summary>Ignores the current field, which a newer version of the other side can have added.</summary>
    public void Skip()
    {
        switch (_wire)
        {
            case 0:
                Varint();
                break;
            case 1:
                Take(8);
                break;
            case 2:
                Bytes();
                break;
            case 5:
                Take(4);
                break;
            case 3:
                SkipGroup();
                break;
            default:
                throw new ProtoException("The message is not valid Protobuf.");
        }
    }

    /// <summary>Reads a whole number.</summary>
    public ulong Varint()
    {
        if (_position < _end && _data[_position] < 0x80)
        {
            return _data[_position++];
        }

        ulong value = 0;
        for (var shift = 0; shift < 70 && _position < _end; shift += 7)
        {
            var next = _data[_position++];
            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw Invalid();
    }

    /// <summary>Reads a value of an enum with <paramref name="count"/> members.</summary>
    public int Enum(int count)
    {
        var value = Varint();
        return value < (ulong)count ? (int)value : throw new ProtoException($"The field {_number} has a value that its enum does not contain.");
    }

    /// <summary>Reads four bytes.</summary>
    public uint Fixed32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>Reads eight bytes.</summary>
    public ulong Fixed64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    /// <summary>Reads a length and those bytes. They are valid only until the message has been read.</summary>
    public ReadOnlySpan<byte> Bytes() => Take(ReadLength());

    /// <summary>Reads text.</summary>
    public string Text()
    {
        try
        {
            return ProtoWriter.Utf8.GetString(Bytes());
        }
        catch (DecoderFallbackException)
        {
            throw new ProtoException($"The field {_number} is not valid UTF-8.");
        }
    }

    /// <summary>Reads a value written as text. Empty text is the default value.</summary>
    public T Parsed<T>() where T : struct, IUtf8SpanParsable<T>
    {
        var text = Bytes();
        return text.IsEmpty ? default : T.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value
            : throw new ProtoException($"The text of the field {_number} is not a {typeof(T).Name}.");
    }

    /// <summary>Starts a nested message and returns the end of the current one for <see cref="Leave"/>.</summary>
    public int Enter()
    {
        var length = ReadLength();
        if (++_depth > MaximumDepth)
        {
            throw new ProtoException($"The message is nested more than {MaximumDepth} levels.");
        }

        if (++_messages % MessagesBetweenChecks == 0)
        {
            CheckMemory();
        }

        var end = _end;
        _end = _position + length;
        return end;
    }

    /// <summary>Returns to the message that contains the current one.</summary>
    public void Leave(int end)
    {
        _end = end;
        _depth--;
    }

    /// <summary>Rejects a message that would take much more memory than its size.</summary>
    private void CheckMemory()
    {
        // The message is read on one thread and without waiting, so everything allocated since then belongs to it.
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (_messages == MessagesBetweenChecks)
        {
            _allocated = allocated;
        }
        else if (allocated - _allocated > Math.Max(FreeMemory, (long)MemoryFactor * _data.Length))
        {
            throw new ProtoException("The message has too many small parts.");
        }
    }

    private int ReadLength()
    {
        var length = Varint();
        return length <= (ulong)(_end - _position) ? (int)length : throw Invalid();
    }

    private void ReadTag()
    {
        var tag = unchecked((uint)Varint());
        if (tag < 8)
        {
            throw Invalid();
        }

        _number = (int)(tag >> 3);
        _wire = (int)(tag & 7);
    }

    // Old messages can contain groups, which end with a tag instead of starting with a length.
    private void SkipGroup()
    {
        if (++_depth > MaximumDepth)
        {
            throw new ProtoException($"The message is nested more than {MaximumDepth} levels.");
        }

        var group = _number;
        for (ReadTag(); _wire != 4; ReadTag())
        {
            Skip();
        }

        if (_number != group)
        {
            throw Invalid();
        }

        _depth--;
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (_end - _position < count)
        {
            throw Invalid();
        }

        var bytes = _data.Slice(_position, count);
        _position += count;
        return bytes;
    }

    private static ProtoException Invalid() => new("The message is not valid Protobuf.");
}
