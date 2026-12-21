using System.Globalization;
using System.Text;

namespace Vela.Backend.Portable;

internal sealed class LlvmWriter(StringBuilder ir)
{
    private int _guard;
    private static string Type(Scalar scalar) => scalar switch
    {
        Scalar.Int or Scalar.UInt => "i32", Scalar.Long => "i64", Scalar.Bool => "i1",
        Scalar.Float => "float", Scalar.Double => "double", _ => throw new InvalidOperationException()
    };

    private static string Input(Scalar type) => type == Scalar.Bool ? "i1 zeroext" : Type(type);
    private static string Output(Scalar type) => type == Scalar.Bool ? "zeroext i1" : Type(type);
    private static string Name(Value value) => value.Constant ?? "%v" + value.Register.ToString(CultureInfo.InvariantCulture);
    private void Line(string text) => ir.Append("  ").AppendLine(text);

    internal void Write(Body body)
    {
        var fn = body.Function;
        var args = string.Join(", ", fn.Inputs.Select((f, i) => $"{Input(f.Type)} %v{i}"));
        ir.AppendLine(CultureInfo.InvariantCulture, $"define {(fn.Export ? "" : "internal ")}{Output(fn.Result)} @vela_{fn.Name}({args}) {{");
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
        var output = Type(op.Result.Type);
        switch (op.Operation)
        {
            case "store":
                Line($"store {Type(items[0].Type)} {Name(items[0])}, ptr %slot{op.Slot}");
                return;
            case "load":
                Line($"{id} = load {output}, ptr %slot{op.Slot}");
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
