using System.Globalization;

namespace Vela.Backend.Portable;

// Values are single-assignment. Only mutable locals and short-circuit joins need slots.
// The LLVM optimizer promotes non-escaping slots to SSA, including loop-carried values.
internal readonly record struct Value(Scalar Type, int Register, string? Constant = null);
internal sealed record Instruction(string Operation, Value Result, Value[] Inputs, int Slot = -1, string? Callee = null, Parameter? Layout = null);
internal abstract record Terminator;
internal sealed record Jump(int Block) : Terminator;
internal sealed record Conditional(Value Condition, int WhenTrue, int WhenFalse) : Terminator;
internal sealed record Finish(Value Value) : Terminator;
internal sealed record FinishRecord(Value[] Values) : Terminator;
internal sealed record Unreachable : Terminator;

internal sealed class BasicBlock(int id)
{
    internal int Id { get; } = id;
    internal List<Instruction> Instructions { get; } = [];
    internal Terminator? End { get; set; }
}

internal sealed record Body(Signature Function, Scalar[] Slots, BasicBlock[] Blocks);

internal sealed class PortableLowering
{
    private readonly List<BasicBlock> _blocks = [new(0)];
    private readonly List<Scalar> _slots = [];
    private readonly Dictionary<int, Value> _values = [];
    private readonly Dictionary<int, int> _mutable = [];
    private readonly Stack<(int Head, int After)> _loops = new();
    private int _next;
    private BasicBlock _block = null!;

    internal Body Lower(Function function)
    {
        _block = _blocks[0];
        foreach (var field in function.Signature.Inputs)
        {
            _values.Add(_next, new Value(field.Type, _next++));
        }

        LowerBlock(function.Body);
        _block.End ??= new Unreachable();
        return new Body(function.Signature, _slots.ToArray(), _blocks.ToArray());
    }

    private BasicBlock NewBlock()
    {
        var block = new BasicBlock(_blocks.Count);
        _blocks.Add(block);
        return block;
    }

    private int Slot(Scalar type)
    {
        _slots.Add(type);
        return _slots.Count - 1;
    }

    private void Store(int slot, Value value) =>
        _block.Instructions.Add(new Instruction("store", default, [value], slot));

    private Value Emit(string operation, Scalar type, Value[] inputs, int slot = -1, string? callee = null, Parameter? layout = null)
    {
        var result = new Value(type, _next++);
        _block.Instructions.Add(new Instruction(operation, result, inputs, slot, callee, layout));
        return result;
    }

    private Value[] LowerFields(RecordValue record)
    {
        var inputs = record.Fields.Select(LowerValue).ToArray();
        if (record.Callback is { } callback)
        {
            // The callback writes each field through its own pointer, like an exported function.
            var first = _slots.Count;
            _slots.AddRange(record.Layout.Fields.Select(static field => field.Type));
            _ = Emit("invoke-record", Scalar.Pointer, [LowerValue(callback), .. inputs], first, layout: record.Layout);
            return record.Layout.Fields.Select((field, i) => Emit("output", field.Type, [], first + i)).ToArray();
        }

        if (record.Producer is null)
        {
            return inputs;
        }

        // One SSA call per initializer, even if several fields are used later.
        var packed = Emit("record-call", Scalar.Aggregate, inputs, callee: record.Producer.Name, layout: record.Layout);
        return record.Layout.Fields.Select((f, i) => Emit("field", f.Type, [packed], i, layout: record.Layout)).ToArray();
    }

