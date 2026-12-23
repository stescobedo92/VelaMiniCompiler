using System.Globalization;
using System.Text;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

/// <summary>ATmega2560 image for a reset at address zero, external 16 MHz clock and no interrupts.</summary>
public sealed record AvrFirmware(string IntelHex, RealtimeAnalysis Analysis)
{
    public const int ClockHz = 16_000_000;
    public const int PeriodCycles = 160_000;
    public const int SampleToOutputCycles = 5;
}

public static partial class VelaPortable
{
    /// <summary>Partially evaluate tick over its entire byte domain, without executing user code on the host.</summary>
    public static AvrFirmware EmitAvr(VelaCompilation compilation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            throw new InvalidOperationException("Resolve source diagnostics before lowering.");
        }

        var root = compilation.ParseResult.Root;
        return DeepSyntax.Run(root, () => EmitAvr(root, compilation.Intermediate, cancellationToken));
    }

    private static AvrFirmware EmitAvr(CompilationUnitSyntax root, Semantics.VelaIntermediate? model, CancellationToken cancellationToken)
    {
        var functions = new PortableSemantics(model ?? new Semantics.VelaIntermediate(root)).Bind(root);
        var analysis = PlatformContract.CheckRealtime(functions);
        var table = new AvrTable(functions).Evaluate(cancellationToken);
        return new AvrFirmware(AvrTable.Hex(table), analysis);
    }
}

// The two byte inputs select one of 65,536 precomputed outputs. No user-dependent
// instructions run in the sample loop. Reuse one frame per function (recursion is rejected).
internal sealed class AvrTable(Function[] functions)
{
    private sealed class Frame(Function function)
    {
        internal readonly Statement[] Body = function.Body;
        internal readonly int[] Locals = new int[function.Signature.Inputs.Length + CountBindings(function.Body)];

        private static int CountBindings(Statement[] statements) => statements.Sum(s => s switch
        {
            Define => 1,
            Branch branch => CountBindings(branch.IfTrue) + CountBindings(branch.IfFalse),
            _ => 0
        });
    }

    private readonly Dictionary<string, Frame> _frames = functions.ToDictionary(f => f.Signature.Name, f => new Frame(f), StringComparer.Ordinal);

    internal byte[] Evaluate(CancellationToken cancellation)
    {
        var entry = _frames["tick"];
        var table = new byte[1 << 16];
        for (var state = 0; state < 256; state++)
        {
            cancellation.ThrowIfCancellationRequested();
            entry.Locals[0] = state;
            for (var sample = 0; sample < 256; sample++)
            {
                entry.Locals[1] = sample;
                table[(state << 8) | sample] = checked((byte)Run(entry));
            }
        }

        return table;
    }

    private int Run(Frame frame)
    {
        return Block(frame.Body) ?? throw new InvalidOperationException("Missing return in verified function.");

        int? Block(Statement[] statements)
        {
            foreach (var statement in statements)
            {
                switch (statement)
                {
                    case Define binding:
                        frame.Locals[binding.Id] = ValueOf(binding.Value);
                        break;
                    case Return returned:
                        return ValueOf(returned.Value);
                    case Branch branch:
                        var result = Block(ValueOf(branch.Condition) != 0 ? branch.IfTrue : branch.IfFalse);
                        if (result.HasValue)
                        {
                            return result;
                        }
                        break;
                    default:
                        throw new InvalidOperationException("Unverified AVR statement.");
                }
            }

            return null;
        }

        int ValueOf(Expression expression)
        {
            switch (expression)
            {
                case Local local: return frame.Locals[local.Id];
                case Literal { Type: Scalar.Bool } boolean: return boolean.Text == "true" ? 1 : 0;
                case Literal literal: return int.Parse(literal.Text, CultureInfo.InvariantCulture);
                case Choice choice: return ValueOf(ValueOf(choice.Test) != 0 ? choice.Yes : choice.No);
                case Negate neg: return checked(-ValueOf(neg.Value));
                case Call call:
                    var callee = _frames[call.Function.Name];
                    // A nested argument may call the same helper. Complete arguments before writing its locals.
                    Span<int> inputs = stackalloc int[call.Arguments.Length];
                    for (var i = 0; i < inputs.Length; i++)
                    {
                        inputs[i] = ValueOf(call.Arguments[i]);
                    }

                    inputs.CopyTo(callee.Locals);
                    return Run(callee);
                case Binary op:
                    var a = ValueOf(op.Left);
                    var b = ValueOf(op.Right);
                    return op.Op switch
                    {
                        "+" => checked(a + b), "-" => checked(a - b), "*" => checked(a * b),
                        ">>" => a >> b, "&" or "&&" => a & b, "||" => a | b,
                        "<" => a < b ? 1 : 0, "<=" => a <= b ? 1 : 0,
                        ">" => a > b ? 1 : 0, ">=" => a >= b ? 1 : 0,
                        "==" => a == b ? 1 : 0, "!=" => a != b ? 1 : 0,
                        _ => throw new InvalidOperationException("Unverified AVR operator.")
                    };
                default: throw new InvalidOperationException("Unverified AVR expression.");
            }
        }
    }

    internal static string Hex(byte[] table)
    {
        // Little-endian AVR instructions assembled from eng/tests/atmega2560.S.
        // IN, ELPM, OUT, MOV, two LDI, 39997*(SBIW+BRNE)-1, three NOP, RJMP.
        // 1 + 3 + 1 + 1 + 2 + 159987 + 3 + 2 = 160000 cycles per sample.
        ReadOnlySpan<byte> reset = [0xf8, 0x94, 0x0f, 0xef, 0x07, 0xb9, 0x01, 0xe0, 0x0b, 0xbf, 0xf0, 0xe0,
            0xe0, 0xb1, 0x06, 0x91, 0x08, 0xb9, 0xf0, 0x2f, 0x8d, 0xe3, 0x9c, 0xe9,
            0x01, 0x97, 0xf1, 0xf7, 0, 0, 0, 0, 0, 0, 0xf4, 0xcf];
        var hex = new StringBuilder(180000);
        Data(reset);
        hex.AppendLine(":020000040001F9"); // Extended linear address 0x00010000.
        Data(table);
        return hex.AppendLine(":00000001FF").ToString();

        void Data(ReadOnlySpan<byte> bytes)
        {
            Span<byte> packet = stackalloc byte[21];
            for (var address = 0; address < bytes.Length; address += 16)
            {
                var length = Math.Min(16, bytes.Length - address);
                packet[0] = (byte)length;
                packet[1] = (byte)(address >> 8);
                packet[2] = (byte)address;
                packet[3] = 0;
                bytes.Slice(address, length).CopyTo(packet[4..]);
                var sum = 0;
                foreach (var value in packet[..(length + 4)]) sum += value;
                packet[length + 4] = unchecked((byte)-sum);
                hex.Append(':').AppendLine(Convert.ToHexString(packet[..(length + 5)]));
            }
        }
    }
}
