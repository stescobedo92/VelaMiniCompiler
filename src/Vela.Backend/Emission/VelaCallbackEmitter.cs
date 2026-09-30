using System.Globalization;

namespace Vela.Backend.Emission;

/// <summary>Helpers for lowering Vela <c>Fn</c> values and lambdas to AOT-safe C# delegates.</summary>
public static class VelaCallbackEmitter
{
    /// <summary>The largest parameter count of the BCL <c>Action</c>/<c>Func</c> delegates.</summary>
    public const int MaximumParameters = 16;

    /// <summary>
    /// Returns the BCL delegate type for <c>Fn&lt;P..., R&gt;</c>, mapping each Vela type with
    /// <paramref name="mapType"/>. Any parameter and return types are supported up to 16 parameters.
    /// </summary>
    public static string CSharpDelegateType(VelaType functionType, Func<VelaType, string> mapType)
    {
        ArgumentNullException.ThrowIfNull(functionType);
        ArgumentNullException.ThrowIfNull(mapType);
        if (!IsSupportedSignature(functionType))
        {
            return "Delegate";
        }

        var arity = functionType.TypeArguments.Count - 1;
        var returnType = functionType.TypeArguments[^1];
        var isAction = returnType.IsSameAs(VelaType.Unit);
        if (arity == 0)
        {
            return isAction ? "Action" : $"Func<{mapType(returnType)}>";
        }

        var builder = new System.Text.StringBuilder(isAction ? "Action<" : "Func<");
        for (var index = 0; index < arity; index++)
        {
            builder.Append(index == 0 ? string.Empty : ", ").Append(mapType(functionType.TypeArguments[index]));
        }

        if (!isAction)
        {
            builder.Append(", ").Append(mapType(returnType));
        }

        return builder.Append('>').ToString();
    }

    /// <summary>Returns the C# delegate type for a Vela function signature <c>Fn&lt;P..., R&gt;</c>.</summary>
    public static string CSharpDelegateType(VelaType functionType)
    {
        ArgumentNullException.ThrowIfNull(functionType);
        if (!string.Equals(functionType.Name, "Fn", StringComparison.Ordinal) || functionType.TypeArguments.Count == 0)
        {
            return "Delegate";
        }

        var parameters = functionType.TypeArguments.Take(functionType.TypeArguments.Count - 1).ToArray();
        var returnType = functionType.TypeArguments[^1];
        if (returnType.IsSameAs(VelaType.Unit))
        {
            return parameters.Length switch
            {
                0 => "Action",
                1 => $"Action<{CSharpPrimitive(parameters[0])}>",
                2 => $"Action<{CSharpPrimitive(parameters[0])}, {CSharpPrimitive(parameters[1])}>",
                _ => "Delegate"
            };
        }

        var result = CSharpPrimitive(returnType);
        return parameters.Length switch
        {
            0 => $"Func<{result}>",
            1 => $"Func<{CSharpPrimitive(parameters[0])}, {result}>",
            2 => $"Func<{CSharpPrimitive(parameters[0])}, {CSharpPrimitive(parameters[1])}, {result}>",
            _ => "Delegate"
        };
    }

    /// <summary>Returns whether the function signature can be lowered to a typed Action/Func.</summary>
    public static bool IsSupportedSignature(VelaType functionType)
    {
        if (!string.Equals(functionType.Name, "Fn", StringComparison.Ordinal) || functionType.TypeArguments.Count == 0)
        {
            return false;
        }

        // Any Vela type works as a parameter or result; only Void parameters and oversized arities do not.
        var arity = functionType.TypeArguments.Count - 1;
        if (arity > MaximumParameters)
        {
            return false;
        }

        for (var index = 0; index < arity; index++)
        {
            if (functionType.TypeArguments[index].IsSameAs(VelaType.Unit))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Allocates a stable synthetic callback name.</summary>
    public static string NextCallbackName(ref int identifier) =>
        "__velaCb" + identifier++.ToString(CultureInfo.InvariantCulture);

    private static string CSharpPrimitive(VelaType type) => type.Name switch
    {
        "Bool" => "bool",
        "Int" => "int",
        "UInt" => "uint",
        "Long" => "long",
        "Float" => "float",
        "Double" => "double",
        "Decimal" => "decimal",
        "Text" => "string",
        "Unit" => "void",
        _ => "object"
    };
}
