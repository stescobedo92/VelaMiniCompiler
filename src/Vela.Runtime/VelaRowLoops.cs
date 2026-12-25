using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Vela.Runtime;

/// <summary>Supports loops that compute four elements of a row of whole numbers at once, each one from the element before.</summary>
/// <remarks>
/// The numbers that such a loop reads have to be small, so that none of its operations can overflow. The normal loop does the
/// rest and reports the failures.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaRowLoops
{
    /// <summary>A small number is at least the negative of this one, and less than it.</summary>
    public const int Limit = 1 << 28;

    private const int MaximumStep = 1 << 20;

    // With fewer elements, looking for them costs more than what the vectors save.
    private const int LeastElements = 16;

    /// <summary>What an element adds to the one before it, and to the ones two, three and four places before.</summary>
    public readonly struct Steps
    {
        /// <summary>Creates the vectors for a number for which <see cref="CanStep"/> is true.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Steps(int step)
        {
            One = Vector128.Create(step);
            Two = Vector128.Create(2 * step);
            Each = Vector128.Create(step, 2 * step, 3 * step, 4 * step);
        }

        internal Vector128<int> One { get; }

        internal Vector128<int> Two { get; }

        internal Vector128<int> Each { get; }
    }

    /// <summary>Tells whether a row has enough elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(long count) => Vector128.IsHardwareAccelerated && count >= LeastElements;

    /// <summary>Tells whether a number is small.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSmall(int value) => value is >= -Limit and < Limit;

    /// <summary>
    /// Tells whether the smallest, or the largest, of an element and the one before plus <paramref name="step"/> can be found
    /// for several at once. A step in the direction of the choice would grow without a limit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CanStep(int step, bool isSmallest) => isSmallest ? step is >= 0 and <= MaximumStep : step is <= 0 and >= -MaximumStep;

    /// <summary>Gets a number four times.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> All(int value) => Vector128.Create(value);

    /// <summary>Reads four elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Load(ref int start, nint position) => Vector128.LoadUnsafe(ref start, (nuint)position);

    /// <summary>Writes four elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store(Vector128<int> values, ref int start, nint position) => values.StoreUnsafe(ref start, (nuint)position);

    /// <summary>Gives numbers without any of the three highest bits if the values are small.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Test(Vector128<int> values) => values + Vector128.Create(Limit);

    /// <summary>Tells whether all the values of some tests, joined with <c>|</c>, are small.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreSmall(Vector128<int> tests) => (tests & Vector128.Create(~((2 * Limit) - 1))) == Vector128<int>.Zero;

    /// <summary>Gets the smaller number of each two.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Min(Vector128<int> left, Vector128<int> right) => Vector128.Min(left, right);

    /// <summary>Gets the larger number of each two.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Max(Vector128<int> left, Vector128<int> right) => Vector128.Max(left, right);

    /// <summary>Gives all the bits of the elements that are equal, and none of the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> AreEqual(Vector128<int> left, Vector128<int> right) => Vector128.Equals(left, right);

    /// <summary>Gives all the bits of the elements where the left number is less than the right one, and none of the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> AreLess(Vector128<int> left, Vector128<int> right) => Vector128.LessThan(left, right);

    /// <summary>Chooses the elements of one of two vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Select(Vector128<int> condition, Vector128<int> then, Vector128<int> otherwise) =>
        Vector128.ConditionalSelect(condition, then, otherwise);

    /// <summary>Gets each element of a row as the smaller of a value and the element before plus the step.</summary>
    /// <param name="values">The four values.</param>
    /// <param name="before">The element before the first one, four times.</param>
    /// <param name="steps">The step, which is not negative.</param>
    /// <remarks>
    /// The first element takes the place of the ones that are missing before it. It cannot be smaller than itself with a step
    /// added, so it changes nothing.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Smallest(Vector128<int> values, Vector128<int> before, Steps steps)
    {
        values = Vector128.Min(values, Vector128.Shuffle(values, Vector128.Create(0, 0, 1, 2)) + steps.One);
        values = Vector128.Min(values, Vector128.Shuffle(values, Vector128.Create(0, 0, 0, 1)) + steps.Two);
        return Vector128.Min(values, before + steps.Each);
    }

    /// <summary>Gets each element of a row as the larger of a value and the element before plus the step.</summary>
    /// <param name="values">The four values.</param>
    /// <param name="before">The element before the first one, four times.</param>
    /// <param name="steps">The step, which is not positive.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Largest(Vector128<int> values, Vector128<int> before, Steps steps)
    {
        values = Vector128.Max(values, Vector128.Shuffle(values, Vector128.Create(0, 0, 1, 2)) + steps.One);
        values = Vector128.Max(values, Vector128.Shuffle(values, Vector128.Create(0, 0, 0, 1)) + steps.Two);
        return Vector128.Max(values, before + steps.Each);
    }

    /// <summary>Gets the last of four elements, four times.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> Last(Vector128<int> values) => Vector128.Shuffle(values, Vector128.Create(3, 3, 3, 3));
}
