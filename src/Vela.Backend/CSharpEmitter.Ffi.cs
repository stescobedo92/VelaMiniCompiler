using System.Globalization;
using System.Text;
using Vela.Backend.Abi;
using Vela.Backend.Emission;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private void EmitNativeExports(CompilationUnitSyntax root)
    {
        var ffiFunctions = root.Members.OfType<FunctionDeclarationSyntax>()
            .Where(static function => function.FfiKeyword is not null)
            .ToArray();
        foreach (var function in ffiFunctions)
        {
            if (function.PublicKeyword is null)
            {
                Report("VEL3010", function.FfiKeyword!.Span, "An FFI function must be declared public.", "Use 'public ffi fn'.");
            }
        }

        _writer.WriteLine("public static class VelaExports");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var function in ffiFunctions)
        {
            EmitNativeExport(function);
        }

        // Shared ABI v2 lifecycle symbol — only once per library, zero cost when unused by callers.
        _writer.WriteLine("[UnmanagedCallersOnly(EntryPoint = \"vela_buffer_release\", CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]");
        _writer.WriteLine("public static void BufferRelease(VelaAbiBuffer value) { if (value.AllocatorId == 0) value.Free(); }");
        _writer.WriteLine();

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitNativeExport(FunctionDeclarationSyntax function)
    {
        if (function.AsyncKeyword is not null)
        {
            Report("VEL3019", function.AsyncKeyword.Span, "An async function cannot be exported through the native FFI.", "Expose a synchronous ABI-safe wrapper instead.");
            return;
        }

        if (function.GenericParameters.Count != 0)
        {
            Report("VEL3010", function.Identifier.Span, "FFI functions cannot be generic.", "Expose a concrete FFI-safe signature.");
            return;
        }

        var returnType = ResolveType(function.ReturnType, CurrentGenericNames, function.Identifier.Span, VelaType.Unit, allowVoid: true);
        var parameterTypes = function.Parameters.Select(parameter => ResolveType(parameter.Type, CurrentGenericNames, parameter.Type.Span)).ToArray();
        if (!IsFfiSafe(returnType) || parameterTypes.Any(type => !IsFfiSafe(type)))
        {
            Report("VEL3010", function.Identifier.Span, $"FFI function '{function.Identifier.Text}' uses a type that is not ABI-safe.", "Use primitive values, Text, Decimal, Unit, or Array/Option of one scalar type at the shared-library boundary.");
            return;
        }

        var symbol = $"vela_{SanitizeNativeName(_libraryPackageName)}_{SanitizeNativeName(function.Identifier.Text)}";
        _ffiExports.Add(new VelaFfiExport(function.Identifier.Text, symbol, parameterTypes.Select(static type => type.ToString()).ToArray(), returnType.ToString()));

        // The names of the program could hide what the wrapper uses, such as Program or its result.
        var names = Enumerable.Range(0, parameterTypes.Length).Select(static index => "argument" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var parameters = string.Join(", ", parameterTypes.Zip(names, static (type, name) => $"{FfiCSharpType(type)} {name}"));
        var outClause = VelaAbiEmitter.ExportOutParameterClause(returnType);
        if (parameters.Length == 0 && outClause.StartsWith(", ", StringComparison.Ordinal))
        {
            outClause = outClause[2..];
        }

        var exportReturn = VelaAbiEmitter.ExportReturnCSharpType(returnType);
        var arguments = parameterTypes.Zip(names, FfiIncomingCode);
        var name = EscapeIdentifier(_modules.FunctionKey(function.Identifier));
        var invocation = $"Program.{name}({string.Join(", ", arguments)})";
        var hasResultPointer = returnType.IsSameAs(VelaType.Text) || returnType.IsSameAs(VelaType.Decimal) || returnType.Name is "Array" or "Option";
        _writer.WriteLine($"[UnmanagedCallersOnly(EntryPoint = \"{symbol}\", CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]");
        _writer.WriteLine($"public static {(hasResultPointer ? "unsafe " : string.Empty)}{exportReturn} {name}({parameters}{outClause})");
        _writer.WriteLine("{");
        _writer.Indent();
        if (!VelaAbiEmitter.UsesStatusOutProtocol(returnType))
        {
            // Hot scalar path: direct return, no status/out allocation.
            _writer.WriteLine($"return {FfiOutgoingCode(returnType, invocation)};");
            _writer.Unindent();
            _writer.WriteLine("}");
            _writer.WriteLine();
            return;
        }

        if (hasResultPointer)
        {
            _writer.WriteLine("if (result is not null) { *result = default; }");
        }

        _writer.WriteLine("try");
        _writer.WriteLine("{");
        _writer.Indent();
        if (returnType.IsSameAs(VelaType.Unit))
        {
            _writer.WriteLine(invocation + ";");
            _writer.WriteLine("return (int)VelaAbiStatus.Success;");
        }
        else if (returnType.IsSameAs(VelaType.Text))
        {
            _writer.WriteLine($"var __value = {invocation};");
            _writer.WriteLine("if (result is not null) { *result = VelaAbiBuffer.FromUtf8(__value); }");
            _writer.WriteLine("return (int)VelaAbiStatus.Success;");
        }
        else if (returnType.Name == "Array")
        {
            _writer.WriteLine($"var __value = {invocation};");
            _writer.WriteLine("if (result is not null) { *result = VelaAbiCodec.EncodeArray(__value); }");
            _writer.WriteLine("return (int)VelaAbiStatus.Success;");
        }
        else if (returnType.Name == "Option")
        {
            _writer.WriteLine($"var __value = {invocation};");
            _writer.WriteLine("if (result is not null) { *result = VelaAbiCodec.EncodeOption(__value); }");
            _writer.WriteLine("return (int)VelaAbiStatus.Success;");
        }
        else
        {
            _writer.WriteLine($"var __value = {invocation};");
            _writer.WriteLine("if (result is not null) { *result = VelaDecimal.FromDecimal(__value); }");
            _writer.WriteLine("return (int)VelaAbiStatus.Success;");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine(VelaAbiEmitter.StatusFromCatchArm().TrimEnd());
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine();
    }

    // A native library prints by itself, so what the program printed before the call goes out first.
    private const string FlushOutput = "VelaConsole.Flush();";

    private void EmitImportedBindings()
    {
        _writer.WriteLine("internal static partial class VelaImports");
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var pair in _importsByAlias.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            var release = "Release_" + SanitizeNativeName(pair.Key);
            if (pair.Value.Manifest.AbiVersion >= 2 && pair.Value.Manifest.Exports.Any(e =>
                e.ReturnType == "Text" || IsCompositeType(ParseAbiType(e.ReturnType))))
            {
                _writer.WriteLine($"[LibraryImport(\"{EscapeStringForAttribute(pair.Value.LibraryName)}\", EntryPoint = \"vela_buffer_release\")]");
                _writer.WriteLine("[UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]");
                _writer.WriteLine($"private static partial void {release}(VelaAbiBuffer value);");
            }

            foreach (var exportItem in pair.Value.Manifest.Exports.OrderBy(static exportItem => exportItem.Symbol, StringComparer.Ordinal))
            {
                var returnType = ParseAbiType(exportItem.ReturnType);
                var parameterTypes = exportItem.Parameters.Select(ParseAbiType).ToArray();
                if (!IsInteropImportSafe(returnType) || parameterTypes.Any(type => !IsInteropImportSafe(type))
                    || ((IsCompositeType(returnType) || parameterTypes.Any(IsCompositeType)) && pair.Value.Manifest.AbiVersion < 3))
                {
                    continue;
                }

                var methodName = ImportedMethodName(pair.Key, exportItem.Name);
                var rawName = "Raw" + methodName;
                var abiV2 = pair.Value.Manifest.AbiVersion >= 2;
                var needsWireWrapper = RequiresWireWrapper(returnType) || parameterTypes.Any(RequiresWireWrapper)
                    || (abiV2 && VelaAbiEmitter.UsesStatusOutProtocol(returnType));
                if (!needsWireWrapper)
                {
                    var parameters = string.Join(", ", parameterTypes.Select((type, index) => $"{CSharpType(type)} value{index.ToString(CultureInfo.InvariantCulture)}"));
                    _writer.WriteLine($"[LibraryImport(\"{EscapeStringForAttribute(pair.Value.LibraryName)}\", EntryPoint = \"{EscapeStringForAttribute(exportItem.Symbol)}\")]");
                    _writer.WriteLine("[UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]");
                    _writer.WriteLine($"private static partial {CSharpType(returnType)} {rawName}({parameters});");
                    _writer.WriteLine();
                    var values = string.Join(", ", parameterTypes.Select((_, index) => $"value{index.ToString(CultureInfo.InvariantCulture)}"));
                    _writer.WriteLine($"internal static {CSharpType(returnType)} {methodName}({parameters}) {{ {FlushOutput} {(returnType.IsSameAs(VelaType.Unit) ? "" : "return ")}{rawName}({values}); }}");
                    _writer.WriteLine();
                    continue;
                }

                var rawParameters = string.Join(", ", parameterTypes.Select((type, index) => $"{FfiCSharpType(type)} value{index.ToString(CultureInfo.InvariantCulture)}"));
                if (abiV2 && (returnType.IsSameAs(VelaType.Text) || IsCompositeType(returnType)))
                {
                    rawParameters = string.IsNullOrEmpty(rawParameters) ? "out VelaAbiBuffer result" : rawParameters + ", out VelaAbiBuffer result";
                }
                else if (abiV2 && returnType.IsSameAs(VelaType.Decimal))
                {
                    rawParameters = string.IsNullOrEmpty(rawParameters) ? "out VelaDecimal result" : rawParameters + ", out VelaDecimal result";
                }

                var rawReturn = abiV2 && VelaAbiEmitter.UsesStatusOutProtocol(returnType) ? "int" : FfiCSharpType(returnType);
                _writer.WriteLine($"[LibraryImport(\"{EscapeStringForAttribute(pair.Value.LibraryName)}\", EntryPoint = \"{EscapeStringForAttribute(exportItem.Symbol)}\")]");
                _writer.WriteLine("[UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]");
                _writer.WriteLine($"private static partial {rawReturn} {rawName}({rawParameters});");
                _writer.WriteLine();

                var managedParameters = string.Join(", ", parameterTypes.Select((type, index) => $"{CSharpType(type)} value{index.ToString(CultureInfo.InvariantCulture)}"));
                var managedReturn = returnType.IsSameAs(VelaType.Unit) ? "void" : CSharpType(returnType);
                var located = managedParameters.Length == 0 ? "string sourceLocation" : managedParameters + ", string sourceLocation";
                _writer.WriteLine($"internal static {managedReturn} {methodName}({(ReportsStatus(pair.Value, returnType) ? located : managedParameters)})");
                _writer.WriteLine("{");
                _writer.Indent();
                _writer.WriteLine(FlushOutput);
                // Wire values that own unmanaged memory are released after the call, on success and on failure.
                var textParams = Enumerable.Range(0, parameterTypes.Length).Where(index => parameterTypes[index].IsSameAs(VelaType.Text) || IsCompositeType(parameterTypes[index])).ToArray();
                if (textParams.Length > 0)
                {
                    foreach (var index in textParams)
                    {
                        var type = parameterTypes[index].IsSameAs(VelaType.Text) ? "VelaText" : "VelaAbiBuffer";
                        _writer.WriteLine($"{type} __wire{index.ToString(CultureInfo.InvariantCulture)} = default;");
                    }

                    _writer.WriteLine("try");
                    _writer.WriteLine("{");
                    _writer.Indent();
                }

                for (var index = 0; index < parameterTypes.Length; index++)
                {
                    if (parameterTypes[index].IsSameAs(VelaType.Text))
                    {
                        _writer.WriteLine($"__wire{index.ToString(CultureInfo.InvariantCulture)} = VelaText.FromString(value{index.ToString(CultureInfo.InvariantCulture)});");
                    }
                    else if (parameterTypes[index].IsSameAs(VelaType.Decimal))
                    {
                        _writer.WriteLine($"var __wire{index.ToString(CultureInfo.InvariantCulture)} = VelaDecimal.FromDecimal(value{index.ToString(CultureInfo.InvariantCulture)});");
                    }
                    else if (parameterTypes[index].Name == "Array")
                    {
                        _writer.WriteLine($"__wire{index.ToString(CultureInfo.InvariantCulture)} = VelaAbiCodec.EncodeArray(value{index.ToString(CultureInfo.InvariantCulture)});");
                    }
                    else if (parameterTypes[index].Name == "Option")
                    {
                        _writer.WriteLine($"__wire{index.ToString(CultureInfo.InvariantCulture)} = VelaAbiCodec.EncodeOption(value{index.ToString(CultureInfo.InvariantCulture)});");
                    }
                }

                var callArgs = string.Join(", ", parameterTypes.Select((type, index) =>
                    type.IsSameAs(VelaType.Text) || type.IsSameAs(VelaType.Decimal) || IsCompositeType(type)
                        ? $"__wire{index.ToString(CultureInfo.InvariantCulture)}"
                        : $"value{index.ToString(CultureInfo.InvariantCulture)}"));

                if (abiV2 && IsCompositeType(returnType))
                {
                    var statusCall = string.IsNullOrEmpty(callArgs) ? $"{rawName}(out var __buf)" : $"{rawName}({callArgs}, out var __buf)";
                    var decode = returnType.Name == "Array"
                        ? $"VelaAbiCodec.DecodeArray<{CSharpType(returnType.TypeArguments[0])}>(__buf)"
                        : $"VelaAbiCodec.DecodeOption<{CSharpType(returnType.TypeArguments[0])}>(__buf)";
                    _writer.WriteLine($"var __status = {statusCall};");
                    _writer.WriteLine("if (__status != (int)VelaAbiStatus.Success) { " + release + "(__buf); throw VelaAbiFailure.Create(__status, sourceLocation); }");
                    _writer.WriteLine($"try {{ return {decode}; }}");
                    _writer.WriteLine($"finally {{ {release}(__buf); }}");
                }
                else if (abiV2 && returnType.IsSameAs(VelaType.Text))
                {
                    var statusCall = string.IsNullOrEmpty(callArgs) ? $"{rawName}(out var __buf)" : $"{rawName}({callArgs}, out var __buf)";
                    _writer.WriteLine($"var __status = {statusCall};");
                    _writer.WriteLine("if (__status != (int)VelaAbiStatus.Success) { " + release + "(__buf); throw VelaAbiFailure.Create(__status, sourceLocation); }");
                    _writer.WriteLine("try { return __buf.ToUtf8String(); }");
                    _writer.WriteLine($"finally {{ {release}(__buf); }}");
                }
                else if (abiV2 && returnType.IsSameAs(VelaType.Decimal))
                {
                    var statusCall = string.IsNullOrEmpty(callArgs) ? $"{rawName}(out var __dec)" : $"{rawName}({callArgs}, out var __dec)";
                    _writer.WriteLine($"var __status = {statusCall};");
                    _writer.WriteLine("if (__status != (int)VelaAbiStatus.Success) { throw VelaAbiFailure.Create(__status, sourceLocation); }");
                    _writer.WriteLine("return __dec.ToDecimal();");
                }
                else if (abiV2 && returnType.IsSameAs(VelaType.Unit))
                {
                    _writer.WriteLine($"var __status = {rawName}({callArgs});");
                    _writer.WriteLine("if (__status != (int)VelaAbiStatus.Success) { throw VelaAbiFailure.Create(__status, sourceLocation); }");
                }
                else if (returnType.IsSameAs(VelaType.Unit))
                {
                    _writer.WriteLine($"{rawName}({callArgs});");
                }
                else if (returnType.IsSameAs(VelaType.Text))
                {
                    _writer.WriteLine($"var __result = {rawName}({callArgs});");
                    _writer.WriteLine("try { return __result.ToManagedString(); }");
                    _writer.WriteLine("finally { VelaText.Free(__result); }");
                }
                else if (returnType.IsSameAs(VelaType.Decimal))
                {
                    _writer.WriteLine($"return {rawName}({callArgs}).ToDecimal();");
                }
                else
                {
                    var rawCall = rawName + "(" + callArgs + ")";
                    _writer.WriteLine($"return {FfiIncomingCode(returnType, rawCall)};");
                }

                if (textParams.Length > 0)
                {
                    _writer.Unindent();
                    _writer.WriteLine("}");
                    _writer.WriteLine("finally");
                    _writer.WriteLine("{");
                    _writer.Indent();
                    foreach (var index in textParams)
                    {
                        _writer.WriteLine(parameterTypes[index].IsSameAs(VelaType.Text)
                            ? $"VelaText.Free(__wire{index.ToString(CultureInfo.InvariantCulture)});"
                            : $"__wire{index.ToString(CultureInfo.InvariantCulture)}.Free();");
                    }

                    _writer.Unindent();
                    _writer.WriteLine("}");
                }

                _writer.Unindent();
                _writer.WriteLine("}");
                _writer.WriteLine();
            }
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private static bool RequiresWireWrapper(VelaType type) => type.IsSameAs(VelaType.Text) || type.IsSameAs(VelaType.Decimal) || IsCompositeType(type);

    private static bool IsCompositeType(VelaType type) => type.Name is "Array" or "Option" && type.TypeArguments.Count == 1;
    private ExpressionResult EmitImportedFunctionCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, VelaLibraryImport importItem, Scope scope)
    {
        if (call.TypeArguments.Count != 0)
        {
            Report("VEL3006", call.Span, "Native package imports do not accept generic type arguments.");
        }

        var exportItem = importItem.Manifest.Exports.FirstOrDefault(candidate => candidate.Name == member.Member.Text);
        if (exportItem is null)
        {
            Report("VEL3005", member.Member.Span, $"Package '{importItem.PackageName}' does not export function '{member.Member.Text}'.", "Use a function listed in the package ABI manifest.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var returnType = ParseAbiType(exportItem.ReturnType);
        var parameterTypes = exportItem.Parameters.Select(ParseAbiType).ToArray();
        if (!IsInteropImportSafe(returnType) || parameterTypes.Any(type => !IsInteropImportSafe(type))
            || ((IsCompositeType(returnType) || parameterTypes.Any(IsCompositeType)) && importItem.Manifest.AbiVersion < 3))
        {
            Report("VEL3010", member.Member.Span, $"Package function '{member.Member.Text}' uses an ABI type not supported by the current native importer.", "Use Bool, Int, UInt, Long, Float, Double, Decimal, Text, Unit, or (with ABI v3) Array/Option of one scalar type at the ABI boundary.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var arguments = call.Arguments.Select(argument => EmitExpression(argument.Expression, scope)).ToArray();
        if (arguments.Length != parameterTypes.Length)
        {
            Report("VEL3006", call.Span, $"Package function '{member.Member.Text}' expects {parameterTypes.Length} argument(s), but received {arguments.Length}.");
        }

        var argumentCodes = arguments.Select((argument, index) =>
        {
            if (index >= parameterTypes.Length)
            {
                return argument.Code;
            }

            EnsureAssignable(parameterTypes[index], argument.Type, call.Arguments[index].Span);
            return CoerceCode(parameterTypes[index], argument, call.Arguments[index]);
        });
        var invocation = new ExpressionResult(returnType, $"VelaImports.{ImportedMethodName(member.Receiver is NameExpressionSyntax receiver ? receiver.Identifier.Text : string.Empty, exportItem.Name)}({string.Join(", ", argumentCodes)})");
        return ReportsStatus(importItem, returnType) ? WithSourceLocation(invocation, call) : invocation;
    }

    /// <summary>Tells whether an imported function returns a status, so that its failure reaches the program.</summary>
    private static bool ReportsStatus(VelaLibraryImport import, VelaType returnType) =>
        import.Manifest.AbiVersion >= 2 && VelaAbiEmitter.UsesStatusOutProtocol(returnType);

    private static bool IsFfiScalar(VelaType type) => type.Name is "Bool" or "Int" or "UInt" or "Long" or "Float" or "Double" or "Decimal" or "Text";

    private static bool IsFfiSafe(VelaType type) =>
        IsFfiScalar(type)
        || type.IsSameAs(VelaType.Unit)
        || (IsCompositeType(type) && IsFfiScalar(type.TypeArguments[0]));

    private static bool IsInteropImportSafe(VelaType type) => IsFfiSafe(type);

    private static VelaType ParseAbiType(string value)
    {
        // Composite ABI types carry exactly one scalar argument: Array<Int>, Option<Text>, and so on.
        var open = value.IndexOf('<', StringComparison.Ordinal);
        if (open > 0 && value.EndsWith('>'))
        {
            var name = value[..open];
            var inner = value[(open + 1)..^1].Trim();
            return name is "Array" or "Option" ? new VelaType(name, [ParseAbiType(inner)]) : VelaType.Unknown;
        }

        return value switch
        {
            "Bool" => VelaType.Bool,
            "Int" => VelaType.Int,
            "UInt" => VelaType.UInt,
            "Long" => VelaType.Long,
            "Float" => VelaType.Float,
            "Double" => VelaType.Double,
            "Decimal" => VelaType.Decimal,
            "Text" => VelaType.Text,
            "Unit" => VelaType.Unit,
            _ => VelaType.Unknown
        };
    }

    private static string ImportedMethodName(string alias, string name) => "Import_" + SanitizeNativeName(alias) + "_" + SanitizeNativeName(name);

    private static string EscapeStringForAttribute(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string FfiCSharpType(VelaType type) => type.Name switch
    {
        "Bool" => "byte",
        "Int" => "int",
        "UInt" => "uint",
        "Long" => "long",
        "Float" => "float",
        "Double" => "double",
        "Decimal" => "VelaDecimal",
        "Text" => "VelaText",
        "Array" or "Option" => "VelaAbiBuffer",
        "Unit" => "void",
        "Tuple" when type.TypeArguments.Count is >= 2 and <= 8 => $"({string.Join(", ", type.TypeArguments.Select(CSharpType))})",
        _ => "nint"
    };

    private static string FfiIncomingCode(VelaType type, string code) => type.Name switch
    {
        "Bool" => $"{code} != 0",
        "Decimal" => $"{code}.ToDecimal()",
        "Text" => $"{code}.ToManagedString()",
        "Array" => $"VelaAbiCodec.DecodeArray<{CSharpType(type.TypeArguments[0])}>({code})",
        "Option" => $"VelaAbiCodec.DecodeOption<{CSharpType(type.TypeArguments[0])}>({code})",
        _ => code
    };

    private static string FfiOutgoingCode(VelaType type, string code) => type.Name switch
    {
        "Bool" => $"(byte)({code} ? 1 : 0)",
        "Decimal" => $"VelaDecimal.FromDecimal({code})",
        "Text" => $"VelaText.FromString({code})",
        _ => code
    };

    private static string SanitizeNativeName(string value)
    {
        var normalized = new string(value.Select(static character => char.IsLetterOrDigit(character) || character == '_' ? character : '_').ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? "package" : normalized;
    }
}
