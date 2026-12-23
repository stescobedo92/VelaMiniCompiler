using System.Globalization;
using System.Text;

namespace Vela.Backend.Portable;

internal sealed class LlvmWriter(StringBuilder ir, bool bound = false)
{
    private int _guard;
    private static string Type(Scalar scalar) => scalar switch
    {
        Scalar.Int or Scalar.UInt => "i32", Scalar.Long => "i64", Scalar.Bool => "i1",
        Scalar.Float => "float", Scalar.Double => "double", Scalar.Pointer => "ptr", _ => throw new InvalidOperationException()
    };

    private static string Aggregate(Parameter layout) => "%vela.record." + layout.Record;

    internal static string AggregateDeclaration(Parameter layout) =>
        Aggregate(layout) + " = type { " + string.Join(", ", layout.Fields.Select(field => Type(field.Type))) + " }";

    private string ExportName(Signature fn) => (bound ? "VelaBound_" : "vela_") + fn.Name;
    private string RecordProducer(Signature fn) => (bound ? "vela.bound.record." : "vela.record.") + fn.Name;

    private static string Input(Scalar type) => type == Scalar.Bool ? "i1 zeroext" : Type(type);
    private static string Output(Scalar type) => type == Scalar.Bool ? "zeroext i1" : Type(type);
    private static string Name(Value value) => value.Constant ?? "%v" + value.Register.ToString(CultureInfo.InvariantCulture);
    private void Line(string text) => ir.Append("  ").AppendLine(text);

    internal void Write(Body body)
    {
        var fn = body.Function;
        var args = string.Join(", ", fn.Inputs.Select((f, i) => $"{Input(f.Type)} %v{i}"));
        if (bound)
        {
            args = "ptr %context, " + args;
        }

        if (fn.RecordResult is { } layout)
        {
            if (fn.Export)
            {
                WriteRecordExport(fn, layout, args);
            }

            ir.AppendLine(CultureInfo.InvariantCulture, $"define internal {Aggregate(layout)} @{RecordProducer(fn)}({args}) {{");
        }
        else
        {
            ir.AppendLine(CultureInfo.InvariantCulture, $"define {(fn.Export ? "" : "internal ")}{Output(fn.Result)} @{ExportName(fn)}({args}) {{");
        }
        ir.AppendLine("entry:");
        for (var i = 0; i < body.Slots.Length; i++)
        {
            Line($"%slot{i} = alloca {Type(body.Slots[i])}");
        }

        Line("br label %b0");
        foreach (var block in body.Blocks)
        {
            ir.AppendLine(CultureInfo.InvariantCulture, $"b{block.Id}:");
            foreach (var instruction in block.Instructions)
            {
                WriteInstruction(instruction);
            }

            Line(block.End switch
            {
                Jump jump => $"br label %b{jump.Block}",
                Conditional branch => $"br i1 {Name(branch.Condition)}, label %b{branch.WhenTrue}, label %b{branch.WhenFalse}",
                FinishRecord record => PackResult(fn.RecordResult!, record.Values, block.Id),
                Finish end => $"ret {Type(end.Value.Type)} {Name(end.Value)}",
                Unreachable => "unreachable",
                _ => throw new InvalidOperationException("Unterminated portable block.")
            });
        }

        if (_guard > 0)
        {
            ir.AppendLine("trap:\n  call void @llvm.trap()\n  unreachable");
        }

        ir.AppendLine("}");
    }

    private string PackResult(Parameter layout, Value[] values, int block)
    {
        var type = Aggregate(layout);
        var packed = "poison";
        for (var i = 0; i < values.Length; i++)
        {
            var next = $"%result{block}.{i}";
            Line($"{next} = insertvalue {type} {packed}, {Type(values[i].Type)} {Name(values[i])}, {i}");
            packed = next;
        }

        return $"ret {type} {packed}";
    }