    private void LowerBlock(Statement[] statements)
    {
        foreach (var statement in statements)
        {
            if (_block.End is not null)
            {
                return;
            }

            switch (statement)
            {
                case DefineRecord bindingRecord:
                    var fields = LowerFields(bindingRecord.Record);
                    for (var i = 0; i < fields.Length; i++)
                    {
                        _values.Add(bindingRecord.Ids[i], fields[i]);
                    }

                    break;
                case ReturnRecord returned:
                    var components = LowerFields(returned.Record);
                    _block.End = new FinishRecord(components);
                    break;
                case Define binding:
                    var value = LowerValue(binding.Value);
                    if (binding.Mutable)
                    {
                        var slot = Slot(value.Type);
                        _mutable.Add(binding.Id, slot);
                        Store(slot, value);
                    }
                    else
                    {
                        _values.Add(binding.Id, value);
                    }

                    break;
                case SetLocal assignment:
                    Store(_mutable[assignment.Id], LowerValue(assignment.Value));
                    break;
                case Check check:
                    _ = Emit("assert", Scalar.Bool, [LowerValue(check.Condition)]);
                    break;
                case Return statementReturn:
                    var result = LowerValue(statementReturn.Value);
                    _block.End = new Finish(result);
                    break;
                case Dispatch dispatch:
                    LowerDispatch(dispatch);
                    break;
                case Branch branch:
                    var condition = LowerValue(branch.Condition);
                    if (condition.Constant is { } boolean)
                    {
                        LowerBlock(boolean == "true" ? branch.IfTrue : branch.IfFalse);
                        break;
                    }

                    var yes = NewBlock();
                    var no = NewBlock();
                    var join = NewBlock();
                    _block.End = new Conditional(condition, yes.Id, no.Id);
                    _block = yes;
                    LowerBlock(branch.IfTrue);
                    _block.End ??= new Jump(join.Id);
                    _block = no;
                    LowerBlock(branch.IfFalse);
                    _block.End ??= new Jump(join.Id);
                    _block = join;
                    break;
                case RangeLoop range:
                    LowerRange(range);
                    break;
                case Loop loop:
                    var head = NewBlock();
                    var body = NewBlock();
                    var after = NewBlock();
                    _block.End = new Jump(head.Id);
                    _block = head;
                    var test = LowerValue(loop.Condition);
                    _block.End = new Conditional(test, body.Id, after.Id);
                    _block = body;
                    _loops.Push((head.Id, after.Id));
                    LowerBlock(loop.Body);
                    _loops.Pop();
                    _block.End ??= new Jump(head.Id);
                    _block = after;
                    break;
                case LoopExit exit:
                    var targets = _loops.Peek();
                    _block.End = new Jump(exit.Continue ? targets.Head : targets.After);
                    break;
                default:
                    throw new InvalidOperationException("Missing statement lowering.");
            }
        }
    }

    private void LowerDispatch(Dispatch dispatch)
    {
        // Evaluate the selector once. A failed test alone transfers control to the next case.
        var subject = LowerValue(dispatch.Subject);
        var join = NewBlock();
        foreach (var arm in dispatch.Cases)
        {
            var equal = Emit("==", Scalar.Bool, [subject, LowerValue(arm.Test)]);
            var match = NewBlock();
            var next = NewBlock();
            _block.End = new Conditional(equal, match.Id, next.Id);
            _block = match;
            LowerBlock(arm.Body);
            _block.End ??= new Jump(join.Id);
            _block = next;
        }

        LowerBlock(dispatch.Fallback);
        _block.End ??= new Jump(join.Id);
        _block = join;
    }

    private void LowerRange(RangeLoop range)
    {
        // Evaluate bounds once, left to right. Stepping beyond the signed domain ends a range
        // even for an inclusive last value of Int.MaxValue or Long.MinValue.
        var start = LowerValue(range.Start);
        var end = LowerValue(range.End);
        var step = LowerValue(range.Step);
        var zero = new Value(start.Type, -1, "0");
        var nonzero = Emit("!=", Scalar.Bool, [step, zero]);
        _ = Emit("assert", Scalar.Bool, [nonzero]);
        var upward = Emit(">", Scalar.Bool, [step, zero]);
        var slot = Slot(start.Type);
        Store(slot, start);
        var head = NewBlock();
        var body = NewBlock();
        var advance = NewBlock();
        var after = NewBlock();
        _block.End = new Jump(head.Id);
        _block = head;
        var cursor = Emit("load", start.Type, [], slot);
        _values[range.Id] = cursor;
        var forward = Emit(range.Inclusive ? "<=" : "<", Scalar.Bool, [cursor, end]);
        var backward = Emit(range.Inclusive ? ">=" : ">", Scalar.Bool, [cursor, end]);
        var test = Emit("select", Scalar.Bool, [upward, forward, backward]);
        _block.End = new Conditional(test, body.Id, after.Id);
        _block = body;
        _loops.Push((advance.Id, after.Id));
        LowerBlock(range.Body);
        _loops.Pop();
        _block.End ??= new Jump(advance.Id);
        _block = advance;
        var next = Emit("range-step", start.Type, [cursor, step]);
        Store(slot, next);
        var inBounds = Emit("range-valid", Scalar.Bool, [next]);
        _block.End = new Conditional(inBounds, head.Id, after.Id);
        _block = after;
    }

