using System.Globalization;
using System.Text;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

/// <summary>LLVM module and matching C ABI for the checked, allocation-free Int subset.</summary>
public sealed record PortableModule(string Ir, string Header, IReadOnlyList<string> Exports);

/// <summary>A fail-closed backend for pure, straight-line 32-bit integer functions.</summary>
public static class VelaPortable
{
    // Typed high-level expressions are independent of the source parser and backend spelling.
    private abstract record IntExpression;
    private sealed record Literal(int Value) : IntExpression;
    private sealed record Local(string Name) : IntExpression;
    private sealed record Arithmetic(string Op, IntExpression Left, IntExpression Right) : IntExpression;
    private sealed record Invoke(string Name, IntExpression[] Arguments) : IntExpression;
    private sealed record Binding(string Name, IntExpression Value);
    private sealed record Function(string Name, bool Export, string[] Parameters, Binding[] Locals, IntExpression Result);

    // The middle representation is single-assignment. Reusing a local never repeats a call or a checked operation.
    private readonly record struct Operand(int Number, bool Constant)
    {
        public override string ToString() => (Constant ? "" : "%v") + Number.ToString(CultureInfo.InvariantCulture);
    }

    private sealed record Instruction(Operand Result, string Opcode, Operand[] Arguments, string? Callee = null);

