using System.Globalization;

namespace Vela.Runtime;

#pragma warning disable CS1591 // The overload families are compiler intrinsics documented by Vela's core-module contract.

/// <summary>Provides rounding, trigonometry and logarithms.</summary>
public static partial class VelaMath
{
    internal const int DecimalDigits = 28;
    internal const int DoubleDigits = 15;
    private const int FloatDigits = 6;

    public static float Round(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);
    public static double Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero);
    public static decimal Round(decimal value) => Math.Round(value, MidpointRounding.AwayFromZero);
    public static float Round(float value, int decimals, string location) => MathF.Round(value, Decimals(decimals, FloatDigits, location), MidpointRounding.AwayFromZero);
    public static double Round(double value, int decimals, string location) => Math.Round(value, Decimals(decimals, DoubleDigits, location), MidpointRounding.AwayFromZero);
    public static decimal Round(decimal value, int decimals, string location) => Math.Round(value, Decimals(decimals, DecimalDigits, location), MidpointRounding.AwayFromZero);
    public static float RoundEven(float value) => MathF.Round(value);
    public static double RoundEven(double value) => Math.Round(value);
    public static decimal RoundEven(decimal value) => Math.Round(value);
    public static float RoundEven(float value, int decimals, string location) => MathF.Round(value, Decimals(decimals, FloatDigits, location));
    public static double RoundEven(double value, int decimals, string location) => Math.Round(value, Decimals(decimals, DoubleDigits, location));
    public static decimal RoundEven(decimal value, int decimals, string location) => Math.Round(value, Decimals(decimals, DecimalDigits, location));
    public static float Floor(float value) => MathF.Floor(value);
    public static double Floor(double value) => Math.Floor(value);
    public static decimal Floor(decimal value) => Math.Floor(value);
    public static float Ceil(float value) => MathF.Ceiling(value);
    public static double Ceil(double value) => Math.Ceiling(value);
    public static decimal Ceil(decimal value) => Math.Ceiling(value);
    public static float Truncate(float value) => MathF.Truncate(value);
    public static double Truncate(double value) => Math.Truncate(value);
    public static decimal Truncate(decimal value) => Math.Truncate(value);

    public static double Sin(double value, string location) => Finite(Math.Sin(value), "Double sine", location);
    public static double Cos(double value, string location) => Finite(Math.Cos(value), "Double cosine", location);
    public static double Tan(double value, string location) => Finite(Math.Tan(value), "Double tangent", location);
    public static double Asin(double value, string location) => Ratio(Math.Asin(value), value, "arc sine", location);
    public static double Acos(double value, string location) => Ratio(Math.Acos(value), value, "arc cosine", location);
    public static double Atan(double value, string location) => Finite(Math.Atan(value), "Double arc tangent", location);
    public static double Atan2(double y, double x, string location) => Finite(Math.Atan2(y, x), "Double arc tangent", location);
    public static double Exp(double value, string location) => Finite(Math.Exp(value), "Double exponential", location);
    public static double Log(double value, string location) => Logarithm(Math.Log(value), value, location);
    public static double Log2(double value, string location) => Logarithm(Math.Log2(value), value, location);
    public static double Log10(double value, string location) => Logarithm(Math.Log10(value), value, location);

    /// <summary>Checks how many decimals a rounding keeps.</summary>
    internal static int Decimals(int decimals, int maximum, string location) => (uint)decimals <= (uint)maximum
        ? decimals
        : throw new VelaFormatException(string.Create(CultureInfo.InvariantCulture, $"The number of decimals must be between 0 and {maximum}, but it is {decimals}."), location);

    private static double Finite(double result, string operation, string location) =>
        VelaNumeric.IsFinite(result) ? result : throw new VelaOverflowException(operation, location);

    private static double Ratio(double result, double value, string operation, string location) => VelaNumeric.IsFinite(result)
        ? result
        : throw new VelaArithmeticException(string.Create(CultureInfo.InvariantCulture, $"{operation} of {value}, which is not between -1 and 1"), location);

    private static double Logarithm(double result, double value, string location) => VelaNumeric.IsFinite(result) ? result : throw LogarithmFailure(value, location);

    private static VelaRuntimeException LogarithmFailure(double value, string location) => value <= 0d
        ? new VelaArithmeticException("logarithm of zero or a negative value", location)
        : new VelaOverflowException("Double logarithm", location);
}
