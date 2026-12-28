using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Vela.Runtime;

#pragma warning disable CS1591 // Numeric overloads are compiler intrinsics documented by the Vela language contract.

/// <summary>Implements the checked numeric semantics used by generated Vela code.</summary>
/// <remarks>
/// Every generated arithmetic operator calls into this type, so the success path is kept free of
/// allocations and exception handling: overflow is detected with branch checks and reported through
/// non-inlined throw helpers, which lets the JIT/AOT compiler inline the operation at the call site.
/// </remarks>
public static class VelaNumeric
{
    // 2^63 - 2^13. The rounding of a product of 2^63 is at most 3 * 2^11.
    private const double LargestSureProduct = 9223372036854767616d;

    // 1.5 * 2^63. A product below it is far from 2^64, where the sign of the result would be right again.
    private const double OverflowingProduct = 13835058055282163712d;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Add(int left, int right, string location)
    {
        var result = unchecked(left + right);
        if (((left ^ result) & (right ^ result)) < 0)
        {
            ThrowOverflow("Int addition", location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Subtract(int left, int right, string location)
    {
        var result = unchecked(left - right);
        if (((left ^ right) & (left ^ result)) < 0)
        {
            ThrowOverflow("Int subtraction", location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Multiply(int left, int right, string location)
    {
        var result = (long)left * right;
        if (result != (int)result)
        {
            ThrowOverflow("Int multiplication", location);
        }

        return (int)result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Divide(int left, int right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("Int division", location);
        }

        if (right == -1 && left == int.MinValue)
        {
            ThrowOverflow("Int division", location);
        }

        return left / right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Remainder(int left, int right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("Int remainder", location);
        }

        // x % -1 is always 0, and computing int.MinValue % -1 faults on x64.
        return right == -1 ? 0 : left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Negate(int value, string location)
    {
        if (value == int.MinValue)
        {
            ThrowOverflow("Int negation", location);
        }

        return -value;
    }

    // Shifts validate the count instead of masking it the way C# does (x << 32 silently meaning x << 0),
    // so an out-of-range count is a source-located Vela arithmetic failure like every other numeric error.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ShiftLeft(int value, int count, string location)
    {
        if ((uint)count >= 32)
        {
            ThrowOverflow("Int shift left count", location);
        }

        return value << count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ShiftRight(int value, int count, string location)
    {
        if ((uint)count >= 32)
        {
            ThrowOverflow("Int shift right count", location);
        }

        return value >> count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ShiftLeft(uint value, int count, string location)
    {
        if ((uint)count >= 32)
        {
            ThrowOverflow("UInt shift left count", location);
        }

        return value << count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ShiftRight(uint value, int count, string location)
    {
        if ((uint)count >= 32)
        {
            ThrowOverflow("UInt shift right count", location);
        }

        return value >> count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ShiftLeft(long value, int count, string location)
    {
        if ((uint)count >= 64)
        {
            ThrowOverflow("Long shift left count", location);
        }

        return value << count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ShiftRight(long value, int count, string location)
    {
        if ((uint)count >= 64)
        {
            ThrowOverflow("Long shift right count", location);
        }

        return value >> count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Add(uint left, uint right, string location)
    {
        var result = unchecked(left + right);
        if (result < left)
        {
            ThrowOverflow("UInt addition", location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Subtract(uint left, uint right, string location)
    {
        if (right > left)
        {
            ThrowOverflow("UInt subtraction", location);
        }

        return left - right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Multiply(uint left, uint right, string location)
    {
        var result = (ulong)left * right;
        if (result > uint.MaxValue)
        {
            ThrowOverflow("UInt multiplication", location);
        }

        return (uint)result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Divide(uint left, uint right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("UInt division", location);
        }

        return left / right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Remainder(uint left, uint right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("UInt remainder", location);
        }

        return left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Add(long left, long right, string location)
    {
        var result = unchecked(left + right);
        if (((left ^ result) & (right ^ result)) < 0)
        {
            ThrowOverflow("Long addition", location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Subtract(long left, long right, string location)
    {
        var result = unchecked(left - right);
        if (((left ^ right) & (left ^ result)) < 0)
        {
            ThrowOverflow("Long subtraction", location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(long left, long right, string location) => Bmi2.X64.IsSupported || ArmBase.Arm64.IsSupported
        ? MultiplyWithHighHalf(left, right, location)
        : MultiplyWithDouble(left, right, location);

    /// <summary>Multiplies on a processor with an instruction for the high half of the product.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long MultiplyWithHighHalf(long left, long right, string location)
    {
        // The 128-bit product fits in a long only when the high half is the sign extension of the low half.
        var high = Math.BigMul(left, right, out long low);
        if (high != (low >> 63))
        {
            ThrowOverflow("Long multiplication", location);
        }

        return low;
    }

    /// <summary>
    /// Multiplies without the high half, which takes .NET four products when the program does not assume BMI2. By default, a
    /// native program for x64 does not.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long MultiplyWithDouble(long left, long right, string location)
    {
        // The product as Double is within 3 * 2^-52 of the exact one, whatever the rounding mode. Between the two limits, a
        // product that does not fit loses 2^64 once, so its sign is the wrong one.
        var result = unchecked(left * right);
        var size = Math.Abs((double)left * right);
        if (size >= LargestSureProduct && (size >= OverflowingProduct || (left ^ right ^ result) < 0))
        {
            ThrowOverflow("Long multiplication", location);
        }

        return result;
    }

    /// <summary>
    /// Multiplies in a loop with a handler for <see cref="OverflowException"/>, and leaves the number of the product in the
    /// variable where the handler finds which one failed. Other processors than x64 do not have a faster test than the usual one.
    /// </summary>
    /// <remarks>
    /// The write is volatile because .NET only keeps the order of the exceptions and the volatile operations of a thread (ECMA-335,
    /// I.12.6.4). It computes a product before a loop when its operands do not change there, even if the loop writes a variable first.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Multiply(int number, ref int current, long left, long right, string location)
    {
        if (!X86Base.X64.IsSupported)
        {
            return Multiply(left, right, location);
        }

        Volatile.Write(ref current, number);
        return checked(left * right);
    }

    /// <summary>Multiplies in a loop with a handler, as the method for <see cref="long"/> does.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Multiply(int number, ref int current, int left, int right, string location)
    {
        if (!X86Base.X64.IsSupported)
        {
            return Multiply(left, right, location);
        }

        Volatile.Write(ref current, number);
        return checked(left * right);
    }

    /// <summary>Multiplies by a constant other than 0, 1 and -1, for which .NET computes the largest and the smallest operand.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long MultiplyBy(long value, long constant, string location)
    {
        var smallest = constant > 0 ? long.MinValue / constant : long.MaxValue / constant;
        var largest = constant > 0 ? long.MaxValue / constant : long.MinValue / constant;
        if (unchecked((ulong)(value - smallest) > (ulong)(largest - smallest)))
        {
            ThrowOverflow("Long multiplication", location);
        }

        return unchecked(value * constant);
    }

    /// <summary>Multiplies by a constant other than 0, 1 and -1, for which .NET computes the largest and the smallest operand.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int MultiplyBy(int value, int constant, string location)
    {
        var smallest = constant > 0 ? int.MinValue / constant : int.MaxValue / constant;
        var largest = constant > 0 ? int.MaxValue / constant : int.MinValue / constant;
        if (unchecked((uint)(value - smallest) > (uint)(largest - smallest)))
        {
            ThrowOverflow("Int multiplication", location);
        }

        return unchecked(value * constant);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Divide(long left, long right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("Long division", location);
        }

        if (right == -1 && left == long.MinValue)
        {
            ThrowOverflow("Long division", location);
        }

        return left / right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Remainder(long left, long right, string location)
    {
        if (right == 0)
        {
            ThrowDivideByZero("Long remainder", location);
        }

        return right == -1 ? 0 : left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Negate(long value, string location)
    {
        if (value == long.MinValue)
        {
            ThrowOverflow("Long negation", location);
        }

        return -value;
    }

    // System.Decimal reports overflow only by throwing, so decimal operators keep a local handler.
    // The handler lives directly in each method (no lambda), so the success path does not allocate.
    public static decimal Add(decimal left, decimal right, string location)
    {
        try
        {
            return left + right;
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("Decimal addition", location, exception);
        }
    }

    public static decimal Subtract(decimal left, decimal right, string location)
    {
        try
        {
            return left - right;
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("Decimal subtraction", location, exception);
        }
    }

    public static decimal Multiply(decimal left, decimal right, string location)
    {
        try
        {
            return left * right;
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("Decimal multiplication", location, exception);
        }
    }

    public static decimal Divide(decimal left, decimal right, string location)
    {
        if (right == 0m)
        {
            ThrowDivideByZero("Decimal division", location);
        }

        try
        {
            return left / right;
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("Decimal division", location, exception);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal Remainder(decimal left, decimal right, string location)
    {
        if (right == 0m)
        {
            ThrowDivideByZero("Decimal remainder", location);
        }

        // The remainder's magnitude is below the divisor's, so decimal remainder cannot overflow.
        return left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal Negate(decimal value, string location) => decimal.Negate(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Add(float left, float right, string location) => Finite(left + right, "Float addition", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Subtract(float left, float right, string location) => Finite(left - right, "Float subtraction", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Multiply(float left, float right, string location) => Finite(left * right, "Float multiplication", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Divide(float left, float right, string location)
    {
        // Dividing by zero is never finite, so one test finds both failures.
        var result = left / right;
        if (!IsFinite(result))
        {
            ThrowDivision("Float division", right, location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Remainder(float left, float right, string location)
    {
        var result = left % right;
        if (!IsFinite(result))
        {
            ThrowDivision("Float remainder", right, location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Negate(float value, string location) => Finite(-value, "Float negation", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Add(double left, double right, string location) => Finite(left + right, "Double addition", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Subtract(double left, double right, string location) => Finite(left - right, "Double subtraction", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Multiply(double left, double right, string location) => Finite(left * right, "Double multiplication", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Divide(double left, double right, string location)
    {
        // Dividing by zero is never finite, so one test finds both failures.
        var result = left / right;
        if (!IsFinite(result))
        {
            ThrowDivision("Double division", right, location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Remainder(double left, double right, string location)
    {
        var result = left % right;
        if (!IsFinite(result))
        {
            ThrowDivision("Double remainder", right, location);
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Negate(double value, string location) => Finite(-value, "Double negation", location);

    // Generic operators for type parameters constrained to Numeric (INumber<T>). Concrete Vela numbers keep the
    // branch-checked overloads above, which C# overload resolution prefers over these.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Add<T>(T left, T right, string location)
        where T : INumber<T>
    {
        // The compiler of .NET keeps only the branch of the type in use.
        if (typeof(T) == typeof(int))
        {
            return (T)(object)Add((int)(object)left, (int)(object)right, location);
        }

        if (typeof(T) == typeof(long))
        {
            return (T)(object)Add((long)(object)left, (long)(object)right, location);
        }

        if (typeof(T) == typeof(double))
        {
            return (T)(object)Add((double)(object)left, (double)(object)right, location);
        }

        return Finite(CheckedOperation(left, right, location, "addition", static (a, b) => checked(a + b)), "addition", location);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Subtract<T>(T left, T right, string location)
        where T : INumber<T>
    {
        // The compiler of .NET keeps only the branch of the type in use.
        if (typeof(T) == typeof(int))
        {
            return (T)(object)Subtract((int)(object)left, (int)(object)right, location);
        }

        if (typeof(T) == typeof(long))
        {
            return (T)(object)Subtract((long)(object)left, (long)(object)right, location);
        }

        if (typeof(T) == typeof(double))
        {
            return (T)(object)Subtract((double)(object)left, (double)(object)right, location);
        }

        return Finite(CheckedOperation(left, right, location, "subtraction", static (a, b) => checked(a - b)), "subtraction", location);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Multiply<T>(T left, T right, string location)
        where T : INumber<T>
    {
        // The compiler of .NET keeps only the branch of the type in use.
        if (typeof(T) == typeof(int))
        {
            return (T)(object)Multiply((int)(object)left, (int)(object)right, location);
        }

        if (typeof(T) == typeof(long))
        {
            return (T)(object)Multiply((long)(object)left, (long)(object)right, location);
        }

        if (typeof(T) == typeof(double))
        {
            return (T)(object)Multiply((double)(object)left, (double)(object)right, location);
        }

        return Finite(CheckedOperation(left, right, location, "multiplication", static (a, b) => checked(a * b)), "multiplication", location);
    }

    public static T Divide<T>(T left, T right, string location)
        where T : INumber<T>
    {
        if (T.IsZero(right))
        {
            ThrowDivideByZero("division", location);
        }

        return Finite(CheckedOperation(left, right, location, "division", static (a, b) => checked(a / b)), "division", location);
    }

    public static T Remainder<T>(T left, T right, string location)
        where T : INumber<T>
    {
        if (T.IsZero(right))
        {
            ThrowDivideByZero("remainder", location);
        }

        // x % -1 is always zero; computing MinValue % -1 would fault for signed integers.
        if (T.IsNegative(right) && right == -T.One)
        {
            return T.Zero;
        }

        return Finite(left % right, "remainder", location);
    }

    public static T Negate<T>(T value, string location)
        where T : INumber<T> => Finite(CheckedOperation(value, value, location, "negation", static (a, _) => checked(-a)), "negation", location);

    /// <summary>Converts between numeric types with overflow detection, for values flowing into a Numeric type parameter.</summary>
    public static TTarget ConvertTo<TTarget, TSource>(TSource value, string location)
        where TTarget : INumberBase<TTarget>
        where TSource : INumberBase<TSource>
    {
        try
        {
            return TTarget.CreateChecked(value);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("numeric conversion", location, exception);
        }
    }

    // Static lambdas are cached delegates, so the generic path allocates nothing on success.
    private static T CheckedOperation<T>(T left, T right, string location, string operation, Func<T, T, T> operator_)
        where T : INumber<T>
    {
        try
        {
            return operator_(left, right);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException(operation, location, exception);
        }
    }

    private static T Finite<T>(T value, string operation, string location)
        where T : INumber<T>
    {
        if (!T.IsFinite(value))
        {
            ThrowOverflow(operation, location);
        }

        return value;
    }

    // Conversions between concrete types. Overload resolution prefers them over the generic versions below, which need
    // an exception handler and therefore cannot be part of the loop that calls them.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt(int value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt(uint value, string location)
    {
        if (value > int.MaxValue)
        {
            ThrowOverflow("conversion to Int", location);
        }

        return (int)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt(long value, string location)
    {
        if (value != (int)value)
        {
            ThrowOverflow("conversion to Int", location);
        }

        return (int)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt(double value, string location)
    {
        // The fraction is discarded, so every value that rounds toward an Int is valid. NaN fails both comparisons.
        if (!(value > int.MinValue - 1d && value < int.MaxValue + 1d))
        {
            ThrowOverflow("conversion to Int", location);
        }

        return (int)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt(float value, string location) => ToInt((double)value, location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt(uint value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt(int value, string location)
    {
        if (value < 0)
        {
            ThrowOverflow("conversion to UInt", location);
        }

        return (uint)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt(long value, string location)
    {
        if (value != (uint)value)
        {
            ThrowOverflow("conversion to UInt", location);
        }

        return (uint)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt(double value, string location)
    {
        if (!(value > -1d && value < uint.MaxValue + 1d))
        {
            ThrowOverflow("conversion to UInt", location);
        }

        return (uint)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToUInt(float value, string location) => ToUInt((double)value, location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToLong(long value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToLong(int value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToLong(uint value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToLong(double value, string location)
    {
        // -2^63 is a Long and has an exact Double. 2^63 is not a Long.
        if (!(value >= long.MinValue && value < 9223372036854775808d))
        {
            ThrowOverflow("conversion to Long", location);
        }

        return (long)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ToLong(float value, string location) => ToLong((double)value, location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToFloat(float value, string location) => Finite(value, "conversion to Float", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToFloat(double value, string location) => Finite((float)value, "conversion to Float", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToFloat(int value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToFloat(uint value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToFloat(long value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToDouble(double value, string location) => Finite(value, "conversion to Double", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToDouble(float value, string location) => Finite((double)value, "conversion to Double", location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToDouble(int value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToDouble(uint value, string location) => value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToDouble(long value, string location) => value;

    /// <summary>Converts a numeric value to <see cref="int"/> with overflow detection.</summary>
    public static int ToInt<T>(T value, string location)
        where T : INumberBase<T>
    {
        try
        {
            return int.CreateChecked(value);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("conversion to Int", location, exception);
        }
    }

    /// <summary>Converts a numeric value to <see cref="uint"/> with overflow detection.</summary>
    public static uint ToUInt<T>(T value, string location)
        where T : INumberBase<T>
    {
        try
        {
            return uint.CreateChecked(value);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("conversion to UInt", location, exception);
        }
    }

    /// <summary>Converts a numeric value to <see cref="long"/> with overflow detection.</summary>
    public static long ToLong<T>(T value, string location)
        where T : INumberBase<T>
    {
        try
        {
            return long.CreateChecked(value);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("conversion to Long", location, exception);
        }
    }

    /// <summary>Converts a numeric value to a finite <see cref="float"/>.</summary>
    public static float ToFloat<T>(T value, string location)
        where T : INumberBase<T> => Finite(float.CreateChecked(value), "conversion to Float", location);

    /// <summary>Converts a numeric value to a finite <see cref="double"/>.</summary>
    public static double ToDouble<T>(T value, string location)
        where T : INumberBase<T> => Finite(double.CreateChecked(value), "conversion to Double", location);

    /// <summary>Converts a numeric value to <see cref="decimal"/> with overflow detection.</summary>
    public static decimal ToDecimal<T>(T value, string location)
        where T : INumberBase<T>
    {
        try
        {
            return decimal.CreateChecked(value);
        }
        catch (OverflowException exception)
        {
            throw new VelaOverflowException("conversion to Decimal", location, exception);
        }
    }

    /// <summary>Adds a number that the compiler knows is not negative, which needs a shorter test.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Increase(int left, int right, string location)
    {
        var result = unchecked(left + right);
        if (result < left)
        {
            ThrowOverflow("Int addition", location);
        }

        return result;
    }

    /// <summary>Returns the smaller of two numbers without a jump, for a choice that the processor cannot guess.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Smaller(int left, int right)
    {
        // All the bits of the sign are ones when the difference is negative.
        var difference = (long)left - right;
        return unchecked(right + (int)(difference & (difference >> 63)));
    }

    /// <summary>Returns the larger of two numbers without a jump, for a choice that the processor cannot guess.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Larger(int left, int right)
    {
        var difference = (long)left - right;
        return unchecked(left - (int)(difference & (difference >> 63)));
    }

    /// <summary>Subtracts a number that the compiler knows is not negative.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Decrease(int left, int right, string location)
    {
        var result = unchecked(left - right);
        if (result > left)
        {
            ThrowOverflow("Int subtraction", location);
        }

        return result;
    }

    /// <summary>Adds a number that the compiler knows is not negative, which needs a shorter test.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Increase(long left, long right, string location)
    {
        var result = unchecked(left + right);
        if (result < left)
        {
            ThrowOverflow("Long addition", location);
        }

        return result;
    }

    /// <summary>Subtracts a number that the compiler knows is not negative.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Decrease(long left, long right, string location)
    {
        var result = unchecked(left - right);
        if (result > left)
        {
            ThrowOverflow("Long subtraction", location);
        }

        return result;
    }

    /// <summary>Tells whether a value is neither infinite nor NaN, without moving it to an integer register.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFinite(double value) => Math.Abs(value) <= double.MaxValue;

    /// <inheritdoc cref="IsFinite(double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFinite(float value) => MathF.Abs(value) <= float.MaxValue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Finite(float value, string operation, string location)
    {
        if (!IsFinite(value))
        {
            ThrowOverflow(operation, location);
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Finite(double value, string operation, string location)
    {
        if (!IsFinite(value))
        {
            ThrowOverflow(operation, location);
        }

        return value;
    }

    [DoesNotReturn]
    private static void ThrowOverflow(string operation, string location) =>
        throw new VelaOverflowException(operation, location);

    [DoesNotReturn]
    private static void ThrowDivision(string operation, double divisor, string location) => throw (divisor == 0d
        ? new VelaArithmeticException(operation + " by zero", location)
        : new VelaOverflowException(operation, location));

    [DoesNotReturn]
    private static void ThrowDivideByZero(string operation, string location) =>
        throw new VelaArithmeticException(operation + " by zero", location);
}

#pragma warning restore CS1591
