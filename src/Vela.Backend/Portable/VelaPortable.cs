using System.Globalization;
using System.Text;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

/// <summary>Checked LLVM module and matching C header. Records are expanded in field order.</summary>
public sealed record PortableModule(string Ir, string Header, IReadOnlyList<string> Exports);

/// <summary>Bind, lower and emit the allocation-free portable language.</summary>
public static partial class VelaPortable
{
    public static PortableModule Emit(VelaCompilation compilation, bool executable = false, bool wasi = false)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            throw new InvalidOperationException("Resolve source diagnostics before lowering.");
        }

        return Emit(compilation.ParseResult.Root, executable, wasi);
    }

    public static PortableModule Emit(CompilationUnitSyntax root, bool executable = false, bool wasi = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        var functions = new PortableSemantics().Bind(root);
        var exports = functions.Select(f => f.Signature).Where(s => s.Export).ToArray();
        if (exports.Length == 0)
        {
            throw new NotSupportedException("Declare a public function or main for the portable target.");
        }

        if ((executable || wasi) && !exports.Any(s => s is { Name: "main", Result: Scalar.Int, Inputs.Length: 0 }))
        {
            throw new NotSupportedException("An executable requires fn main() -> Int.");
        }

        var ir = new StringBuilder("declare void @llvm.trap()\n");
        foreach (var width in new[] { "i32", "i64" })
        {
            foreach (var op in new[] { "sadd", "ssub", "smul", "uadd", "usub", "umul" })
            {
                ir.AppendLine(CultureInfo.InvariantCulture, $"declare {{ {width}, i1 }} @llvm.{op}.with.overflow.{width}({width}, {width})");
            }
        }

        foreach (var function in functions)
        {
            var body = new PortableLowering().Lower(function);
            new LlvmWriter(ir).Write(body);
        }

        if (executable)
        {
            ir.AppendLine("define i32 @main() {\n  %code = call i32 @vela_main()\n  ret i32 %code\n}");
        }

        var names = exports.Select(s => "vela_" + s.Name).ToList();
        if (wasi)
        {
            ir.AppendLine("""
                declare void @proc_exit(i32) #0
                attributes #0 = { noreturn "wasm-import-module"="wasi_snapshot_preview1" "wasm-import-name"="proc_exit" }
                define void @_start() {
                  %status = call i32 @vela_main()
                  call void @proc_exit(i32 %status)
                  unreachable
                }
                """);
            names.Add("_start");
        }

        return new(ir.ToString(), Header(exports), names);
    }

    private static string Header(Signature[] functions)
    {
        var header = new StringBuilder("#pragma once\n#include <stdint.h>\n#include <stdbool.h>\n#ifdef __cplusplus\nextern \"C\" {\n#endif\n");
        foreach (var record in functions.SelectMany(s => s.Parameters).Where(p => p.Record is not null).DistinctBy(p => p.Record))
        {
            header.AppendLine("typedef struct {");
            foreach (var field in record.Fields)
            {
                header.AppendLine(CultureInfo.InvariantCulture, $"    {CType(field.Type)} field_{field.Name};");
            }

            header.AppendLine(CultureInfo.InvariantCulture, $"}} Vela_{record.Record};");
        }

        foreach (var fn in functions)
        {
            var types = fn.Inputs.Length == 0 ? "void" : string.Join(", ", fn.Inputs.Select(f => CType(f.Type)));
            header.AppendLine(CultureInfo.InvariantCulture, $"{CType(fn.Result)} vela_{fn.Name}({types});");
            if (fn.Parameters.All(p => p.Record is null))
            {
                continue;
            }

            var args = string.Join(", ", fn.Parameters.Select((p, i) =>
                $"{(p.Record is null ? CType(p.Fields[0].Type) : "Vela_" + p.Record)} p{i}"));
            var fields = string.Join(", ", fn.Parameters.SelectMany((p, i) => p.Fields.Select(f =>
                p.Record is null ? $"p{i}" : $"p{i}.field_{f.Name}")));
            header.AppendLine(CultureInfo.InvariantCulture,
                $"static inline {CType(fn.Result)} VelaCall_{fn.Name}({args}) {{ return vela_{fn.Name}({fields}); }}");
        }

        return header.AppendLine("#ifdef __cplusplus\n}\n#endif").ToString();

        static string CType(Scalar type) => type switch
        {
            Scalar.Bool => "bool", Scalar.Int => "int32_t", Scalar.UInt => "uint32_t",
            Scalar.Long => "int64_t", Scalar.Float => "float", Scalar.Double => "double",
            _ => throw new InvalidOperationException()
        };
    }
}
