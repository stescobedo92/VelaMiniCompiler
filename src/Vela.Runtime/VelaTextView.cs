using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The operations of <see cref="VelaTextOperations"/> on a part of a text. Generated code uses them when the program
/// only reads the part, so no text is created for it. The results and the failures are the same ones.
/// </summary>
public static class VelaTextView
{
    /// <summary>Returns a part of a text.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<char> Slice(ReadOnlySpan<char> value, int start, int length, string sourceLocation)
    {
        if (start < 0 || length < 0 || start > value.Length - length)
        {
            ThrowOutOfRange(start, value.Length, sourceLocation);
        }

        return value.Slice(start, length);
    }

    /// <summary>Leaves out the spaces of both ends.</summary>
    public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> value) => value.Trim();

    /// <summary>Leaves out the spaces of the start.</summary>
    public static ReadOnlySpan<char> TrimStart(ReadOnlySpan<char> value) => value.TrimStart();

    /// <summary>Leaves out the spaces of the end.</summary>
    public static ReadOnlySpan<char> TrimEnd(ReadOnlySpan<char> value) => value.TrimEnd();

    /// <summary>Gets the number of characters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Length(ReadOnlySpan<char> value) => value.Length;

    /// <summary>Returns the UTF-16 unit at an index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CodeAt(ReadOnlySpan<char> value, int index, string sourceLocation)
    {
        if ((uint)index >= (uint)value.Length)
        {
            VelaGuards.ThrowIndexOutOfRange(index, value.Length, sourceLocation);
        }

        return value[index];
    }

    /// <summary>Returns whether two texts have the same characters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Equal(ReadOnlySpan<char> left, ReadOnlySpan<char> right) => left.SequenceEqual(right);

    /// <summary>Returns whether a text is in another one.</summary>
    public static bool Contains(ReadOnlySpan<char> value, ReadOnlySpan<char> search) => value.IndexOf(search) >= 0;

    /// <summary>Returns whether a text starts with another one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool StartsWith(ReadOnlySpan<char> value, ReadOnlySpan<char> prefix) => value.StartsWith(prefix);

    /// <summary>Returns whether a text ends with another one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EndsWith(ReadOnlySpan<char> value, ReadOnlySpan<char> suffix) => value.EndsWith(suffix);

    /// <summary>Returns the first position of a text.</summary>
    public static Option<int> IndexOf(ReadOnlySpan<char> value, ReadOnlySpan<char> search) => Position(value.IndexOf(search));

    /// <summary>Returns the last position of a text. An empty one is after the last character, as in a string.</summary>
    public static Option<int> LastIndexOf(ReadOnlySpan<char> value, ReadOnlySpan<char> search) =>
        Position(search.IsEmpty ? value.Length : value.LastIndexOf(search));

    /// <summary>Reads an Int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Option<int> TryParseInt(ReadOnlySpan<char> value)
    {
        if (!TryReadWhole(value, out var number))
        {
            return TryParseOtherInt(value);
        }

        return number == (int)number ? Option.Some((int)number) : Option.None<int>();
    }

    /// <summary>Reads a Long.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Option<long> TryParseLong(ReadOnlySpan<char> value) => TryReadWhole(value, out var number) ? Option.Some(number) : TryParseOtherLong(value);

    /// <summary>Reads a Double that is not infinite or NaN.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Option<double> TryParseDouble(ReadOnlySpan<char> value) => TryReadReal(value, out var number) ? Option.Some(number) : TryParseOtherDouble(value);

    /// <summary>Reads a Bool.</summary>
    public static Option<bool> TryParseBool(ReadOnlySpan<char> value) =>
        bool.TryParse(value, out var result) ? Option.Some(result) : Option.None<bool>();

    /// <summary>Reads a Decimal.</summary>
    public static Option<decimal> TryParseDecimal(ReadOnlySpan<char> value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<decimal>();

    // Reads a number that only has digits, with or without a minus sign, and that fits in a Long for sure. .NET reads the other
    // texts: those with spaces, a plus sign or more digits, and those that are not a number.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadWhole(ReadOnlySpan<char> value, out long number)
    {
        const int MaximumDigits = 18;

        number = 0;
        var negative = value is ['-', ..];
        var digits = negative ? value[1..] : value;
        if ((uint)(digits.Length - 1) >= MaximumDigits)
        {
            return false;
        }

        foreach (var character in digits)
        {
            var digit = (uint)character - '0';
            if (digit > 9)
            {
                return false;
            }

            number = (number * 10) + digit;
        }

        number = negative ? -number : number;
        return true;
    }

    // Reads a number with few digits, such as -12.5 or 1.5e-7, as a whole number and a power of ten. When a Double stores both
    // without an error, their product or their quotient rounds only once, so it is the closest Double, as in .NET.
    private static bool TryReadReal(ReadOnlySpan<char> value, out double number)
    {
        const int MaximumLength = 32;
        const int MaximumDigits = 19;
        const ulong MaximumWhole = 1UL << 53;

        number = 0d;
        if (value.Length > MaximumLength)
        {
            return false;
        }

        var negative = value is ['-', ..];
        var text = negative ? value[1..] : value;
        var whole = 0UL;
        var exponent = 0L;
        var point = -1;
        var end = 0;
        for (; end < text.Length; end++)
        {
            var digit = (uint)text[end] - '0';
            if (digit <= 9)
            {
                whole = (whole * 10) + digit;
            }
            else if (text[end] == '.' && point < 0)
            {
                point = end;
            }
            else if (text[end] is 'e' or 'E' && TryReadExponent(text[(end + 1)..], out exponent))
            {
                break;
            }
            else
            {
                return false;
            }
        }

        var digits = point < 0 ? end : end - 1;
        var power = point < 0 ? exponent : exponent - (end - point - 1);
        var powers = VelaRealText.PowersOfTen;
        if (digits is 0 or > MaximumDigits || whole > MaximumWhole || Math.Abs(power) >= powers.Length)
        {
            return false;
        }

        number = power < 0 ? (long)whole / powers[(int)-power] : (long)whole * powers[(int)power];
        number = negative ? -number : number;
        return true;
    }

    private static bool TryReadExponent(ReadOnlySpan<char> text, out long exponent) =>
        TryReadWhole(text is ['+', not '-', ..] ? text[1..] : text, out exponent);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Option<int> TryParseOtherInt(ReadOnlySpan<char> value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<int>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Option<long> TryParseOtherLong(ReadOnlySpan<char> value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? Option.Some(result) : Option.None<long>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Option<double> TryParseOtherDouble(ReadOnlySpan<char> value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? Option.Some(result) : Option.None<double>();

    private static Option<int> Position(int index) => index < 0 ? Option.None<int>() : Option.Some(index);

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowOutOfRange(int start, int length, string sourceLocation) =>
        throw new VelaIndexOutOfRangeException(start, length, sourceLocation);
}

/// <summary>
/// The parts of a text that <c>split</c> or <c>lines</c> gives. It has the position of each part instead of a list of new
/// texts, and the first positions need no memory outside the stack.
/// </summary>
public ref struct VelaTextParts
{
    private const int Lines = -1;

    private readonly ReadOnlySpan<char> _text;

    // The length of the separator, or Lines.
    private readonly int _separator;
    private FirstPositions _first;
    private int[]? _others;

    private VelaTextParts(ReadOnlySpan<char> text, int separator)
    {
        _text = text;
        _separator = separator;
    }

    /// <summary>Gets the number of parts.</summary>
    public int Count { get; private set; }

    /// <summary>Gets whether there are no parts.</summary>
    public readonly bool IsEmpty => Count == 0;

    /// <summary>Divides a text at each separator.</summary>
    public static VelaTextParts Split(ReadOnlySpan<char> text, string separator, string sourceLocation)
    {
        VelaTextOperations.RequireSearch(separator, "separator", sourceLocation);
        var parts = new VelaTextParts(text, separator.Length);
        parts.Add(0);
        for (var start = 0; VelaTextSequence.Find(text[start..], separator) is >= 0 and var offset;)
        {
            start += offset + separator.Length;
            parts.Add(start);
        }

        return parts;
    }

    /// <summary>Divides a text into lines.</summary>
    public static VelaTextParts SplitLines(ReadOnlySpan<char> text)
    {
        var parts = new VelaTextParts(text, Lines);
        for (var start = 0; start < text.Length;)
        {
            parts.Add(start);
            var end = text[start..].IndexOfAny('\r', '\n');
            start = end < 0 ? text.Length : start + end + VelaTextSequence.EndOfLine(text[(start + end)..]);
        }

        return parts;
    }

    /// <summary>Returns a part.</summary>
    public readonly ReadOnlySpan<char> Get(int index, string sourceLocation)
    {
        if ((uint)index >= (uint)Count)
        {
            VelaGuards.ThrowIndexOutOfRange(index, Count, sourceLocation);
        }

        return Part(index);
    }

    /// <summary>Creates a list with a text for each part.</summary>
    public readonly VelaVector<string> ToList()
    {
        var texts = Count == 0 ? [] : new string[Count];
        for (var index = 0; index < texts.Length; index++)
        {
            texts[index] = Part(index).ToString();
        }

        return new VelaVector<string>(texts, texts.Length);
    }

    /// <summary>Starts a loop over the parts.</summary>
    public readonly Enumerator GetEnumerator() => new(this);

    private readonly ReadOnlySpan<char> Part(int index)
    {
        var start = Start(index);
        if (_separator == Lines)
        {
            var line = _text[start..];
            return line.IndexOfAny('\r', '\n') is >= 0 and var length ? line[..length] : line;
        }

        return _text[start..(index + 1 < Count ? Start(index + 1) - _separator : _text.Length)];
    }

    private readonly int Start(int index) => index < FirstPositions.Length ? _first[index] : _others![index - FirstPositions.Length];

    private void Add(int start)
    {
        if (Count < FirstPositions.Length)
        {
            _first[Count] = start;
        }
        else
        {
            var index = Count - FirstPositions.Length;
            if (_others is null || index == _others.Length)
            {
                Array.Resize(ref _others, Math.Max(4 * FirstPositions.Length, 2 * index));
            }

            _others[index] = start;
        }

        Count++;
    }

    [InlineArray(Length)]
    private struct FirstPositions
    {
        public const int Length = 16;

        private int _position;
    }

    /// <summary>Gives the parts in order.</summary>
    public ref struct Enumerator
    {
        private readonly VelaTextParts _parts;
        private int _index;

        internal Enumerator(VelaTextParts parts)
        {
            _parts = parts;
            _index = -1;
        }

        /// <summary>Gets the part of this iteration.</summary>
        public readonly ReadOnlySpan<char> Current => _parts.Part(_index);

        /// <summary>Goes to the next part.</summary>
        public bool MoveNext() => ++_index < _parts.Count;
    }
}

/// <summary>Finds the parts or the lines of a text one after another, for a loop that needs each one only once.</summary>
public ref struct VelaTextSequence
{
    private readonly ReadOnlySpan<char> _separator;
    private ReadOnlySpan<char> _rest;
    private bool _hasMore;

    private VelaTextSequence(ReadOnlySpan<char> text, ReadOnlySpan<char> separator, bool hasMore)
    {
        _rest = text;
        _separator = separator;
        _hasMore = hasMore;
        Current = default;
    }

    /// <summary>Gets the part of this iteration.</summary>
    public ReadOnlySpan<char> Current { get; private set; }

    /// <summary>Gives the parts between the separators, including the empty ones.</summary>
    public static VelaTextSequence Split(ReadOnlySpan<char> text, string separator, string sourceLocation)
    {
        VelaTextOperations.RequireSearch(separator, "separator", sourceLocation);
        return new VelaTextSequence(text, separator, hasMore: true);
    }

    /// <summary>Gives the lines. The end of the last one adds no other line.</summary>
    public static VelaTextSequence Lines(ReadOnlySpan<char> text) => new(text, default, !text.IsEmpty);

    /// <summary>Starts a loop over the parts.</summary>
    public readonly VelaTextSequence GetEnumerator() => this;

    /// <summary>Finds the next part.</summary>
    public bool MoveNext()
    {
        if (!_hasMore)
        {
            return false;
        }

        var isLine = _separator.IsEmpty;
        var end = isLine ? _rest.IndexOfAny('\r', '\n') : Find(_rest, _separator);
        if (end < 0)
        {
            Current = _rest;
            _hasMore = false;
            return true;
        }

        Current = _rest[..end];
        _rest = _rest[(end + (isLine ? EndOfLine(_rest[end..]) : _separator.Length))..];
        _hasMore = !isLine || !_rest.IsEmpty;
        return true;
    }

    /// <summary>Returns the position of a separator. One character has a faster search.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Find(ReadOnlySpan<char> text, ReadOnlySpan<char> separator) =>
        separator.Length == 1 ? text.IndexOf(separator[0]) : text.IndexOf(separator);

    /// <summary>Returns how many characters end the line that a text starts with the end of.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int EndOfLine(ReadOnlySpan<char> text) => text is ['\r', '\n', ..] ? 2 : 1;
}
