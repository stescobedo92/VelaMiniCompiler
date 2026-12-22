using System.Globalization;

namespace Vela.Backend.Portable;

internal static class PlatformContract
{
    internal static RealtimeAnalysis? Check(Function[] functions, PortableProfile profile)
    {
        void Require(string name, int arity)
        {
            var entry = functions.FirstOrDefault(f => f.Signature.Name == name)?.Signature;
            if (entry is not { Export: true, Result: Scalar.Int } || entry.Parameters.Length != arity ||
                entry.Parameters.Any(p => p.Record is not null || p.Fields is not [{ Type: Scalar.Int }]))
            {
                throw new NotSupportedException($"Expected public fn {name}({string.Join(", ", Enumerable.Repeat("Int", arity))}) -> Int.");
            }
        }

        switch (profile)
        {
            case PortableProfile.Application:
                Require("initial", 0);
                Require("update", 2);
                Require("view", 2);
                if (functions.Any(f => f.Signature.Name == "main"))
                {
                    throw new NotSupportedException("The application host supplies main. Remove main from the shared source.");
                }

                break;
            case PortableProfile.KernelX86:
                var handler = functions.FirstOrDefault(f => f.Signature.Name == "handle")?.Signature;
                if (handler is not { Export: true, Parameters.Length: 3, RecordResult.Fields:
                    [{ Name: "state", Type: Scalar.Int }, { Name: "serial", Type: Scalar.Int }, { Name: "screen", Type: Scalar.Int }] } ||
                    handler.Parameters.Any(p => p.Record is not null || p.Fields is not [{ Type: Scalar.Int }]))
                {
                    throw new NotSupportedException("Expected public fn handle(state: Int, device: Int, value: Int) returning a record with Int fields state, serial, screen in that order.");
                }

                break;
            case PortableProfile.RealtimeX86:
                return CheckRealtime(functions);
            default:
                throw new ArgumentOutOfRangeException(nameof(profile));
        }

        return null;
    }

    internal static RealtimeAnalysis CheckRealtime(Function[] functions)
    {
        var tick = functions.FirstOrDefault(f => f.Signature.Name == "tick")?.Signature;
        if (tick is not { Export: true, Result: Scalar.Int, Parameters.Length: 2 } ||
            tick.Parameters.Any(p => p.Record is not null || p.Fields is not [{ Type: Scalar.Int }]))
        {
            throw new NotSupportedException("Expected public fn tick(state: Int, sample: Int) -> Int.");
        }

        return new RealtimeVerifier(functions).Verify();
    }
}

// Analyze bound Vela expressions, before lowering. Expand each call separately with
// actual argument intervals and charge both branches. This is a work bound, not WCET.
internal sealed class RealtimeVerifier(Function[] functions)
{
    private const int NodeLimit = 512;
    private const int DepthLimit = 16;
    private readonly Dictionary<string, Function> _functions = functions.ToDictionary(f => f.Signature.Name, StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
    private int _nodes;
    private int _depth;

    private readonly record struct Bounds(long Min, long Max)
    {
        internal Bounds Union(Bounds other) => new(Math.Min(Min, other.Min), Math.Max(Max, other.Max));
    }

    internal RealtimeAnalysis Verify()
    {
        var range = Visit("tick", [new(0, 255), new(0, 255)]);
        if (range.Min < 0 || range.Max > 255)
        {
            throw Reject("tick must provably return a byte (0..255).");
        }

        if (_visited.Count != _functions.Count)
        {
            throw Reject("Remove functions not reachable from tick.");
        }

        return new(_nodes, _depth, NodeLimit, DepthLimit);
    }

    private static NotSupportedException Reject(string reason) => new("Realtime profile: " + reason);

    private void Charge()
    {
        if (++_nodes > NodeLimit)
        {
            throw Reject($"Expanded work exceeds {NodeLimit} nodes.");
        }
    }

    private Bounds Visit(string name, Bounds[] arguments)
    {
        if (!_active.Add(name))
        {
            throw Reject($"Recursive call to '{name}'.");
        }

        _visited.Add(name);
        _depth = Math.Max(_depth, _active.Count);
        if (_depth > DepthLimit)
        {
            throw Reject($"Call depth exceeds {DepthLimit}.");
        }

        var function = _functions[name];
        if (function.Signature.Result is not (Scalar.Int or Scalar.Bool) ||
            function.Signature.Parameters.Any(p => p.Record is not null || p.Fields is not [{ Type: Scalar.Int or Scalar.Bool }]))
        {
            throw Reject("Only Int and Bool are permitted.");
        }

        var locals = new Dictionary<int, Bounds>();
        for (var i = 0; i < arguments.Length; i++)
        {
            locals.Add(i, arguments[i]);
        }

        Bounds? result = null;
        Block(function.Body);
        _active.Remove(name);
        return result ?? throw Reject("Missing return.");

        void Block(Statement[] statements)
        {
            foreach (var statement in statements)
            {
                Charge();
                switch (statement)
                {
                    case Define { Mutable: false } binding:
                        locals.Add(binding.Id, Evaluate(binding.Value));
                        break;
                    case Return returned:
                        var value = Evaluate(returned.Value);
                        result = result?.Union(value) ?? value;
                        break;
                    case Branch branch:
                        Evaluate(branch.Condition);
                        Block(branch.IfTrue);
                        Block(branch.IfFalse);
                        break;
                    default:
                        throw Reject("Only immutable let bindings, if and return are allowed. Loops and assertions are forbidden.");
                }
            }
        }

        Bounds Evaluate(Expression expression)
        {
            Charge();
            return expression switch
            {
                Literal { Type: Scalar.Bool } => new(0, 1),
                Literal { Type: Scalar.Int } literal => Constant(int.Parse(literal.Text, CultureInfo.InvariantCulture)),
                Local local => locals[local.Id],
                Call call => Visit(call.Function.Name, call.Arguments.Select(Evaluate).ToArray()),
                Choice c => Select(Evaluate(c.Test), Evaluate(c.Yes), Evaluate(c.No)),
                Negate negative => Calculate("-", Constant(0), Evaluate(negative.Value)),
                Binary b => Calculate(b.Op, Evaluate(b.Left), Evaluate(b.Right)),
                _ => throw Reject("Unsupported operand. Use Int, Bool and direct calls.")
            };
        }
    }

    private static Bounds Select(Bounds _, Bounds yes, Bounds no) => yes.Union(no);
    private static Bounds Constant(int value) => new(value, value);

    private static Bounds Calculate(string op, Bounds a, Bounds b)
    {
        var range = op switch
        {
            "+" => new Bounds(a.Min + b.Min, a.Max + b.Max),
            "-" => new Bounds(a.Min - b.Max, a.Max - b.Min),
            "*" => ConstantProduct(a.Min, b.Min).Union(ConstantProduct(a.Min, b.Max))
                .Union(ConstantProduct(a.Max, b.Min)).Union(ConstantProduct(a.Max, b.Max)),
            "&" when b.Min >= 0 => new Bounds(0, b.Max),
            ">>" when b.Min == b.Max && b.Min is >= 0 and <= 31 => new Bounds(a.Min >> (int)b.Min, a.Max >> (int)b.Min),
            "==" or "!=" or "<" or ">" or "<=" or ">=" or "&&" or "||" => new Bounds(0, 1),
            _ => throw Reject($"Cannot prove safety of '{op}' with these operands.")
        };
        return range.Min < int.MinValue || range.Max > int.MaxValue
            ? throw Reject($"Possible Int overflow in '{op}'.")
            : range;

        static Bounds ConstantProduct(long x, long y) => new(x * y, x * y);
    }
}
