using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The line of <c>print($"...")</c>. C# adds its parts one by one, and the characters are the same as in the text of the
/// interpolated string. They go to the output without that text, so a line does not need an object.
/// </summary>
/// <remarks>
/// A value of the line can print too, or fail. The line only goes to the output when it is complete, so what the value prints
/// goes first, and nothing of a line that fails goes out. The function that prints only keeps a reference: with the characters
/// or the handler of .NET in it, each of its calls would pay for them, also when it prints nothing.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
[InterpolatedStringHandler]
public readonly ref struct VelaLine
{
    private readonly Characters _characters;

    /// <summary>Starts a line.</summary>
    /// <param name="literalLength">The length of the parts that are not values. C# gives it.</param>
    /// <param name="formattedCount">The number of values. C# gives it.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VelaLine(int literalLength, int formattedCount) => _characters = Characters.Take();

    /// <summary>Gets the characters until now.</summary>
    internal ReadOnlySpan<char> Text => _characters.Text;

    /// <summary>Adds a part that is not a value.</summary>
    /// <param name="value">The part.</param>
    public void AppendLiteral(string value) => _characters.Add(value);

    /// <summary>Adds a text.</summary>
    /// <param name="value">The text, or null, which has no characters.</param>
    public void AppendFormatted(string? value) => _characters.Add(value);

    /// <summary>Adds a part of a text.</summary>
    /// <param name="value">The characters.</param>
    public void AppendFormatted(scoped ReadOnlySpan<char> value) => _characters.Add(value);

    /// <summary>Adds another value, with the same format in every country.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    public void AppendFormatted<T>(T value) => _characters.Add(value);

    /// <summary>Ends the line. The next one of this thread uses its room.</summary>
    internal void Free() => _characters.Free();

    private sealed class Characters
    {
        private const int UsualLength = 256;

        // A line inside a value of another line, and so on. Deeper ones, as in a recursion, are not kept.
        private const int MaximumFree = 8;

        [ThreadStatic]
        private static Characters? _free;

        private readonly char[] _usual = new char[UsualLength];
        private char[] _all;
        private int _count;
        private Characters? _next;
        private int _depth;

        private Characters() => _all = _usual;

        public ReadOnlySpan<char> Text => _all.AsSpan(0, _count);

        /// <summary>Gives a room that no line of this thread uses.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Characters Take()
        {
            var characters = _free ?? new Characters();
            _free = characters._next;
            return characters;
        }

        public void Free()
        {
            if (_all != _usual)
            {
                ArrayPool<char>.Shared.Return(_all);
                _all = _usual;
            }

            _count = 0;
            _next = _free;
            _depth = _free is null ? 1 : _free._depth + 1;
            if (_depth <= MaximumFree)
            {
                _free = this;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(string? text)
        {
            if (text is null)
            {
                return;
            }

            var room = _all.AsSpan(_count);
            if (text.Length == 1 && !room.IsEmpty)
            {
                // Many parts are a space or a comma, and a call to copy it costs more.
                room[0] = text[0];
                _count++;
            }
            else
            {
                Copy(text, room);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(scoped ReadOnlySpan<char> text) => Copy(text, _all.AsSpan(_count));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add<T>(T value)
        {
            // The interface is called through the type, so a number does not become an object.
            if (value is ISpanFormattable)
            {
                int length;
                while (!((ISpanFormattable)value).TryFormat(_all.AsSpan(_count), out length, default, CultureInfo.InvariantCulture))
                {
                    MakeRoom(_all.Length - _count + 1);
                }

                _count += length;
                return;
            }

            Add(value is IFormattable ? ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture) : value?.ToString());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Copy(scoped ReadOnlySpan<char> text, Span<char> room)
        {
            if (!text.TryCopyTo(room))
            {
                MakeRoom(text.Length);
                text.CopyTo(_all.AsSpan(_count));
            }

            _count += text.Length;
        }

        /// <summary>Takes an array of twice the length at least. A line longer than any array is a lack of memory.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void MakeRoom(int length)
        {
            var needed = (long)_count + length;
            var all = ArrayPool<char>.Shared.Rent(needed > Array.MaxLength ? int.MaxValue : (int)Math.Max(needed, Math.Min(2L * _all.Length, Array.MaxLength)));
            Text.CopyTo(all);
            if (_all != _usual)
            {
                ArrayPool<char>.Shared.Return(_all);
            }

            _all = all;
        }
    }
}
