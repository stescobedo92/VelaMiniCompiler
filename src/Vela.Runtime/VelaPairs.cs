using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Vela.Runtime;

/// <summary>Supports loops that compute the numbers of two iterations at the same time and test them at the end of many.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaPairs
{
    // With fewer iterations, looking for the elements costs more than what the pairs save.
    private const int LeastIterations = 8;

    // How many iterations there are at most between two tests, so that a failure is reported soon.
    private const int MaximumIterations = 1 << 16;

    /// <summary>Tells whether a loop has enough iterations left.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsLong(long count) => Vector128.IsHardwareAccelerated && count >= LeastIterations;

    /// <summary>Gets how many of the iterations that are left run before the next test. It is an even number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Next(long count) => Math.Min(count, MaximumIterations) & ~1L;

    /// <summary>Tells whether every operation between two tests was right.</summary>
    /// <param name="total">The sum. A number that is not finite stays so whatever is added to it.</param>
    /// <param name="tests">The bits of <c>x - x</c> for each other number that has to be finite. It is zero if it is.</param>
    /// <param name="whole">The bits of the whole numbers that have to be from zero to the largest Int.</param>
    /// <param name="shifted">The bits of the whole numbers that have to be an Int, with 2³¹ added to each.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreRight(double total, Vector128<double> tests, long whole, long shifted) =>
        double.IsFinite(total) && tests == Vector128<double>.Zero && (ulong)whole <= int.MaxValue && (ulong)shifted <= uint.MaxValue;

    /// <summary>Gets a vector with a number twice.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Both(double value) => Vector128.Create(value);

    /// <summary>Gets a vector with the numbers of two iterations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Of(double low, double high) => Vector128.Create(low, high);

    /// <summary>Converts the whole numbers of two iterations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Convert(int low, int high) => Vector128.Create((double)low, (double)high);

    /// <summary>Reads two elements that are together.</summary>
    /// <param name="start">The first element that the loop reads.</param>
    /// <param name="position">How many elements come before the two.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Load(ref double start, nint position) => Vector128.LoadUnsafe(ref start, (nuint)position);

    /// <summary>Gets the square roots, which are NaN for negative numbers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> SquareRoot(Vector128<double> values) => Vector128.Sqrt(values);

    /// <summary>Gets the numbers without their sign.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> Abs(Vector128<double> values) => Vector128.Abs(values);

    /// <summary>Tells whether the left number is less than the right one in both iterations. It is not if one of them is NaN.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreLess(Vector128<double> left, Vector128<double> right) => Vector128.LessThanAll(left, right);

    /// <summary>Tells whether the left number is not more than the right one in both iterations. It is not if one of them is NaN.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreLessOrEqual(Vector128<double> left, Vector128<double> right) => Vector128.LessThanOrEqualAll(left, right);

    /// <summary>Tells whether all the operations of two iterations were right.</summary>
    /// <param name="tests">The bits of <c>x - x</c> for each tested number, which are zero for a finite one.</param>
    /// <param name="whole">The bits of the Ints that cannot be negative.</param>
    /// <param name="shifted">The bits of the other Ints, plus 2³¹.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreRight(Vector128<double> tests, long whole, long shifted) =>
        tests == Vector128<double>.Zero && (ulong)whole <= int.MaxValue && (ulong)shifted <= uint.MaxValue;

    /// <summary>Gets the number of one of the two iterations.</summary>
    /// <param name="values">The numbers of both.</param>
    /// <param name="iteration">Zero for the first one, and one for the second.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Get(Vector128<double> values, int iteration) => iteration == 0 ? values.ToScalar() : values.GetElement(1);

    /// <summary>Gets the number of the first iteration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Low(Vector128<double> values) => values.ToScalar();

    /// <summary>Gets the number of the second iteration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double High(Vector128<double> values) => values.GetElement(1);
}