    // Native struct return conventions differ by ABI. Export individual output pointers and
    // reconstruct the nested record in the caller's C compiler with its own padding rules.
    private void WriteRecordExport(Signature fn, Parameter layout, string inputs)
    {
        var type = Aggregate(layout);
        var outputs = string.Join(", ", layout.Fields.Select((_, i) => $"ptr %out{i}"));
        var parameters = inputs.Length == 0 ? outputs : inputs + ", " + outputs;
        ir.AppendLine(CultureInfo.InvariantCulture, $"define void @{ExportName(fn)}({parameters}) {{");
        ir.AppendLine("entry:");
        for (var i = 0; i < layout.Fields.Length; i++)
        {
            Line($"%missing{i} = icmp eq ptr %out{i}, null");
            if (i != 0)
            {
                Line($"%invalid{i} = or i1 %missing{i}, {(i == 1 ? "%missing0" : $"%invalid{i - 1}")}");
            }
        }

        var invalid = layout.Fields.Length == 1 ? "%missing0" : $"%invalid{layout.Fields.Length - 1}";
        Line($"br i1 {invalid}, label %trap, label %produce");
        ir.AppendLine("trap:\n  call void @llvm.trap()\n  unreachable\nproduce:");
        Line($"%record = call {type} @{RecordProducer(fn)}({inputs})");
        for (var i = 0; i < layout.Fields.Length; i++)
        {
            Line($"%field{i} = extractvalue {type} %record, {i}");
            if (layout.Fields[i].Type == Scalar.Bool)
            {
                Line($"%bool{i} = zext i1 %field{i} to i8");
                Line($"store i8 %bool{i}, ptr %out{i}, align 1");
            }
            else
            {
                Line($"store {Type(layout.Fields[i].Type)} %field{i}, ptr %out{i}, align 1");
            }
        }

        Line("ret void");
        ir.AppendLine("}");
    }

    private void Guard(string condition, bool failure = true)
    {
        var next = $"ok{_guard++}";
        Line(failure
            ? $"br i1 {condition}, label %trap, label %{next}"
            : $"br i1 {condition}, label %{next}, label %trap");
        ir.Append(next).AppendLine(":");
    }

