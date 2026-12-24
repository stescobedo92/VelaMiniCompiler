using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Writes the functions of <c>vela.core.simd</c> and the operators of its types.</summary>
internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitSimdCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var list = new VelaType("List", [VelaType.Double]);
        var array = new VelaType("Array", [VelaType.Double]);
        var isArray = arguments is [{ Type.Name: "Array" }, ..];
        var isFour = arguments is [{ Type.Name: "Double4" }, ..];
        if (operation.Text is "min" or "max" or "abs" or "sqrt" or "floor" or "less" or "less_or_equal" or "equal" or "select" || (isFour && operation.Text == "dot"))
        {
            arguments = [.. arguments.Select((argument, index) => index < call.Arguments.Count ? ToFour(argument, call.Arguments[index]) : argument)];
        }

        return operation.Text switch
        {
            "of" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double, VelaType.Double, VelaType.Double, VelaType.Double], static v => $"VelaSimd.Of({v[0]}, {v[1]}, {v[2]}, {v[3]})"),
            "repeat" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double], static v => $"VelaSimd.Repeat({v[0]})"),
            "read" when isArray => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [array, VelaType.Int], v => $"VelaSimd.Read({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "read" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [list, VelaType.Int], v => $"VelaSimd.Read({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "write" when isArray => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [array, VelaType.Int, VelaType.Double4], v => $"VelaSimd.Write({v[0]}, {v[1]}, {v[2]}, {SourceLocationCode(call)})"),
            "write" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [list, VelaType.Int, VelaType.Double4], v => $"VelaSimd.Write({v[0]}, {v[1]}, {v[2]}, {SourceLocationCode(call)})"),
            "get" => EmitCoreFunction(call, operation, arguments, VelaType.Double, [VelaType.Double4, VelaType.Int], v => $"VelaSimd.Get({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "sum" when isFour => EmitCoreFunction(call, operation, arguments, VelaType.Double, [VelaType.Double4], v => $"VelaSimd.Sum({v[0]}, {SourceLocationCode(call)})"),
            "sum" when isArray => EmitCoreFunction(call, operation, arguments, VelaType.Double, [array], v => $"VelaSimd.Sum({v[0]}, {SourceLocationCode(call)})"),
            "sum" => EmitCoreFunction(call, operation, arguments, VelaType.Double, [list], v => $"VelaSimd.Sum({v[0]}, {SourceLocationCode(call)})"),
            "dot" when isFour => EmitCoreFunction(call, operation, arguments, VelaType.Double, [VelaType.Double4, VelaType.Double4], v => $"VelaSimd.Dot({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "dot" when isArray => EmitCoreFunction(call, operation, arguments, VelaType.Double, [array, array], v => $"VelaSimd.Dot({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "dot" => EmitCoreFunction(call, operation, arguments, VelaType.Double, [list, list], v => $"VelaSimd.Dot({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            "min" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.Min({v[0]}, {v[1]})"),
            "max" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.Max({v[0]}, {v[1]})"),
            "abs" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double4], static v => $"VelaSimd.Abs({v[0]})"),
            "sqrt" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double4], static v => $"VelaSimd.Sqrt({v[0]})"),
            "floor" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Double4], static v => $"VelaSimd.Floor({v[0]})"),
            "less" => EmitCoreFunction(call, operation, arguments, VelaType.Mask4, [VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.Less({v[0]}, {v[1]})"),
            "less_or_equal" => EmitCoreFunction(call, operation, arguments, VelaType.Mask4, [VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.LessOrEqual({v[0]}, {v[1]})"),
            "equal" => EmitCoreFunction(call, operation, arguments, VelaType.Mask4, [VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.Equal({v[0]}, {v[1]})"),
            "select" => EmitCoreFunction(call, operation, arguments, VelaType.Double4, [VelaType.Mask4, VelaType.Double4, VelaType.Double4], static v => $"VelaSimd.Select({v[0]}, {v[1]}, {v[2]})"),
            "any" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Mask4], static v => $"VelaSimd.Any({v[0]})"),
            "all" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Mask4], static v => $"VelaSimd.All({v[0]})"),
            "count" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.Mask4], static v => $"VelaSimd.CountTrue({v[0]})"),
            "smallest" when isArray => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Double]), [array], static v => $"VelaSimd.Smallest({v[0]})"),
            "smallest" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Double]), [list], static v => $"VelaSimd.Smallest({v[0]})"),
            "largest" when isArray => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Double]), [array], static v => $"VelaSimd.Largest({v[0]})"),
            "largest" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Double]), [list], static v => $"VelaSimd.Largest({v[0]})"),
            "sum_bytes" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Bytes], static v => $"VelaData.Sum({v[0]})"),
            "dot_bytes" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Bytes, VelaType.Bytes], v => $"VelaData.Dot({v[0]}, {v[1]}, {SourceLocationCode(call)})"),
            _ => ReportUnknownCoreOperation(operation, "vela.core.simd")
        };
    }

    /// <summary>Repeats a number four times, where a function or an operator needs four numbers.</summary>
    private ExpressionResult ToFour(ExpressionResult value, SyntaxNode source)
    {
        if (!value.Type.IsNumeric)
        {
            return value;
        }

        EnsureAssignable(VelaType.Double, value.Type, source.Span);
        return new ExpressionResult(VelaType.Double4, $"VelaSimd.Repeat({CoerceCode(VelaType.Double, value, source)})");
    }

    /// <summary>Writes an operation with four numbers, or returns null for other types.</summary>
    private ExpressionResult? EmitFourNumbers(BinaryExpressionSyntax binary, ExpressionResult left, ExpressionResult right)
    {
        if (!left.Type.IsSameAs(VelaType.Double4) && !right.Type.IsSameAs(VelaType.Double4))
        {
            return null;
        }

        var (first, second) = (ToFour(left, binary.Left), ToFour(right, binary.Right));
        if (!first.Type.IsSameAs(second.Type) || binary.OperatorToken.Kind is not (TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash))
        {
            Report("VEL3002", binary.Span, $"Operator '{binary.OperatorToken.Text}' cannot be applied to {left.Type} and {right.Type}.",
                "Use '+', '-', '*' or '/' with Double4 and numbers, and compare with simd.less, simd.less_or_equal or simd.equal.");
        }

        return new ExpressionResult(VelaType.Double4, $"({first.Code} {binary.OperatorToken.Text} {second.Code})");
    }
}
