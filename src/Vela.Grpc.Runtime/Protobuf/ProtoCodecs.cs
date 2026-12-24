using Vela.Runtime;

namespace Vela.Grpc.Protobuf;

/// <summary>
/// Reads and writes the values of one type. The implementations are structures without data, so .NET compiles each
/// field for its codec, without virtual calls.
/// </summary>
public interface IProtoCodec<T>
{
    /// <summary>Gets how the value is written.</summary>
    static abstract ProtoWire Wire { get; }

    /// <summary>Gets the value of a field that did not arrive.</summary>
    static abstract T Empty { get; }

    /// <summary>Returns whether a field with this value can be left out.</summary>
    static abstract bool IsDefault(T value);

    /// <summary>Writes a value without its tag.</summary>
    static abstract void Write(ref ProtoWriter writer, T value);

    /// <summary>Reads a value whose tag has been read.</summary>
    static abstract T Read(ref ProtoReader reader);
}

/// <summary>Reads and writes the fields of a message.</summary>
public interface IProtoMessage<T>
{
    /// <summary>Writes the fields from the last one to the first one.</summary>
    static abstract void Write(ref ProtoWriter writer, T value);

    /// <summary>Reads fields until the end of the message.</summary>
    static abstract T Read(ref ProtoReader reader);
}

/// <summary>A message inside another one.</summary>
public readonly struct ProtoMessage<TMessage, T> : IProtoCodec<T> where TMessage : struct, IProtoMessage<T>
{
    static ProtoWire IProtoCodec<T>.Wire => ProtoWire.Length;

    static T IProtoCodec<T>.Empty
    {
        get
        {
            var empty = new ProtoReader([]);
            return TMessage.Read(ref empty);
        }
    }

    static bool IProtoCodec<T>.IsDefault(T value) => false;

    static void IProtoCodec<T>.Write(ref ProtoWriter writer, T value)
    {
        var start = writer.Enter();
        TMessage.Write(ref writer, value);
        writer.Leave(start);
    }

    static T IProtoCodec<T>.Read(ref ProtoReader reader)
    {
        var end = reader.Enter();
        var value = TMessage.Read(ref reader);
        reader.Leave(end);
        return value;
    }
}

/// <summary>A message without fields, such as a variant of an enum that has no data.</summary>
public readonly struct ProtoEmpty : IProtoMessage<bool>
{
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, bool value)
    {
    }

    /// <inheritdoc />
    public static bool Read(ref ProtoReader reader)
    {
        while (reader.Next(out _))
        {
            reader.Skip();
        }

        return true;
    }
}

/// <summary><c>Int</c> as <c>int32</c>.</summary>
public readonly struct ProtoInt : IProtoCodec<int>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Varint;
    /// <inheritdoc />
    public static int Empty => 0;
    /// <inheritdoc />
    public static bool IsDefault(int value) => value == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, int value) => writer.Varint((ulong)(long)value);
    /// <inheritdoc />
    public static int Read(ref ProtoReader reader) => unchecked((int)reader.Varint());
}

/// <summary><c>UInt</c> as <c>uint32</c>.</summary>
public readonly struct ProtoUInt : IProtoCodec<uint>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Varint;
    /// <inheritdoc />
    public static uint Empty => 0;
    /// <inheritdoc />
    public static bool IsDefault(uint value) => value == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, uint value) => writer.Varint(value);
    /// <inheritdoc />
    public static uint Read(ref ProtoReader reader) => unchecked((uint)reader.Varint());
}

/// <summary><c>Long</c> as <c>int64</c>.</summary>
public readonly struct ProtoLong : IProtoCodec<long>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Varint;
    /// <inheritdoc />
    public static long Empty => 0;
    /// <inheritdoc />
    public static bool IsDefault(long value) => value == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, long value) => writer.Varint(unchecked((ulong)value));
    /// <inheritdoc />
    public static long Read(ref ProtoReader reader) => unchecked((long)reader.Varint());
}

/// <summary><c>Bool</c> as <c>bool</c>.</summary>
public readonly struct ProtoBool : IProtoCodec<bool>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Varint;
    /// <inheritdoc />
    public static bool Empty => false;
    /// <inheritdoc />
    public static bool IsDefault(bool value) => !value;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, bool value) => writer.Varint(value ? 1UL : 0UL);
    /// <inheritdoc />
    public static bool Read(ref ProtoReader reader) => reader.Varint() != 0;
}

/// <summary><c>Float</c> as <c>float</c>.</summary>
public readonly struct ProtoFloat : IProtoCodec<float>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Fixed32;
    /// <inheritdoc />
    public static float Empty => 0;

    // Negative zero is not the default value, so its bits are compared.
    /// <inheritdoc />
    public static bool IsDefault(float value) => BitConverter.SingleToUInt32Bits(value) == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, float value) => writer.Fixed32(BitConverter.SingleToUInt32Bits(value));
    /// <inheritdoc />
    public static float Read(ref ProtoReader reader) => BitConverter.UInt32BitsToSingle(reader.Fixed32());
}

