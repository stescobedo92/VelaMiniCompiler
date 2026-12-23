using System.Globalization;
using System.Text;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

/// <summary>Checked LLVM module and matching C header. Records are expanded in field order.</summary>
public sealed record PortableModule(string Ir, string Header, IReadOnlyList<string> Exports)
{
    public RealtimeAnalysis? Realtime { get; init; }
}

public enum PortableProfile { Application, KernelX86, RealtimeX86 }

public sealed record RealtimeAnalysis(int ExpandedNodes, int MaxCallDepth, int NodeLimit, int DepthLimit);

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

        return Emit(compilation.ParseResult.Root, compilation.Intermediate, executable, wasi);
    }

    public static PortableModule EmitPlatform(VelaCompilation compilation, PortableProfile profile)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            throw new InvalidOperationException("Resolve source diagnostics before lowering.");
        }

        return Emit(compilation.ParseResult.Root, compilation.Intermediate, false, false, profile);
    }

    public static PortableModule Emit(CompilationUnitSyntax root, bool executable = false, bool wasi = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Emit(root, null, executable, wasi);
    }

    private static PortableModule Emit(CompilationUnitSyntax root, Semantics.VelaIntermediate? model, bool executable, bool wasi, PortableProfile? profile = null) =>
        DeepSyntax.Run(root, () => EmitCore(root, model, executable, wasi, profile));

    private static PortableModule EmitCore(CompilationUnitSyntax root, Semantics.VelaIntermediate? model, bool executable, bool wasi, PortableProfile? profile)
    {
        var functions = new PortableSemantics(model ?? new Semantics.VelaIntermediate(root)).Bind(root);
        var analysis = profile is { } selected ? PlatformContract.Check(functions, selected) : null;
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

        foreach (var layout in functions.Select(f => f.Signature.RecordResult).OfType<Parameter>().DistinctBy(p => p.Record))
        {
            ir.AppendLine(LlvmWriter.AggregateDeclaration(layout));
        }

        foreach (var function in functions)
        {
            var body = new PortableLowering().Lower(function);
            new LlvmWriter(ir).Write(body);
            if (function.Signature.Export && function.Signature.Parameters.Any(p => p.Callback is not null))
            {
                new LlvmWriter(ir, bound: true).Write(body);
            }
        }

        if (executable)
        {
            ir.AppendLine("define i32 @main() {\n  %code = call i32 @vela_main()\n  ret i32 %code\n}");
        }

        var names = exports.Select(s => "vela_" + s.Name).ToList();
        names.AddRange(exports.Where(s => s.Parameters.Any(p => p.Callback is not null)).Select(s => "VelaBound_" + s.Name));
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

        return new(ir.ToString(), Header(exports), names) { Realtime = analysis };
    }

    /// <summary>
    /// Counts the calls of a binding without a lock. The state is the number of calls that are running, plus a bit that says
    /// that the binding has callbacks or another while they change. Every step adds or subtracts, so a call that arrives too
    /// late takes back what it added and no thread has to repeat its attempt.
    /// </summary>
    private const string BindingState = """
        #ifndef VELA_BINDING_STATE
        #define VELA_BINDING_STATE
        #define VELA_STATE_ACTIVE 0x40000000
        #define VELA_STATE_CHANGING 0x20000000
        #if defined(_MSC_VER) && !defined(__clang__)
        #include <intrin.h>
        static inline int32_t vela_state_add(volatile int32_t *state, int32_t change) { return (int32_t)_InterlockedExchangeAdd((volatile long *)state, change); }
        static inline bool vela_state_change(volatile int32_t *state, int32_t from, int32_t to) {
            return _InterlockedCompareExchange((volatile long *)state, to, from) == from;
        }
        #else
        static inline int32_t vela_state_add(volatile int32_t *state, int32_t change) { return __atomic_fetch_add(state, change, __ATOMIC_ACQ_REL); }
        static inline bool vela_state_change(volatile int32_t *state, int32_t from, int32_t to) {
            return __atomic_compare_exchange_n(state, &from, to, false, __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE);
        }
        #endif
        static inline bool vela_state_enter(volatile int32_t *state) {
            if (vela_state_add(state, 1) & VELA_STATE_ACTIVE) return true;
            vela_state_add(state, -1);
            return false;
        }
        #endif
        """;

    private static string Header(Signature[] functions)
    {
        var header = new StringBuilder("#pragma once\n#include <stdint.h>\n#include <stdbool.h>\n");
        if (functions.Any(static fn => fn.Parameters.Any(static p => p.Callback is not null)))
        {
            header.AppendLine(BindingState);
        }

        header.Append("#ifdef __cplusplus\nextern \"C\" {\n#endif\n");
        var written = new HashSet<string>(StringComparer.Ordinal);
        void Declare(Parameter record)
        {
            if (record.Record is null || !written.Add(record.Record))
            {
                return;
            }

            foreach (var child in record.Children!)
            {
                Declare(child);
            }

            header.AppendLine("typedef struct {");
            foreach (var field in record.Children)
            {
                header.AppendLine(CultureInfo.InvariantCulture, $"    {ParameterType(field)} field_{field.Name};");
            }

            header.AppendLine(CultureInfo.InvariantCulture, $"}} Vela_{record.Record};");
        }

        static string ParameterType(Parameter parameter) => parameter.Record is null
            ? CType(parameter.Fields[0].Type) : "Vela_" + parameter.Record;

        foreach (var fn in functions)
        {
            var flattened = new List<string>();
            var wrapped = new List<string>();
            var fields = new List<string>();
            var output = new List<string>();
            var result = fn.RecordResult is null ? CType(fn.Result) : "Vela_" + fn.RecordResult.Record;
            var wireResult = fn.RecordResult is null ? result : "void";
            var handlers = new List<(string Type, string Name)>();
            var boundTypes = new List<string> { "void *" };
            var boundParameters = new List<string>();
            var boundArgs = new List<string>();
            var binding = "VelaBinding_" + fn.Name;
            var thunks = new StringBuilder();

            // C cannot return a record to LLVM in a portable way. When a callback uses records, the header receives their
            // fields and calls the handler of the client. All the callbacks of a function share one context.
            var usesRecords = fn.Parameters.Any(static p => p.Callback is { } callback && (callback.RecordResult is not null || callback.Inputs.Any(static i => i.Record is not null)));

            for (var i = 0; i < fn.Parameters.Length; i++)
            {
                var p = fn.Parameters[i];
                if (p.Callback is { } callback)
                {
                    foreach (var record in callback.Inputs.Append(callback.RecordResult).OfType<Parameter>())
                    {
                        Declare(record);
                    }

                    var suffix = fn.Name + "_" + i.ToString(CultureInfo.InvariantCulture);
                    var alias = "VelaCallback_" + suffix;
                    var handler = "VelaHandler_" + suffix;
                    var fieldTypes = callback.Inputs.SelectMany(static input => input.Fields).Select(static f => CType(f.Type))
                        .Concat(callback.RecordResult?.Fields.Select(static f => CType(f.Type) + " *") ?? []).ToArray();
                    var fieldResult = callback.RecordResult is null ? CType(callback.Result) : "void";
                    var handlerResult = callback.RecordResult is null ? fieldResult : "Vela_" + callback.RecordResult.Record;
                    header.AppendLine(CultureInfo.InvariantCulture, $"typedef {fieldResult} (*{alias})({(fieldTypes.Length == 0 ? "void" : string.Join(", ", fieldTypes))});");
                    header.AppendLine(CultureInfo.InvariantCulture, $"typedef {handlerResult} (*{handler})({string.Join(", ", callback.Inputs.Select(ParameterType).Prepend("void *"))});");
                    flattened.Add(alias);
                    wrapped.Add($"{alias} p{i}");
                    fields.Add($"p{i}");
                    handlers.Add((handler, $"callback{i}"));
                    if (usesRecords)
                    {
                        boundTypes.Add($"{fieldResult} (*)({string.Join(", ", fieldTypes.Prepend("void *"))})");
                        boundArgs.Add("VelaAdapt_" + suffix);
                        AppendThunk(thunks, "VelaAdapt_" + suffix, binding, $"callback{i}", callback, fieldTypes, fieldResult, handlerResult);
                    }
                    else
                    {
                        boundTypes.Add(handler);
                        boundArgs.Add($"self->callback{i}");
                    }
                }
                else
                {
                    Declare(p);
                    var values = p.Fields.Select(f => p.Record is null ? $"p{i}" : $"p{i}.field_{Path(f)}").ToArray();
                    fields.AddRange(values);
                    boundArgs.AddRange(values);
                    flattened.AddRange(p.Fields.Select(f => CType(f.Type)));
                    boundTypes.AddRange(p.Fields.Select(f => CType(f.Type)));
                    wrapped.Add($"{ParameterType(p)} p{i}");
                    boundParameters.Add($"{ParameterType(p)} p{i}");
                }
            }

            if (fn.RecordResult is { } layout)
            {
                Declare(layout);
                var pointers = layout.Fields.Select(f => CType(f.Type) + " *").ToArray();
                flattened.AddRange(pointers);
                boundTypes.AddRange(pointers);
                output.AddRange(layout.Fields.Select(f => "&value.field_" + Path(f)));
                boundArgs.AddRange(layout.Fields.Select(f => "&out->field_" + Path(f)));
            }

            var types = flattened.Count == 0 ? "void" : string.Join(", ", flattened);
            header.AppendLine(CultureInfo.InvariantCulture, $"{wireResult} vela_{fn.Name}({types});");
            if (fn.RecordResult is not null || fn.Parameters.Any(p => p.Record is not null))
            {
                var args = wrapped.Count == 0 ? "void" : string.Join(", ", wrapped);
                var call = $"vela_{fn.Name}({string.Join(", ", fields.Concat(output))})";
                var body = fn.RecordResult is null ? $"return {call};" : $"{result} value; {call}; return value;";
                header.AppendLine(CultureInfo.InvariantCulture, $"static inline {result} VelaCall_{fn.Name}({args}) {{ {body} }}");
            }

            if (handlers.Count > 0)
            {
                var id = fn.Name;
                boundArgs.Insert(0, usesRecords ? "self" : "self->context");
                var callbacks = string.Join(", ", handlers.Select(h => h.Type + " " + h.Name));
                var declarations = string.Join(" ", handlers.Select(h => h.Type + " " + h.Name + ";"));
                var invalid = string.Join(" || ", handlers.Select(h => "!" + h.Name));
                var assignments = string.Join(" ", handlers.Select(h => $"self->{h.Name} = {h.Name};"));
                var empty = string.Join(", ", handlers.Select(_ => "0"));
                boundParameters.Add(result + " *out");
                var invoke = $"VelaBound_{id}({string.Join(", ", boundArgs)});";
                if (fn.RecordResult is null)
                {
                    invoke = "*out = " + invoke;
                }

                header.AppendLine(CultureInfo.InvariantCulture, $$"""
                    /* Caller-owned binding. Keep it at one address until its release. Several threads can invoke it, and one for each thread is faster. */
                    {{wireResult}} VelaBound_{{id}}({{string.Join(", ", boundTypes)}});
                    typedef struct {
                        void *context;
                        void (*release)(void *);
                        volatile int32_t state;
                        {{declarations}}
                    } {{binding}};
                    static inline {{binding}} VelaEmpty_{{id}}(void) {
                        {{binding}} value = { 0, 0, 0, {{empty}} };
                        return value;
                    }
                    static inline bool VelaBind_{{id}}({{binding}} *self, void *context, void (*release)(void *), {{callbacks}}) {
                        if (!self || {{invalid}} || !vela_state_change(&self->state, 0, VELA_STATE_CHANGING)) return false;
                        self->context = context;
                        self->release = release;
                        {{assignments}}
                        vela_state_add(&self->state, VELA_STATE_ACTIVE - VELA_STATE_CHANGING);
                        return true;
                    }
                    {{thunks}}static inline bool VelaInvoke_{{id}}({{binding}} *self, {{string.Join(", ", boundParameters)}}) {
                        if (!self || !out || !vela_state_enter(&self->state)) return false;
                        {{invoke}}
                        vela_state_add(&self->state, -1);
                        return true;
                    }
                    /* Returns false while a call is running, also inside a callback. */
                    static inline bool VelaRelease_{{id}}({{binding}} *self) {
                        if (!self || !vela_state_change(&self->state, VELA_STATE_ACTIVE, VELA_STATE_CHANGING)) return false;
                        void (*release)(void *) = self->release;
                        void *context = self->context;
                        self->context = 0;
                        self->release = 0;
                        vela_state_add(&self->state, -VELA_STATE_CHANGING);
                        if (release) release(context);
                        return true;
                    }
                    """);
            }
        }

        static void AppendThunk(StringBuilder thunks, string name, string binding, string member, Callback callback, string[] types, string result, string handlerResult)
        {
            var parameters = types.Select((type, n) => $"{type}{(type[^1] == '*' ? "" : " ")}a{n}").Prepend("void *context");
            thunks.AppendLine(CultureInfo.InvariantCulture, $"static inline {result} {name}({string.Join(", ", parameters)}) {{");
            thunks.AppendLine(CultureInfo.InvariantCulture, $"    const {binding} *self = (const {binding} *)context;");
            var arguments = new List<string> { "self->context" };
            var next = 0;
            foreach (var (input, i) in callback.Inputs.Select(static (input, i) => (input, i)))
            {
                if (input.Record is null)
                {
                    arguments.Add($"a{next++}");
                    continue;
                }

                thunks.AppendLine(CultureInfo.InvariantCulture, $"    Vela_{input.Record} p{i};");
                foreach (var field in input.Fields)
                {
                    thunks.AppendLine(CultureInfo.InvariantCulture, $"    p{i}.field_{Path(field)} = a{next++};");
                }

                arguments.Add($"p{i}");
            }

            var call = $"self->{member}({string.Join(", ", arguments)});";
            if (callback.RecordResult is null)
            {
                thunks.AppendLine(CultureInfo.InvariantCulture, $"    return {call}");
            }
            else
            {
                thunks.AppendLine(CultureInfo.InvariantCulture, $"    const {handlerResult} value = {call}");
                foreach (var field in callback.RecordResult.Fields)
                {
                    thunks.AppendLine(CultureInfo.InvariantCulture, $"    *a{next++} = value.field_{Path(field)};");
                }
            }

            thunks.AppendLine("}");
        }

        static string Path(Field field) => field.Name.Replace(".", ".field_", StringComparison.Ordinal);

        return header.AppendLine("#ifdef __cplusplus\n}\n#endif").ToString();

        static string CType(Scalar type) => type switch
        {
            Scalar.Bool => "bool", Scalar.Int => "int32_t", Scalar.UInt => "uint32_t",
            Scalar.Long => "int64_t", Scalar.Float => "float", Scalar.Double => "double",
            _ => throw new InvalidOperationException()
        };
    }
}