    private void WriteInstruction(Instruction op)
    {
        var id = Name(op.Result);
        var items = op.Inputs;
        var output = op.Result.Type == Scalar.Aggregate ? Aggregate(op.Layout!) : Type(op.Result.Type);
        switch (op.Operation)
        {
            case "store":
                Line($"store {Type(items[0].Type)} {Name(items[0])}, ptr %slot{op.Slot}");
                return;
            case "load":
                Line($"{id} = load {output}, ptr %slot{op.Slot}");
                return;
            case "select":
                Line($"{id} = select i1 {Name(items[0])}, i1 {Name(items[1])}, i1 {Name(items[2])}");
                return;
            case "widen":
                var cast = (items[0].Type, op.Result.Type) switch
                {
                    (Scalar.Int, Scalar.Long) => "sext",
                    (Scalar.UInt, Scalar.Long) => "zext",
                    (Scalar.Float, Scalar.Double) => "fpext",
                    (Scalar.UInt, Scalar.Float or Scalar.Double) => "uitofp",
                    (Scalar.Int or Scalar.Long, Scalar.Float or Scalar.Double) => "sitofp",
                    _ => throw new InvalidOperationException("Invalid portable numeric conversion.")
                };
                Line($"{id} = {cast} {Type(items[0].Type)} {Name(items[0])} to {output}");
                return;
            case "range-step":
                Line($"{id}.sum = call {{ {output}, i1 }} @llvm.sadd.with.overflow.{output}({output} {Name(items[0])}, {output} {Name(items[1])})");
                Line($"{id} = extractvalue {{ {output}, i1 }} {id}.sum, 0");
                Line($"{id}.overflow = extractvalue {{ {output}, i1 }} {id}.sum, 1");
                return;
            case "range-valid":
                Line($"{id} = xor i1 {Name(items[0])}.overflow, true");
                return;
            case "invoke" or "invoke-record":
                var pointer = Name(items[0]);
                var parameters = items.Skip(1).Select(a => $"{Input(a.Type)} {Name(a)}");
                if (bound)
                {
                    parameters = parameters.Prepend("ptr %context");
                }

                Line($"{id}.null = icmp eq ptr {pointer}, null");
                Guard(id + ".null");
                if (op.Operation == "invoke")
                {
                    Line($"{id} = call {Output(op.Result.Type)} {pointer}({string.Join(", ", parameters)})");
                    return;
                }

                // A field that the callback does not write is zero, never what the stack had.
                var outputs = op.Layout!.Fields.Select((field, i) => (Type: field.Type == Scalar.Bool ? "i8" : Type(field.Type), Slot: op.Slot + i)).ToArray();
                foreach (var slot in outputs)
                {
                    Line($"store {slot.Type} zeroinitializer, ptr %slot{slot.Slot}");
                }

                Line($"call void {pointer}({string.Join(", ", parameters.Concat(outputs.Select(slot => $"ptr %slot{slot.Slot}")))})");
                return;
            case "output" when op.Result.Type == Scalar.Bool:
                // C keeps a bool in a byte.
                Line($"{id}.byte = load i8, ptr %slot{op.Slot}");
                Line($"{id} = icmp ne i8 {id}.byte, 0");
                return;
            case "output":
                Line($"{id} = load {output}, ptr %slot{op.Slot}");
                return;
            case "record-call":
                var inputs = string.Join(", ", items.Select(a => $"{Input(a.Type)} {Name(a)}"));
                Line($"{id} = call {output} @vela.record.{op.Callee}({inputs})");
                return;
            case "field":
                Line($"{id} = extractvalue {Aggregate(op.Layout!)} {Name(items[0])}, {op.Slot}");
                return;
            case "call":
                var args = string.Join(", ", items.Select(a => $"{Input(a.Type)} {Name(a)}"));
                Line($"{id} = call {Output(op.Result.Type)} @vela_{op.Callee}({args})");
                return;
            case "assert":
                Guard(Name(items[0]), false);
                return;
        }

        var scalar = items[0].Type;
        var type = Type(scalar);
        var real = scalar is Scalar.Double or Scalar.Float;
        var signed = scalar != Scalar.UInt;
        var a = Name(items[0]);
        var b = items.Length == 2 ? Name(items[1]) : "";
        var code = op.Operation;
        if (code == "neg")
        {
            if (real)
            {
                Line($"{id} = fneg {type} {a}");
                return;
            }

            code = "-";
            b = a;
            a = "0";
        }

        if (code is "<" or "<=" or ">" or ">=" or "==" or "!=")
        {
            var cmp = code switch { "<" => "lt", "<=" => "le", ">" => "gt", ">=" => "ge", "==" => "eq", _ => "ne" };
            var predicate = real ? (cmp == "ne" ? "une" : "o" + cmp)
                : cmp is "eq" or "ne" ? cmp : (signed ? "s" : "u") + cmp;
            Line($"{id} = {(real ? "fcmp" : "icmp")} {predicate} {type} {a}, {b}");
            return;
        }

        if (code is "&" or "|" or "^" or "<<" or ">>")
        {
            if (code is "<<" or ">>")
            {
                Line($"{id}.valid = icmp ult i32 {b}, {(type == "i64" ? 64 : 32)}");
                Guard(id + ".valid", false);
                if (type == "i64")
                {
                    Line($"{id}.count = zext i32 {b} to i64");
                    b = id + ".count";
                }
            }

            var bitwise = code switch { "&" => "and", "|" => "or", "^" => "xor", "<<" => "shl", _ => signed ? "ashr" : "lshr" };
            Line($"{id} = {bitwise} {type} {a}, {b}");
            return;
        }

        var arithmetic = code switch
        {
            "+" => "add", "-" => "sub", "*" => "mul", "/" => "div", "%" => "rem",
            _ => throw new InvalidOperationException("Unknown arithmetic instruction.")
        };

        if (real)
        {
            Line($"{id} = f{arithmetic} {type} {a}, {b}");
            Line($"{id}.low = fcmp ogt {type} {id}, 0xFFF0000000000000");
            Line($"{id}.high = fcmp olt {type} {id}, 0x7FF0000000000000");
            Line($"{id}.finite = and i1 {id}.low, {id}.high");
            Guard(id + ".finite", false);
            return;
        }

        var opcode = (signed ? "s" : "u") + arithmetic;
        if (code is "/" or "%")
        {
            Line($"{id}.zero = icmp eq {type} {b}, 0");
            Guard(id + ".zero");
            if (signed)
            {
                Line($"{id}.minusone = icmp eq {type} {b}, -1");
                if (code == "%")
                {
                    // MIN % -1 is zero in Vela, but poison in LLVM.
                    Line($"{id}.divisor = select i1 {id}.minusone, {type} 1, {type} {b}");
                    b = id + ".divisor";
                }
                else
                {
                    var min = type == "i64" ? "-9223372036854775808" : "-2147483648";
                    Line($"{id}.minimum = icmp eq {type} {a}, {min}");
                    Line($"{id}.overflow = and i1 {id}.minusone, {id}.minimum");
                    Guard(id + ".overflow");
                }
            }

            Line($"{id} = {opcode} {type} {a}, {b}");
            return;
        }

        var pair = $"{{ {type}, i1 }}";
        Line($"{id}.pair = call {pair} @llvm.{opcode}.with.overflow.{type}({type} {a}, {type} {b})");
        Line($"{id} = extractvalue {pair} {id}.pair, 0");
        Line($"{id}.overflow = extractvalue {pair} {id}.pair, 1");
        Guard(id + ".overflow");
    }
}
