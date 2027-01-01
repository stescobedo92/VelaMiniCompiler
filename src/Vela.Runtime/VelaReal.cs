using System.ComponentModel;

namespace Vela.Runtime;

/// <summary>
/// A <c>Double</c> inside an interpolated string. Its text is the one that .NET writes, but a number with few digits has a
/// shorter way to it.
/// </summary>
/// <param name="value">The number.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaReal(double value) : ISpanFormattable
{
    /// <inheritdoc />
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        VelaRealText.TryShortest(value, destination, out charsWritten);

    /// <inheritdoc />
    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc />
    public override string ToString() => VelaRealText.Shortest(value);
}
