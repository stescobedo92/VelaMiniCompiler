using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Describes the numbers that <see cref="IVelaKeys{T}"/> reads, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaKeys
{
    /// <summary>Gets how many numbers decide the order, from one to three.</summary>
    static abstract int Count { get; }

    /// <summary>
    /// Gets a bit for each number that the function subtracts as an Int. It fails when the result does not fit, so such
    /// elements have to be compared with the function.
    /// </summary>
    static abstract int Subtracted { get; }
}

/// <summary>
/// The numbers that give the elements of a list the same order as a function that compares two of them, for generated code.
/// The first one that is different decides.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaKeys<T> : IVelaKeys
{
    /// <summary>Reads one of the numbers of an element.</summary>
    long ReadKey(T item, int key);
}

/// <summary>Gives a value a whole number that has the same order, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaKeys
{
    /// <summary>Returns the number of a value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(int value) => value;

    /// <inheritdoc cref="Of(int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(uint value) => value;

    /// <inheritdoc cref="Of(int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(long value) => value;

    /// <inheritdoc cref="Of(int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(DateOnly value) => value.DayNumber;

    /// <inheritdoc cref="Of(int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(VelaInstant value) => value.Microseconds;

    /// <summary>
    /// Returns the number of a real number. A NaN has no order, so its number is one that makes the sort compare the elements.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(double value)
    {
        if (double.IsNaN(value))
        {
            return long.MaxValue;
        }

        // Adding zero makes one number of zero and minus zero. The bits of a negative number have the opposite order.
        var bits = BitConverter.DoubleToInt64Bits(value + 0d);
        return bits ^ ((bits >> 63) & long.MaxValue);
    }

    /// <inheritdoc cref="Of(double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Of(float value)
    {
        if (float.IsNaN(value))
        {
            return long.MaxValue;
        }

        var bits = BitConverter.SingleToInt32Bits(value + 0f);
        return bits ^ ((bits >> 31) & int.MaxValue);
    }
}
