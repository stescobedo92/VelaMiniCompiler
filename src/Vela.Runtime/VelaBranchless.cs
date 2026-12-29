using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Vela.Runtime;

/// <summary>
/// Turns a condition into a number, so that generated code can add or choose with arithmetic. The processor cannot guess a
/// jump that depends on the data, and each wrong guess costs as much as several short iterations.
/// </summary>
/// <remarks>
/// A comparison gives a <see cref="long"/> that is negative when it is true: a difference of 64 bits, which two numbers of 32
/// bits never overflow, or the mask of a vector comparison, for two real numbers. .NET compiles them better than a
/// <see cref="bool"/>, whose instruction changes only a part of a register and waits for the previous iteration. The operands
/// keep the order in which they are written, because both can fail.
/// </remarks>
public static class VelaBranchless
{
    /// <summary>Returns a negative number when the first one is smaller. The difference has to fit in 64 bits.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>A number whose sign is the result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Less(long left, long right) => unchecked(left - right);

    /// <summary>Returns a negative number when the first one is not larger. The difference has to fit in 63 bits.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LessOrEqual(long left, long right) => unchecked(left - right - 1);

    /// <summary>Returns a negative number when the first one is larger. The difference has to fit in 64 bits.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Greater(long left, long right) => unchecked(right - left);

    /// <summary>Returns a negative number when the first one is not smaller. The difference has to fit in 63 bits.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GreaterOrEqual(long left, long right) => unchecked(right - left - 1);

    /// <summary>Returns a negative number when two numbers are equal.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Equal(int left, int right) => (long)(uint)(left ^ right) - 1;

    /// <summary>Returns a negative number when two numbers are different.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Different(int left, int right) => -(long)(uint)(left ^ right);

    /// <summary>Returns a negative number when two numbers are equal.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Equal(long left, long right) => ~Different(left, right);

    /// <summary>Returns a negative number when two numbers are different.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Different(long left, long right)
    {
        var bits = left ^ right;
        return bits | unchecked(-bits);
    }

    /// <summary>Returns a negative number when the first one is smaller, for any two numbers.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>A number whose sign is the result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AnyLess(long left, long right)
    {
        // The sign of the difference is wrong when it overflows: when the signs are different and it does not have the first one.
        var difference = unchecked(left - right);
        return difference ^ ((left ^ right) & (difference ^ left));
    }

    /// <summary>Returns a negative number when the first one is not larger, for any two numbers.</summary>
    /// <inheritdoc cref="AnyLess"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AnyLessOrEqual(long left, long right) => ~AnyLess(right, left);

    /// <summary>Returns a negative number when the first one is larger, for any two numbers.</summary>
    /// <inheritdoc cref="AnyLess"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AnyGreater(long left, long right) => AnyLess(right, left);

    /// <summary>Returns a negative number when the first one is not smaller, for any two numbers.</summary>
    /// <inheritdoc cref="AnyLess"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AnyGreaterOrEqual(long left, long right) => ~AnyLess(left, right);

    /// <summary>Returns a negative number when the first real number is smaller. NaN is never smaller or larger.</summary>
    /// <inheritdoc cref="Less(long, long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Less(double left, double right) => First(Vector128.LessThan(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <summary>Returns a negative number when the first real number is smaller or both are equal.</summary>
    /// <inheritdoc cref="Less(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LessOrEqual(double left, double right) => First(Vector128.LessThanOrEqual(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <summary>Returns a negative number when the first real number is larger.</summary>
    /// <inheritdoc cref="Less(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Greater(double left, double right) => Less(right, left);

    /// <summary>Returns a negative number when the first real number is larger or both are equal.</summary>
    /// <inheritdoc cref="Less(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GreaterOrEqual(double left, double right) => LessOrEqual(right, left);

