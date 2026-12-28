using System.Runtime.CompilerServices;

namespace Vela.Runtime;

#pragma warning disable CS1591 // Numeric overloads are compiler intrinsics documented by the Vela language contract.
#pragma warning disable IDE0060 // The loop keeps the number of the operation when it evaluates the argument.

/// <summary>Whole number operations that use the overflow flag of the processor, for a loop with a handler around it.</summary>
/// <remarks>
/// They throw <see cref="OverflowException"/>, which does not say what failed. The loop has a variable for that. Before an
/// operation starts, it receives the number of the operation. The forms with a reference make it zero again, for a loop with
/// other code that could throw the same exception.
/// </remarks>
public static class VelaChecked
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Add(int left, int right, int operation) => checked(left + right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Add(int left, int right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left + right);
        operation = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Subtract(int left, int right, int operation) => checked(left - right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Subtract(int left, int right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left - right);
        operation = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Multiply(int left, int right, int operation) => checked(left * right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Multiply(int left, int right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left * right);
        operation = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Add(long left, long right, int operation) => checked(left + right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Add(long left, long right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left + right);
        operation = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Subtract(long left, long right, int operation) => checked(left - right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Subtract(long left, long right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left - right);
        operation = 0;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(long left, long right, int operation) => checked(left * right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(long left, long right, ref int operation, int number)
    {
        operation = number;
        var result = checked(left * right);
        operation = 0;
        return result;
    }
}
