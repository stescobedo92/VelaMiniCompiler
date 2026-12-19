using System.Buffers.Binary;
using System.Text;

namespace Vela.Runtime.Interop;

/// <summary>
/// Encodes the composite values of ABI v3 (<c>Array&lt;T&gt;</c> and <c>Option&lt;T&gt;</c> over scalar
/// <c>T</c>) into <see cref="VelaAbiBuffer"/> payloads. The wire form is little-endian and self-describing
/// only in length: arrays are an <see cref="int"/> element count followed by each element, options are one
/// presence byte followed by the element when present, and text elements are a byte count plus UTF-8 bytes.
/// Decoding is bounds-checked and rejects truncated or oversized payloads instead of trusting the sender.
/// </summary>
public static class VelaAbiCodec
{
    private const int MaximumElements = 1_000_000;
    private const int MaximumTextBytes = 16 * 1024 * 1024;

    /// <summary>Encodes an array of scalar values.</summary>
    /// <typeparam name="T">Bool, Int, UInt, Long, Float, Double, Decimal, or Text.</typeparam>
    /// <param name="values">The values to encode.</param>
    /// <returns>A buffer that owns the encoded payload.</returns>
    public static VelaAbiBuffer EncodeArray<T>(IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = values as IReadOnlyCollection<T> ?? values.ToArray();
        using var stream = new MemoryStream();
        WriteInt32(stream, list.Count);
        foreach (var value in list)
        {
            WriteElement(stream, value);
        }

        return VelaAbiBuffer.FromBytes(stream.GetBuffer().AsSpan(0, (int)stream.Length));
    }

    /// <summary>Decodes an array previously written by <see cref="EncodeArray{T}"/>.</summary>
    /// <typeparam name="T">Bool, Int, UInt, Long, Float, Double, Decimal, or Text.</typeparam>
    /// <param name="buffer">The payload to decode; ownership stays with the caller.</param>
    /// <returns>The decoded array.</returns>
    public static VelaArray<T> DecodeArray<T>(VelaAbiBuffer buffer)
    {
        var reader = new Reader(buffer.ToArray());
        var count = reader.ReadInt32();
        if (count is < 0 or > MaximumElements)
        {
            throw Malformed($"Array element count {count} is outside the permitted range.");
        }

        var values = new T[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = ReadElement<T>(ref reader);
        }

        reader.RequireEnd();
        return new VelaArray<T>(values);
    }

    /// <summary>Encodes an optional scalar value.</summary>
    /// <typeparam name="T">Bool, Int, UInt, Long, Float, Double, Decimal, or Text.</typeparam>
    /// <param name="value">The option to encode.</param>
    /// <returns>A buffer that owns the encoded payload.</returns>
    public static VelaAbiBuffer EncodeOption<T>(Option<T> value)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(value.HasValue ? (byte)1 : (byte)0);
        if (value.HasValue)
        {
            WriteElement(stream, value.Value);
        }

        return VelaAbiBuffer.FromBytes(stream.GetBuffer().AsSpan(0, (int)stream.Length));
    }

    /// <summary>Decodes an option previously written by <see cref="EncodeOption{T}"/>.</summary>
    /// <typeparam name="T">Bool, Int, UInt, Long, Float, Double, Decimal, or Text.</typeparam>
    /// <param name="buffer">The payload to decode; ownership stays with the caller.</param>
    /// <returns>The decoded option.</returns>
    public static Option<T> DecodeOption<T>(VelaAbiBuffer buffer)
    {
        var reader = new Reader(buffer.ToArray());
        var presence = reader.ReadByte();
        if (presence is not (0 or 1))
        {
            throw Malformed($"Option presence byte {presence} is not 0 or 1.");
        }

        var result = presence == 1 ? Option.Some(ReadElement<T>(ref reader)) : Option.None<T>();
        reader.RequireEnd();
        return result;
    }

    private static void WriteElement<T>(MemoryStream stream, T value)
    {
        switch (value)
        {
            case bool boolean:
                stream.WriteByte(boolean ? (byte)1 : (byte)0);
                break;
            case int int32:
                WriteInt32(stream, int32);
                break;
            case uint uint32:
                WriteUInt32(stream, uint32);
                break;
            case long int64:
                WriteInt64(stream, int64);
                break;
            case float single:
                WriteInt32(stream, BitConverter.SingleToInt32Bits(single));
                break;
            case double doubleValue:
                WriteInt64(stream, BitConverter.DoubleToInt64Bits(doubleValue));
                break;
            case decimal decimalValue:
                foreach (var part in decimal.GetBits(decimalValue))
                {
                    WriteInt32(stream, part);
                }

                break;
            case string text:
                var bytes = Encoding.UTF8.GetBytes(text);
                WriteInt32(stream, bytes.Length);
                stream.Write(bytes, 0, bytes.Length);
                break;
            default:
                throw new VelaFormatException($"Type '{typeof(T).Name}' cannot cross the Vela ABI v3 boundary.");
        }
    }

    private static T ReadElement<T>(ref Reader reader)
    {
        object value;
        if (typeof(T) == typeof(bool))
        {
            var raw = reader.ReadByte();
            if (raw is not (0 or 1))
            {
                throw Malformed($"Bool byte {raw} is not 0 or 1.");
            }

            value = raw == 1;
        }
        else if (typeof(T) == typeof(int))
        {
            value = reader.ReadInt32();
        }
        else if (typeof(T) == typeof(uint))
        {
            value = reader.ReadUInt32();
        }
        else if (typeof(T) == typeof(long))
        {
            value = reader.ReadInt64();
        }
        else if (typeof(T) == typeof(float))
        {
            value = BitConverter.Int32BitsToSingle(reader.ReadInt32());
        }
        else if (typeof(T) == typeof(double))
        {
            value = BitConverter.Int64BitsToDouble(reader.ReadInt64());
        }
        else if (typeof(T) == typeof(decimal))
        {
            var parts = new int[4];
            for (var index = 0; index < parts.Length; index++)
            {
                parts[index] = reader.ReadInt32();
            }

            try
            {
                value = new decimal(parts);
            }
            catch (ArgumentException exception)
            {
                throw Malformed("Decimal payload has invalid bits.", exception);
            }
        }
        else if (typeof(T) == typeof(string))
        {
            var length = reader.ReadInt32();
            if (length is < 0 or > MaximumTextBytes)
            {
                throw Malformed($"Text byte count {length} is outside the permitted range.");
            }

            value = Encoding.UTF8.GetString(reader.ReadBytes(length));
        }
        else
        {
            throw new VelaFormatException($"Type '{typeof(T).Name}' cannot cross the Vela ABI v3 boundary.");
        }

        return (T)value;
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static VelaFormatException Malformed(string detail, Exception? inner = null) =>
        new($"Malformed ABI v3 payload: {detail}", null, inner);

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _bytes;
        private int _offset;

        public Reader(byte[] bytes) => _bytes = bytes;

        public byte ReadByte() => ReadBytes(1)[0];

        public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(4));

        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4));

        public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(8));

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count < 0 || _offset + count > _bytes.Length)
            {
                throw Malformed("Payload ends before a value is complete.");
            }

            var slice = _bytes.Slice(_offset, count);
            _offset += count;
            return slice;
        }

        public void RequireEnd()
        {
            if (_offset != _bytes.Length)
            {
                throw Malformed("Payload has trailing bytes after the value.");
            }
        }
    }
}