    /// <summary>Returns a negative number when two real numbers are equal. NaN is different from every number.</summary>
    /// <inheritdoc cref="Less(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Equal(double left, double right) => First(Vector128.Equals(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <summary>Returns a negative number when two real numbers are different.</summary>
    /// <inheritdoc cref="Equal(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Different(double left, double right) => ~Equal(left, right);

    /// <inheritdoc cref="Less(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Less(float left, float right) => First(Vector128.LessThan(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <inheritdoc cref="LessOrEqual(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LessOrEqual(float left, float right) => First(Vector128.LessThanOrEqual(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <inheritdoc cref="Greater(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Greater(float left, float right) => Less(right, left);

    /// <inheritdoc cref="GreaterOrEqual(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GreaterOrEqual(float left, float right) => LessOrEqual(right, left);

    /// <inheritdoc cref="Equal(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Equal(float left, float right) => First(Vector128.Equals(Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right)));

    /// <inheritdoc cref="Different(double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Different(float left, float right) => ~Equal(left, right);

    /// <summary>Returns a negative number when a value goes before another one in the order of <see cref="VelaCompare"/>.</summary>
    /// <typeparam name="T">The compared type.</typeparam>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>A number whose sign is the result.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LessOf<T>(T left, T right) =>
        typeof(T) == typeof(int) ? Less((int)(object)left!, (int)(object)right!)
        : typeof(T) == typeof(double) ? After((double)(object)right!, (double)(object)left!)
        : All(VelaCompare.Less(left, right));

    /// <summary>Returns a negative number when a value does not go after another one.</summary>
    /// <inheritdoc cref="LessOf{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long LessOrEqualOf<T>(T left, T right) =>
        typeof(T) == typeof(int) ? LessOrEqual((int)(object)left!, (int)(object)right!)
        : typeof(T) == typeof(double) ? ~After((double)(object)left!, (double)(object)right!)
        : All(VelaCompare.LessOrEqual(left, right));

    /// <summary>Returns a negative number when a value goes after another one.</summary>
    /// <inheritdoc cref="LessOf{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GreaterOf<T>(T left, T right) =>
        typeof(T) == typeof(int) ? Greater((int)(object)left!, (int)(object)right!)
        : typeof(T) == typeof(double) ? After((double)(object)left!, (double)(object)right!)
        : All(VelaCompare.Greater(left, right));

    /// <summary>Returns a negative number when a value does not go before another one.</summary>
    /// <inheritdoc cref="LessOf{T}(T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GreaterOrEqualOf<T>(T left, T right) =>
        typeof(T) == typeof(int) ? GreaterOrEqual((int)(object)left!, (int)(object)right!)
        : typeof(T) == typeof(double) ? ~After((double)(object)right!, (double)(object)left!)
        : All(VelaCompare.GreaterOrEqual(left, right));

    /// <summary>Returns a number with all its bits when a condition is true, and zero when it is false.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>-1 or 0.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long All(bool condition) => -(long)One(condition);

    /// <summary>Returns a number with all its bits when a number is negative, and zero when it is not.</summary>
    /// <param name="sign">The result of a comparison of this class.</param>
    /// <returns>-1 or 0.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long All(long sign) => sign >> 63;

    /// <summary>Returns one when a condition is true, and zero when it is false.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>1 or 0.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int One(bool condition) => Unsafe.BitCast<bool, byte>(condition);

    /// <summary>Returns one when a number is negative, and zero when it is not.</summary>
    /// <param name="sign">The result of a comparison of this class.</param>
    /// <returns>1 or 0.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int One(long sign) => (int)((ulong)sign >> 63);

    /// <summary>Whether a real number goes after another one when NaN goes before every number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long After(double left, double right)
    {
        var (first, second) = (Vector128.CreateScalarUnsafe(left), Vector128.CreateScalarUnsafe(right));
        return First(Vector128.AndNot(Vector128.Equals(first, first), Vector128.LessThanOrEqual(first, second)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long First(Vector128<double> mask) => mask.AsInt64().ToScalar();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long First(Vector128<float> mask) => mask.AsInt32().ToScalar();
}
