using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vela.Runtime;

/// <summary>
/// An exact moment, as the microseconds since 1970 in UTC. PostgreSQL and DuckDB keep the same precision, so a value that
/// goes through a database comes back equal. The smaller part that a clock gives is discarded.
/// </summary>
[JsonConverter(typeof(VelaInstantConverter))]
public readonly struct VelaInstant : IEquatable<VelaInstant>, IComparable<VelaInstant>, ISpanFormattable
{
    /// <summary>The characters of <c>2026-12-23T10:00:00.000000Z</c>.</summary>
    internal const int MaximumLength = 27;

    private const long MicrosecondsPerSecond = 1_000_000;

    // From the first moment of the year 1 to the last one of the year 9999, like Date.
    private static readonly long Minimum = -DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerMicrosecond;
    private static readonly long Maximum = (DateTime.MaxValue.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMicrosecond;

    private readonly long _microseconds;

    private VelaInstant(long microseconds) => _microseconds = microseconds;

    /// <summary>Gets the microseconds since 1970, which have the same order as the moments.</summary>
    internal long Microseconds => _microseconds;

    /// <summary>Gives the moment of the clock of the system.</summary>
    public static VelaInstant Now() => FromUtc(DateTime.UtcNow);

    /// <summary>Gives the moment of a date and time that is already in UTC.</summary>
    public static VelaInstant FromUtc(DateTime utc) =>
        new((utc.Ticks / TimeSpan.TicksPerMicrosecond) - (DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerMicrosecond));

    /// <summary>Gives the moment as a .NET date and time in UTC.</summary>
    public DateTime ToUtc() => DateTime.UnixEpoch.AddTicks(_microseconds * TimeSpan.TicksPerMicrosecond);

    /// <summary>Gives the moment that is some microseconds after 1970, or None outside the years 1 to 9999.</summary>
    public static Option<VelaInstant> FromMicroseconds(long microseconds) => microseconds >= Minimum && microseconds <= Maximum
        ? Option.Some(new VelaInstant(microseconds)) : Option.None<VelaInstant>();

    /// <summary>Gives the moment that is some milliseconds after 1970.</summary>
    public static VelaInstant FromUnixMilliseconds(long milliseconds, string sourceLocation) =>
        default(VelaInstant).Add(milliseconds, TimeSpan.MicrosecondsPerMillisecond, sourceLocation);

    /// <summary>Gives the whole milliseconds since 1970. It is negative before that year.</summary>
    public long ToUnixMilliseconds() => FloorDivide(_microseconds, TimeSpan.MicrosecondsPerMillisecond);

    /// <summary>Adds milliseconds, which can be negative.</summary>
    public VelaInstant AddMilliseconds(long count, string sourceLocation) => Add(count, TimeSpan.MicrosecondsPerMillisecond, sourceLocation);

    /// <summary>Adds seconds, which can be negative.</summary>
    public VelaInstant AddSeconds(long count, string sourceLocation) => Add(count, MicrosecondsPerSecond, sourceLocation);

    /// <summary>Adds days of 24 hours, which can be negative.</summary>
    public VelaInstant AddDays(long count, string sourceLocation) => Add(count, TimeSpan.MicrosecondsPerDay, sourceLocation);

    /// <summary>Gives the whole milliseconds from this moment to a later one. It is negative for an earlier one.</summary>
    public long MillisecondsTo(VelaInstant end) => (end._microseconds - _microseconds) / TimeSpan.MicrosecondsPerMillisecond;

    /// <summary>Gives the whole seconds from this moment to a later one. It is negative for an earlier one.</summary>
    public long SecondsTo(VelaInstant end) => (end._microseconds - _microseconds) / MicrosecondsPerSecond;

    private VelaInstant Add(long count, long unit, string sourceLocation)
    {
        // The range has fewer than 2^59 microseconds, so the sum of two valid distances fits in a Long.
        var distance = Math.BigMul(count, unit);
        return distance >= Minimum - _microseconds && distance <= Maximum - _microseconds
            ? new VelaInstant(_microseconds + (long)distance)
            : throw new VelaOverflowException("instant outside the years 1 to 9999", sourceLocation);
    }

    private static long FloorDivide(long value, long divisor) => (value / divisor) - (value % divisor < 0 ? 1 : 0);

    /// <summary>
    /// Reads a moment of ISO 8601 with its offset, such as <c>2026-12-23T10:00:00Z</c> or <c>2026-12-23 10:00:00.25-06:00</c>.
    /// A text without offset is not a moment, and gives None.
    /// </summary>
    public static Option<VelaInstant> Parse(ReadOnlySpan<char> text)
    {
        // yyyy-MM-ddTHH:mm
        if (text.Length < 17 || text[4] != '-' || text[7] != '-' || text[10] is not ('T' or 't' or ' ') || text[13] != ':'
            || !TryDigits(text[..4], out var year) || !TryDigits(text[5..7], out var month) || !TryDigits(text[8..10], out var day)
            || !TryDigits(text[11..13], out var hour) || !TryDigits(text[14..16], out var minute)
            || year == 0 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59)
        {
            return Option.None<VelaInstant>();
        }

        text = text[16..];
        var second = 0;
        if (text[0] == ':')
        {
            if (text.Length < 4 || !TryDigits(text[1..3], out second) || second > 59)
            {
                return Option.None<VelaInstant>();
            }

            text = text[3..];
        }

        var fraction = 0;
        if (text[0] is '.' or ',')
        {
            var digits = text[1..].IndexOfAnyExceptInRange('0', '9');
            if (digits is < 1 or > 9)
            {
                return Option.None<VelaInstant>();
            }

            _ = TryDigits(text.Slice(1, Math.Min(digits, 6)), out fraction);
            for (var missing = digits; missing < 6; missing++)
            {
                fraction *= 10;
            }

            text = text[(digits + 1)..];
        }

        return TryOffset(text, out var offset)
            ? FromMicroseconds(FromUtc(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc))._microseconds
                + fraction - (offset * 60 * MicrosecondsPerSecond))
            : Option.None<VelaInstant>();
    }

    /// <summary>Reads <c>Z</c>, <c>+hh</c>, <c>+hhmm</c> or <c>+hh:mm</c> as minutes.</summary>
    private static bool TryOffset(ReadOnlySpan<char> text, out int minutes)
    {
        minutes = 0;
        if (text is "Z" or "z")
        {
            return true;
        }

        if (text.Length is not (3 or 5 or 6) || text[0] is not ('+' or '-') || !TryDigits(text[1..3], out var hours)
            || (text.Length > 3 && !TryDigits(text[^2..], out minutes)) || (text.Length == 6 && text[3] != ':') || hours > 23 || minutes > 59)
        {
            return false;
        }

        minutes = (text[0] == '-' ? -1 : 1) * ((hours * 60) + minutes);
        return true;
    }

    private static bool TryDigits(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        foreach (var character in text)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }

            value = (value * 10) + (character - '0');
        }

        return true;
    }

    /// <summary>Writes ISO 8601 in UTC, without fraction, or with three or six digits when the moment needs them.</summary>
    public bool TryFormat(Span<char> destination, out int charsWritten)
    {
        var part = _microseconds % MicrosecondsPerSecond;
        return TryFormat(destination, out charsWritten, part == 0 ? "yyyy-MM-ddTHH:mm:ssZ"
            : part % TimeSpan.MicrosecondsPerMillisecond == 0 ? "yyyy-MM-ddTHH:mm:ss.fffZ" : "yyyy-MM-ddTHH:mm:ss.ffffffZ");
    }

    private bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) =>
        ToUtc().TryFormat(destination, out charsWritten, format, CultureInfo.InvariantCulture);

    bool ISpanFormattable.TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        TryFormat(destination, out charsWritten);

    /// <inheritdoc />
    public override string ToString()
    {
        Span<char> text = stackalloc char[MaximumLength];
        _ = TryFormat(text, out var length);
        return new string(text[..length]);
    }

    string IFormattable.ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <summary>Writes always six digits after the second, so that the order of the texts is the order of the moments.</summary>
    public string ToSortableText()
    {
        Span<char> text = stackalloc char[MaximumLength];
        _ = TryFormat(text, out var length, "yyyy-MM-ddTHH:mm:ss.ffffffZ");
        return new string(text[..length]);
    }

    /// <inheritdoc />
    public bool Equals(VelaInstant other) => _microseconds == other._microseconds;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is VelaInstant other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _microseconds.GetHashCode();

    /// <inheritdoc />
    public int CompareTo(VelaInstant other) => _microseconds.CompareTo(other._microseconds);

    /// <summary>Tells whether two moments are the same.</summary>
    public static bool operator ==(VelaInstant left, VelaInstant right) => left._microseconds == right._microseconds;

    /// <summary>Tells whether two moments are different.</summary>
    public static bool operator !=(VelaInstant left, VelaInstant right) => left._microseconds != right._microseconds;

    /// <summary>Tells whether a moment is before another one.</summary>
    public static bool operator <(VelaInstant left, VelaInstant right) => left._microseconds < right._microseconds;

    /// <summary>Tells whether a moment is before another one or the same.</summary>
    public static bool operator <=(VelaInstant left, VelaInstant right) => left._microseconds <= right._microseconds;

    /// <summary>Tells whether a moment is after another one.</summary>
    public static bool operator >(VelaInstant left, VelaInstant right) => left._microseconds > right._microseconds;

    /// <summary>Tells whether a moment is after another one or the same.</summary>
    public static bool operator >=(VelaInstant left, VelaInstant right) => left._microseconds >= right._microseconds;
}

/// <summary>Reads and writes an instant as the text of ISO 8601.</summary>
public sealed class VelaInstantConverter : JsonConverter<VelaInstant>
{
    /// <inheritdoc />
    public override VelaInstant Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // Every escaped character has six bytes. A longer text is not an instant.
        Span<char> text = stackalloc char[64];
        return reader.TokenType == JsonTokenType.String && !reader.HasValueSequence && reader.ValueSpan.Length <= text.Length
            && VelaInstant.Parse(text[..reader.CopyString(text)]) is { HasValue: true, Value: var value }
            ? value
            : throw new JsonException();
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, VelaInstant value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<char> text = stackalloc char[VelaInstant.MaximumLength];
        _ = value.TryFormat(text, out var length);
        writer.WriteStringValue(text[..length]);
    }
}
