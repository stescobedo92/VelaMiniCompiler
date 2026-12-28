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
    /// reduce the three results of a comparison to one instruction, so <c>Int</c> and <c>Long</c> compare directly.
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
}
