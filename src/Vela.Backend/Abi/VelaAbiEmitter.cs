using System.Globalization;

namespace Vela.Backend.Abi;

/// <summary>ABI v2 export/import lowering helpers (status + out-buffer protocol).</summary>
public static class VelaAbiEmitter
{
    /// <summary>Returns whether <paramref name="returnType"/> uses the ABI v2/v3 status/out-result protocol.</summary>
    public static bool UsesStatusOutProtocol(VelaType returnType) =>
        returnType.IsSameAs(VelaType.Unit)
        || returnType.IsSameAs(VelaType.Text)
        || returnType.IsSameAs(VelaType.Decimal)
        || returnType.Name is "Array" or "Option";

    /// <summary>Formats the C# export signature return type for ABI v2.</summary>
    public static string ExportReturnCSharpType(VelaType returnType) =>
        UsesStatusOutProtocol(returnType) ? "int" : FfiScalarCSharpType(returnType);

    /// <summary>
    /// Formats additional result-pointer clauses for ABI v2/v3 exports. Unmanaged exports cannot use managed
    /// <c>out</c> parameters, so callers pass the address of their result slot exactly as in the C header.
    /// </summary>
    public static string ExportOutParameterClause(VelaType returnType) => returnType.Name switch
    {
        "Text" or "Array" or "Option" => ", VelaAbiBuffer* result",
        "Decimal" => ", VelaDecimal* result",
        _ => string.Empty
    };

    /// <summary>Maps a runtime exception to a compact ABI status code without allocating.</summary>
    public static string StatusFromCatchArm() => """
        catch (DecoderFallbackException)
                {
                    return (int)VelaAbiStatus.InvalidUtf8;
                }
                catch (ArgumentException)
                {
                    return (int)VelaAbiStatus.InvalidArgument;
                }
                catch (OperationCanceledException)
                {
                    return (int)VelaAbiStatus.Cancelled;
                }
                catch (TimeoutException)
                {
                    return (int)VelaAbiStatus.TimedOut;
                }
                catch
                {
                    return (int)VelaAbiStatus.InternalError;
                }
        """;

    private static string FfiScalarCSharpType(VelaType type) => type.Name switch
    {
        "Bool" => "byte",
        "Int" => "int",
        "UInt" => "uint",
        "Long" => "long",
        "Float" => "float",
        "Double" => "double",
        _ => "nint"
    };

    /// <summary>Formats a C export prototype for ABI v2 headers.</summary>
    public static string FormatCPrototype(string symbol, IReadOnlyList<string> parameters, string returnType, int abiVersion)
    {
        if (abiVersion < 2 || !(returnType is "Text" or "Decimal" or "Unit" || IsComposite(returnType)))
        {
            var cReturn = ToCType(returnType);
            var cParams = parameters.Count == 0
                ? "void"
                : string.Join(", ", parameters.Select((type, index) => $"{ToCType(type)} arg{index.ToString(CultureInfo.InvariantCulture)}"));
            return $"{cReturn} {symbol}({cParams});";
        }

        var inputs = parameters.Select((type, index) => $"{ToCType(type)} arg{index.ToString(CultureInfo.InvariantCulture)}").ToList();
        if (returnType == "Text" || IsComposite(returnType))
        {
            inputs.Add("vela_buffer* result");
        }
        else if (returnType == "Decimal")
        {
            inputs.Add("vela_decimal* result");
        }

        var joined = inputs.Count == 0 ? "void" : string.Join(", ", inputs);
        return $"vela_status {symbol}({joined});";
    }

    private static bool IsComposite(string type) =>
        type.StartsWith("Array<", StringComparison.Ordinal) || type.StartsWith("Option<", StringComparison.Ordinal);

    private static string ToCType(string velaType) => IsComposite(velaType)
        ? "vela_buffer"
        : velaType switch
    {
        "Bool" => "uint8_t",
        "Int" => "int32_t",
        "UInt" => "uint32_t",
        "Long" => "int64_t",
        "Float" => "float",
        "Double" => "double",
        "Decimal" => "vela_decimal",
        "Text" => "vela_text",
        "Unit" => "void",
        _ => "void*"
    };
}