    public static PortableModule Emit(VelaCompilation compilation, bool executable = false)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.HasErrors)
        {
            throw new InvalidOperationException("Resolve source diagnostics before lowering.");
        }

        var members = compilation.ParseResult.Root.Members;
        if (members.Count == 0 || members.Any(m => m is not FunctionDeclarationSyntax))
        {
            throw new NotSupportedException("Portable programs contain only Int functions.");
        }

        var functions = members.Cast<FunctionDeclarationSyntax>().Select(Bind).ToArray();
        var signatures = functions.ToDictionary(f => f.Name, f => f.Parameters.Length, StringComparer.Ordinal);
        if (executable && (!signatures.TryGetValue("main", out var arity) || arity != 0))
        {
            throw new NotSupportedException("A native executable requires fn main() -> Int.");
        }

        var ir = new StringBuilder();
        var header = new StringBuilder("#pragma once\n#include <stdint.h>\n#ifdef __cplusplus\nextern \"C\" {\n#endif\n");
        var exports = new List<string>();
        ir.AppendLine("declare void @llvm.trap()");
        foreach (var op in new[] { "sadd", "ssub", "smul" })
        {
            ir.AppendLine(CultureInfo.InvariantCulture, $"declare {{ i32, i1 }} @llvm.{op}.with.overflow.i32(i32, i32)");
        }

        foreach (var function in functions)
        {
            var symbol = "vela_" + function.Name;
            if (function.Export)
            {
                exports.Add(symbol);
                var parameters = function.Parameters.Length == 0 ? "void" : string.Join(", ", function.Parameters.Select(_ => "int32_t"));
                header.AppendLine(CultureInfo.InvariantCulture, $"int32_t {symbol}({parameters});");
            }

            var lowering = new Lowering(signatures);
            var result = lowering.Lower(function);
            var parametersIr = string.Join(", ", function.Parameters.Select((_, i) => $"i32 %v{i}"));
            var linkage = function.Export ? "" : "internal ";
            ir.AppendLine(CultureInfo.InvariantCulture, $"define {linkage}i32 @{symbol}({parametersIr}) {{");
            foreach (var instruction in lowering.Instructions)
            {
                var id = instruction.Result;
                var args = string.Join(", ", instruction.Arguments.Select(a => $"i32 {a}"));
                if (instruction.Callee is not null)
                {
                    ir.AppendLine(CultureInfo.InvariantCulture, $"  {id} = call i32 @vela_{instruction.Callee}({args})");
                    continue;
                }

                ir.AppendLine(CultureInfo.InvariantCulture, $"  {id}.pair = call {{ i32, i1 }} @llvm.{instruction.Opcode}.with.overflow.i32({args})");
                ir.AppendLine(CultureInfo.InvariantCulture, $"  {id} = extractvalue {{ i32, i1 }} {id}.pair, 0");
                ir.AppendLine(CultureInfo.InvariantCulture, $"  {id}.overflow = extractvalue {{ i32, i1 }} {id}.pair, 1");
                ir.AppendLine(CultureInfo.InvariantCulture, $"  br i1 {id}.overflow, label %overflow, label %next{id.Number}");
                ir.AppendLine(CultureInfo.InvariantCulture, $"next{id.Number}:");
            }

            ir.AppendLine(CultureInfo.InvariantCulture, $"  ret i32 {result}");
            if (lowering.Instructions.Any(i => i.Callee is null))
            {
                ir.AppendLine("overflow:\n  call void @llvm.trap()\n  unreachable");
            }

            ir.AppendLine("}");
        }

        if (executable)
        {
            ir.AppendLine("define i32 @main() {\n  %code = call i32 @vela_main()\n  ret i32 %code\n}");
        }

        if (exports.Count == 0)
        {
            throw new NotSupportedException("Declare a public function or main for the portable target.");
        }

        header.AppendLine("#ifdef __cplusplus\n}\n#endif");
        return new(ir.ToString(), header.ToString(), exports);
    }

    private static Function Bind(FunctionDeclarationSyntax syntax)
    {
        var name = syntax.Identifier.Text;
        if (syntax.AsyncKeyword is not null || syntax.FfiKeyword is not null || syntax.GenericParameters.Count != 0
            || syntax.Attributes is { Count: > 0 } || !IsInt(syntax.ReturnType)
            || syntax.Parameters.Any(p => !IsInt(p.Type) || p.IsOptional)
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new NotSupportedException($"'{name}' requires a plain Int signature with an ASCII function name.");
        }

        var statements = syntax.Body.Statements;
        if (statements is not [.., ReturnStatementSyntax { Expression: { } result }])
        {
            throw new NotSupportedException($"'{name}' must end in a return.");
        }

        var locals = new List<Binding>();
        for (var i = 0; i < statements.Count - 1; i++)
        {
            if (statements[i] is not LetStatementSyntax binding || binding.Type is not null && !IsInt(binding.Type))
            {
                throw new NotSupportedException("Only immutable Int locals are allowed before return.");
            }

            locals.Add(new(binding.Identifier.Text, BindExpression(binding.Initializer)));
        }

        return new(name, syntax.Visibility?.Text == "public" || name == "main",
            syntax.Parameters.Select(p => p.Identifier.Text).ToArray(), locals.ToArray(), BindExpression(result));
    }

    private static bool IsInt(TypeSyntax? type) => type is NamedTypeSyntax
        { Identifier.Text: "Int", TypeArguments.Count: 0, QuestionToken: null };

    private static IntExpression BindExpression(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long n } token }
            when n <= int.MaxValue && token.Text[^1] is not ('u' or 'U' or 'l' or 'L') => new Literal((int)n),
        NameExpressionSyntax name => new Local(name.Identifier.Text),
        ParenthesizedExpressionSyntax group => BindExpression(group.Expression),
        BinaryExpressionSyntax binary => new Arithmetic(binary.OperatorToken.Kind switch
        {
            TokenKind.Plus => "sadd",
            TokenKind.Minus => "ssub",
            TokenKind.Star => "smul",
            _ => throw new NotSupportedException("Portable arithmetic supports +, - and *.")
        }, BindExpression(binary.Left), BindExpression(binary.Right)),
        CallExpressionSyntax { Callee: NameExpressionSyntax callee, TypeArguments.Count: 0 } call
            when call.Arguments.All(a => !a.IsNamed) =>
            new Invoke(callee.Identifier.Text, call.Arguments.Select(a => BindExpression(a.Expression)).ToArray()),
        _ => throw new NotSupportedException($"Unsupported portable expression at offset {expression.Span.Start}.")
    };

    private sealed class Lowering(Dictionary<string, int> signatures)
    {
        private int _next;
        private readonly Dictionary<string, Operand> _locals = new(StringComparer.Ordinal);
        public List<Instruction> Instructions { get; } = [];

        public Operand Lower(Function function)
        {
            foreach (var parameter in function.Parameters)
            {
                _locals.Add(parameter, new(_next++, false));
            }

            foreach (var local in function.Locals)
            {
                _locals.Add(local.Name, LowerValue(local.Value));
            }

            return LowerValue(function.Result);
        }

        private Operand LowerValue(IntExpression expression)
        {
            switch (expression)
            {
                case Literal value:
                    return new(value.Value, true);
                case Local variable when _locals.TryGetValue(variable.Name, out var local):
                    return local;
                case Invoke call when signatures.TryGetValue(call.Name, out var count) && call.Arguments.Length == count:
                    return Emit("call", call.Arguments.Select(LowerValue).ToArray(), call.Name);
                case Arithmetic binary:
                    var left = LowerValue(binary.Left);
                    var right = LowerValue(binary.Right);
                    if (left.Constant && right.Constant)
                    {
                        long a = left.Number;
                        long b = right.Number;
                        var result = binary.Op switch { "sadd" => a + b, "ssub" => a - b, _ => a * b };
                        if (result is >= int.MinValue and <= int.MaxValue)
                        {
                            return new((int)result, true);
                        }
                    }

                    return Emit(binary.Op, [left, right]);
                default:
                    throw new NotSupportedException("Portable calls must resolve to a local Int function.");
            }
        }

        private Operand Emit(string op, Operand[] values, string? name = null)
        {
            var result = new Operand(_next++, false);
            Instructions.Add(new(result, op, values, name));
            return result;
        }
    }
}
