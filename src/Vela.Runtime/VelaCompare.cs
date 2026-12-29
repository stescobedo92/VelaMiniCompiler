using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Equality and ordering for values of a generic type parameter in generated Vela code. Text compares ordinally,
/// like every other Vela ordering; other types use the default comparers, which the JIT devirtualizes for value
/// types, so generic comparisons cost the same as concrete ones.
/// </summary>
public static class VelaCompare
{
    /// <summary>Compares two values: negative, zero, or positive.</summary>
    /// <typeparam name="T">The compared type.</typeparam>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>The sign of the comparison.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Compare<T>(T left, T right) => typeof(T) == typeof(string)
        ? string.CompareOrdinal((string?)(object?)left, (string?)(object?)right)
        : Comparer<T>.Default.Compare(left, right);

    /// <summary>
    /// Returns whether a value goes before another one in the order of <see cref="Compare{T}"/>. The native compiler does not
    /// reduce the three results of a comparison to one instruction, so numbers compare directly. NaN goes before every number.
    /// </summary>
    /// <remarks>
    /// Because of NaN, one answer of two real numbers needs a second comparison: false here and in <see cref="LessOrEqual{T}"/>,
    /// and true in <see cref="Greater{T}"/> and <see cref="GreaterOrEqual{T}"/>. <see cref="Compare{T}"/> never decides sooner.
    /// </remarks>
    /// <typeparam name="T">The compared type.</typeparam>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>The result of the comparison.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Less<T>(T left, T right) =>
        typeof(T) == typeof(int) ? (int)(object)left! < (int)(object)right!
        : typeof(T) == typeof(long) ? (long)(object)left! < (long)(object)right!
        : typeof(T) == typeof(uint) ? (uint)(object)left! < (uint)(object)right!
        : typeof(T) == typeof(double) ? Less((double)(object)left!, (double)(object)right!)
        : Compare(left, right) < 0;

    /// <summary>Returns whether a value goes before another one or in the same place.</summary>
    /// <inheritdoc cref="Less{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LessOrEqual<T>(T left, T right) =>
        typeof(T) == typeof(int) ? (int)(object)left! <= (int)(object)right!
        : typeof(T) == typeof(long) ? (long)(object)left! <= (long)(object)right!
        : typeof(T) == typeof(uint) ? (uint)(object)left! <= (uint)(object)right!
        : typeof(T) == typeof(double) ? LessOrEqual((double)(object)left!, (double)(object)right!)
        : Compare(left, right) <= 0;

    /// <summary>Returns whether a value goes after another one.</summary>
    /// <inheritdoc cref="Less{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Greater<T>(T left, T right) => !LessOrEqual(left, right);

    /// <summary>Returns whether a value goes after another one or in the same place.</summary>
    /// <inheritdoc cref="Less{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GreaterOrEqual<T>(T left, T right) => !Less(left, right);

    /// <summary>
    /// Returns whether an element of a queue goes before another one in the order of <see cref="Compare{T}"/>. In a queue of real
    /// numbers, <see cref="Less{T}(T, T)"/> was slower.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBefore<T>(T left, T right) =>
        typeof(T) == typeof(int) ? (int)(object)left! < (int)(object)right!
        : typeof(T) == typeof(long) ? (long)(object)left! < (long)(object)right!
        : Compare(left, right) < 0;

    /// <summary>Returns whether two values are equal by value.</summary>
    /// <typeparam name="T">The compared type.</typeparam>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Equal<T>(T left, T right) => EqualityComparer<T>.Default.Equals(left, right);

    // Two real numbers without order have a NaN. Testing for the opposite order takes one jump, and testing for a NaN takes two.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Less(double left, double right) => left < right || (!(left >= right) && !double.IsNaN(right));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool LessOrEqual(double left, double right) => left <= right || (!(left > right) && double.IsNaN(left));
}