    private Value LowerValue(Expression expression)
    {
        switch (expression)
        {
            case Literal literal:
                return new Value(literal.Type, -1, literal.Text);
            case Local local:
                return _mutable.TryGetValue(local.Id, out var slot) ? Emit("load", local.Type, [], slot) : _values[local.Id];
            case Widen widen:
                return Emit("widen", widen.Type, [LowerValue(widen.Value)]);
            case Negate negate:
                return Emit("neg", negate.Type, [LowerValue(negate.Value)]);
            case Indirect indirect:
                return Emit("invoke", indirect.Type, [LowerValue(indirect.Pointer), .. indirect.Arguments.Select(LowerValue)]);
            case Choice choice:
                var condition = LowerValue(choice.Test);
                if (condition.Constant is "true" or "false")
                {
                    return LowerValue(condition.Constant == "true" ? choice.Yes : choice.No);
                }

                var result = Slot(choice.Type);
                var yes = NewBlock();
                var no = NewBlock();
                var after = NewBlock();
                _block.End = new Conditional(condition, yes.Id, no.Id);
                _block = yes;
                Store(result, LowerValue(choice.Yes));
                _block.End = new Jump(after.Id);
                _block = no;
                Store(result, LowerValue(choice.No));
                _block.End = new Jump(after.Id);
                _block = after;
                return Emit("load", choice.Type, [], result);
            case Call call:
                return Emit("call", call.Type, call.Arguments.Select(LowerValue).ToArray(), callee: call.Function.Name);
            case Binary binary:
                var left = LowerValue(binary.Left);
                if (binary.Op is "&&" or "||")
                {
                    var and = binary.Op == "&&";
                    if (left.Constant is { } boolean)
                    {
                        return (boolean == "true") == and ? LowerValue(binary.Right) : left;
                    }

                    var temporary = Slot(Scalar.Bool);
                    Store(temporary, left);
                    var evaluate = NewBlock();
                    var join = NewBlock();
                    _block.End = new Conditional(left, and ? evaluate.Id : join.Id, and ? join.Id : evaluate.Id);
                    _block = evaluate;
                    Store(temporary, LowerValue(binary.Right));
                    _block.End = new Jump(join.Id);
                    _block = join;
                    return Emit("load", Scalar.Bool, [], temporary);
                }

                var right = LowerValue(binary.Right);
                return Fold(binary, left, right) ?? Emit(binary.Op, binary.Type, [left, right]);
            default:
                throw new InvalidOperationException("Missing expression lowering.");
        }
    }

    // Preserve the checked operation if it would overflow at run time.
    private static Value? Fold(Binary binary, Value left, Value right)
    {
        if (binary.Type is not (Scalar.Int or Scalar.Long or Scalar.UInt) || binary.Op is not ("+" or "-" or "*") ||
            !long.TryParse(left.Constant, CultureInfo.InvariantCulture, out var a) ||
            !long.TryParse(right.Constant, CultureInfo.InvariantCulture, out var b))
        {
            return null;
        }

        var value = binary.Op switch { "+" => (Int128)a + b, "-" => (Int128)a - b, _ => (Int128)a * b };
        var valid = binary.Type switch
        {
            Scalar.Int => value >= int.MinValue && value <= int.MaxValue,
            Scalar.UInt => value >= 0 && value <= uint.MaxValue,
            _ => value >= long.MinValue && value <= long.MaxValue
        };
        return valid ? new Value(binary.Type, -1, value.ToString(CultureInfo.InvariantCulture)) : null;
    }
}
