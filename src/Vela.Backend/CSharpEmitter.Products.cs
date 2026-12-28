using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;

namespace Vela.Backend;

/// <summary>Writes the products of whole numbers by a number that the compiler knows.</summary>
/// <remarks>
/// Such a product fits when the other operand is between two numbers. They are in a function for each number and type, because
/// .NET only includes a function in the ones that call it when its code is short, and a call without the limits takes less.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    private const string Products = "VelaProducts";

    /// <summary>
    /// Returns a product that only compares <paramref name="value"/> with the limits from which it does not fit, or null when
    /// the value of <paramref name="factor"/> is not known. The products by -1, 0 and 1 have no use for the limits.
    /// </summary>
    private static string? ProductByConstant(VelaType type, ExpressionResult value, ExpressionResult factor, string location)
    {
        var (constant, last) = RangeOf(factor);

        // A number outside its type is the result of an operation that always fails, so the program never uses it.
        if (constant != last || constant is >= -1 and <= 1 || !FullRange(type).Contains(constant) || PureOf(factor) is not { Checks: 0, Steps.Count: 0, Kept.Count: 0 })
        {
            return null;
        }

        // The number itself, and not the variable that has it, because the other operand can change the variable.
        var number = constant.ToString(CultureInfo.InvariantCulture).Replace("-", "Minus", StringComparison.Ordinal);

        // The full name, because a field or a function of the program can be called like the class.
        return $"global::Vela.Generated.{Products}.{type}By{number}({value.Code}, {location})";
    }

    /// <summary>Returns the functions of the products that some code has. The name of each one says what it does, also in the code of a previous build.</summary>
    private static string ProductsOf(string code)
    {
        var writer = new CodeWriter();
        foreach (var product in ProductNames().Matches(code).DistinctBy(static product => product.Value))
        {
            var type = product.Groups["type"].Value == "Int" ? VelaType.Int : VelaType.Long;
            var full = FullRange(type);

            // A text of the program can look like one of these names.
            if (!long.TryParse(product.Groups["number"].Value.Replace("Minus", "-", StringComparison.Ordinal), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var constant)
                || constant is >= -1 and <= 1 || !full.Contains(constant))
            {
                continue;
            }

            var (smallest, largest) = constant > 0 ? (full.Min / constant, full.Max / constant) : (full.Max / constant, full.Min / constant);
            var suffix = type.IsSameAs(VelaType.Long) ? "L" : string.Empty;
            var name = product.Value[(Products.Length + 1)..];
            writer.WriteLine("    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            writer.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"    internal static {CSharpType(type)} {name}({CSharpType(type)} value, string location) => VelaNumeric.MultiplyBy(value, {constant}{suffix}, {smallest}{suffix}, {largest}{suffix}, location);"));
        }

        var functions = writer.ToString();
        return functions.Length == 0 ? functions : $"internal static class {Products}{Environment.NewLine}{{{Environment.NewLine}{functions}}}{Environment.NewLine}";
    }

    [GeneratedRegex($@"\b{Products}\.(?<type>Int|Long)By(?<number>(?:Minus)?[0-9]{{1,19}})(?=\()", RegexOptions.CultureInvariant)]
    private static partial Regex ProductNames();
}
