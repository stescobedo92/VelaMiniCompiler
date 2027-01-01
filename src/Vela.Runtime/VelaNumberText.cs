using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Creates a short text with one or two numbers in it, such as <c>$"{name}: {count}"</c> or <c>$"{row},{column}"</c>. The
/// characters wait on the stack, so the only object is the result.
/// </summary>
/// <remarks>
/// The room for the characters belongs to these functions and not to the one that wants the text. A function that rarely creates
/// a text would clear that room in each call, and one that calls itself would fill the stack sooner.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
[SkipLocalsInit]
public static class VelaNumberText
{
    // The longest number is a Decimal such as -0.1234567890123456789012345678, with 31 characters.
    private const int MaximumLength = 32;

    // Most texts with two numbers fit here. The parts of a longer one go straight to the result.
    private const int BufferLength = 128;
    private const int NumbersLength = 2 * MaximumLength;

    /// <summary>Returns the text of a number.</summary>
    /// <remarks>
    /// .NET would write its own conversion inside the caller, which then keeps the number in memory and not in registers, also
    /// when it does not need the text. The other types of numbers do not have this problem.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Of(decimal number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns the text of a number.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Of(double number) => VelaRealText.Shortest(number);

    /// <summary>Returns the number and the text after it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(T number, string a)
        where T : struct, ISpanFormattable => string.Concat(Format(number, stackalloc char[MaximumLength]), a);

    /// <summary>Returns the text and the number after it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, T number)
        where T : struct, ISpanFormattable => string.Concat(a, Format(number, stackalloc char[MaximumLength]));

    /// <summary>Returns the number and the texts after it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(T number, string a, string b)
        where T : struct, ISpanFormattable => string.Concat(Format(number, stackalloc char[MaximumLength]), a, b);

    /// <summary>Returns the number between two texts.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, T number, string b)
        where T : struct, ISpanFormattable => string.Concat(a, Format(number, stackalloc char[MaximumLength]), b);

    /// <summary>Returns the texts and the number after them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, string b, T number)
        where T : struct, ISpanFormattable => string.Concat(a, b, Format(number, stackalloc char[MaximumLength]));

    /// <summary>Returns the number and the texts after it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(T number, string a, string b, string c)
        where T : struct, ISpanFormattable => Concat(Format(number, stackalloc char[MaximumLength]), a, b, c);

    /// <summary>Returns the number after one text and before two.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, T number, string b, string c)
        where T : struct, ISpanFormattable => Concat(a, Format(number, stackalloc char[MaximumLength]), b, c);

    /// <summary>Returns the number after two texts and before one.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, string b, T number, string c)
        where T : struct, ISpanFormattable => Concat(a, b, Format(number, stackalloc char[MaximumLength]), c);

    /// <summary>Returns the texts and the number after them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<T>(string a, string b, string c, T number)
        where T : struct, ISpanFormattable => Concat(a, b, c, Format(number, stackalloc char[MaximumLength]));

    /// <summary>Returns two numbers with a text between them.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<TFirst, TSecond>(TFirst first, string a, TSecond second)
        where TFirst : struct, ISpanFormattable
        where TSecond : struct, ISpanFormattable
    {
        Span<char> buffer = stackalloc char[BufferLength];
        var between = a.AsSpan();
        var length = 0;
        return between.Length <= BufferLength - NumbersLength
            && TryAdd(buffer, ref length, first) && TryAdd(buffer, ref length, between) && TryAdd(buffer, ref length, second)
            ? new string(buffer[..length])
            : JoinLong(default, first, between, second);
    }

    /// <summary>Returns a text, a number, another text and another number.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Join<TFirst, TSecond>(string a, TFirst first, string b, TSecond second)
        where TFirst : struct, ISpanFormattable
        where TSecond : struct, ISpanFormattable
    {
        Span<char> buffer = stackalloc char[BufferLength];
        var before = a.AsSpan();
        var between = b.AsSpan();
        var length = 0;
        return (long)before.Length + between.Length <= BufferLength - NumbersLength
            && TryAdd(buffer, ref length, before) && TryAdd(buffer, ref length, first) && TryAdd(buffer, ref length, between) && TryAdd(buffer, ref length, second)
            ? new string(buffer[..length])
            : JoinLong(before, first, between, second);
    }

    // Apart from the functions above, which only have the code of the short texts.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string JoinLong<TFirst, TSecond>(ReadOnlySpan<char> a, TFirst first, ReadOnlySpan<char> b, TSecond second)
        where TFirst : struct, ISpanFormattable
        where TSecond : struct, ISpanFormattable
    {
        Span<char> digits = stackalloc char[NumbersLength];
        return Concat(a, Format(first, digits[..MaximumLength]), b, Format(second, digits[MaximumLength..]));
    }

    // A text that is too long can be an arithmetic overflow for string.Concat. An interpolated string asks for an array of its
    // length, up to the largest Int. No array can be that long, so the failure is a lack of memory.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c, ReadOnlySpan<char> d) =>
        (long)a.Length + b.Length + c.Length + d.Length <= Array.MaxLength ? string.Concat(a, b, c, d) : new string(GC.AllocateUninitializedArray<char>(int.MaxValue));

    private static ReadOnlySpan<char> Format<T>(T number, Span<char> digits)
        where T : struct, ISpanFormattable => number.TryFormat(digits, out var length, default, CultureInfo.InvariantCulture)
            ? digits[..length]
            : number.ToString(null, CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryAdd(Span<char> buffer, ref int length, ReadOnlySpan<char> text)
    {
        var fits = text.TryCopyTo(buffer[length..]);
        length += text.Length;
        return fits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryAdd<T>(Span<char> buffer, ref int length, T number)
        where T : struct, ISpanFormattable
    {
        var fits = number.TryFormat(buffer[length..], out var written, default, CultureInfo.InvariantCulture);
        length += written;
        return fits;
    }
}