/// <summary><c>Double</c> as <c>double</c>.</summary>
public readonly struct ProtoDouble : IProtoCodec<double>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Fixed64;
    /// <inheritdoc />
    public static double Empty => 0;
    /// <inheritdoc />
    public static bool IsDefault(double value) => BitConverter.DoubleToUInt64Bits(value) == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, double value) => writer.Fixed64(BitConverter.DoubleToUInt64Bits(value));
    /// <inheritdoc />
    public static double Read(ref ProtoReader reader) => BitConverter.UInt64BitsToDouble(reader.Fixed64());
}

/// <summary><c>Text</c> as <c>string</c>.</summary>
public readonly struct ProtoText : IProtoCodec<string>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Length;
    /// <inheritdoc />
    public static string Empty => "";
    /// <inheritdoc />
    public static bool IsDefault(string value) => string.IsNullOrEmpty(value);
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, string value) => writer.Text(value);
    /// <inheritdoc />
    public static string Read(ref ProtoReader reader) => reader.Text();
}

/// <summary><c>Bytes</c> as <c>bytes</c>.</summary>
public readonly struct ProtoBytes : IProtoCodec<ReadOnlyMemory<byte>>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Length;
    /// <inheritdoc />
    public static ReadOnlyMemory<byte> Empty => default;
    /// <inheritdoc />
    public static bool IsDefault(ReadOnlyMemory<byte> value) => value.IsEmpty;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, ReadOnlyMemory<byte> value) => writer.Bytes(value.Span);
    /// <inheritdoc />
    public static ReadOnlyMemory<byte> Read(ref ProtoReader reader) => reader.Bytes().ToArray();
}

/// <summary><c>Uuid</c> as a <c>string</c>.</summary>
public readonly struct ProtoUuid : IProtoCodec<Guid>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Length;
    /// <inheritdoc />
    public static Guid Empty => default;
    /// <inheritdoc />
    public static bool IsDefault(Guid value) => value == default;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, Guid value) => writer.Formatted(value, "D");
    /// <inheritdoc />
    public static Guid Read(ref ProtoReader reader) => reader.Parsed<Guid>();
}

/// <summary><c>Date</c> as a <c>string</c> such as <c>2026-01-31</c>.</summary>
public readonly struct ProtoDate : IProtoCodec<DateOnly>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Length;
    /// <inheritdoc />
    public static DateOnly Empty => default;
    /// <inheritdoc />
    public static bool IsDefault(DateOnly value) => value == default;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, DateOnly value) => writer.Formatted(value, "yyyy-MM-dd");

    /// <inheritdoc />
    public static DateOnly Read(ref ProtoReader reader)
    {
        var text = reader.Text();
        return text.Length == 0 ? default
            : DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value) ? value
            : throw new ProtoException("A date must have the form 2026-01-31.");
    }
}

/// <summary><c>Decimal</c> as a <c>string</c>, because Protobuf has no exact decimal numbers.</summary>
public readonly struct ProtoDecimal : IProtoCodec<decimal>
{
    /// <inheritdoc />
    public static ProtoWire Wire => ProtoWire.Length;
    /// <inheritdoc />
    public static decimal Empty => 0;
    /// <inheritdoc />
    public static bool IsDefault(decimal value) => value == 0;
    /// <inheritdoc />
    public static void Write(ref ProtoWriter writer, decimal value) => writer.Formatted(value, default);

    /// <inheritdoc />
    public static decimal Read(ref ProtoReader reader)
    {
        var text = reader.Text();
        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint;
        return text.Length == 0 ? 0
            : decimal.TryParse(text, style, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value
            : throw new ProtoException("A decimal must have the form -12.50.");
    }
}

/// <summary>Completes and checks the fields of a record after reading them.</summary>
public static class ProtoFields
{
    /// <summary>Returns a message, or one with the default values if it did not arrive.</summary>
    public static T OrEmpty<TCodec, T>(Option<T> value) where TCodec : struct, IProtoCodec<T> => value.TryGetValue(out var present) ? present : TCodec.Empty;

    /// <summary>Rejects blank text.</summary>
    public static void Required(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ProtoException($"'{name}' cannot be blank.");
        }
    }

    /// <summary>Rejects blank text when there is one.</summary>
    public static void Required(string name, Option<string> value)
    {
        if (value.TryGetValue(out var present))
        {
            Required(name, present);
        }
    }

    /// <summary>Rejects long text when there is one.</summary>
    public static void MaxLength(string name, Option<string> value, int maximum)
    {
        if (value.TryGetValue(out var present))
        {
            MaxLength(name, present, maximum);
        }
    }

    /// <summary>Rejects long text.</summary>
    public static void MaxLength(string name, string value, int maximum)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > maximum)
        {
            throw new ProtoException($"'{name}' accepts at most {maximum} characters.");
        }
    }
}
