using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private static readonly VelaType Coordinates = new("List", [VelaType.Int]);

    private ExpressionResult EmitStorageConstruction(CallExpressionSyntax call, SyntaxToken name, int arity,
        ExpressionResult[] arguments, VelaType[] types)
    {
        RejectNamedArguments(call, name);
        var elements = ValidateCollectionTypeArguments(call, name.Text, types, arity);
        if (name.Text is "FrozenMap" or "FrozenSet")
        {
            EnsureHashable(elements[0], call.Span);
        }

        VelaType[] parameters = name.Text switch
        {
            "FrozenMap" => [new VelaType("HashMap", elements)],
            "FrozenSet" => [new VelaType("HashSet", elements)],
            "Slice" => [new VelaType("Array", elements), VelaType.Int, VelaType.Int],
            "CsrGraph" => [new VelaType("List", [Coordinates])],
            "Tensor" => [Coordinates],
            "Matrix" => [VelaType.Int, VelaType.Int],
            "ColumnarTable" => [VelaType.Int],
            "SmallList" => [],
            _ => throw new InvalidOperationException()
        };

        if (arguments.Length != parameters.Length)
        {
            Report("VEL3006", call.Span, $"Collection '{name.Text}' expects {parameters.Length} argument(s), but received {arguments.Length}.");
        }

        var codes = new List<string>();
        for (var i = 0; i < Math.Min(arguments.Length, parameters.Length); i++)
        {
            codes.Add(ConvertCode(parameters[i], arguments[i], call.Arguments[i].Expression));
        }

        if (name.Text is not ("SmallList" or "FrozenMap" or "FrozenSet"))
        {
            codes.Add(SourceLocationCode(call));
        }

        var type = new VelaType(name.Text, elements);
        return new ExpressionResult(type, $"new {CSharpType(type)}({string.Join(", ", codes)})");
    }

    private ExpressionResult EmitStorageMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        RejectNamedArguments(call, member);
        var type = receiver.Type;
        var element = type.TypeArguments.Count == 0 ? VelaType.Int : type.TypeArguments[0];
        var integer = VelaType.Int;
        return (type.Name, member.Text) switch
        {
            ("SmallList", "append") => Plain("Append", VelaType.Unit, element),
            ("FrozenMap" or "FrozenSet", "contains") => Plain("Contains", VelaType.Bool, element),
            ("FrozenMap", "get_or") => Plain("GetOr", type.TypeArguments[1], element, type.TypeArguments[1]),
            ("Matrix", "multiply") when element.IsSameAs(VelaType.Double) => Located("Multiply", type, type),
            ("Matrix", "get") => Located("Get", element, integer, integer),
            ("Matrix", "set") => Located("Set", VelaType.Unit, integer, integer, element),
            ("Tensor", "get") => Located("Get", element, Coordinates),
            ("Tensor", "set") => Located("Set", VelaType.Unit, Coordinates, element),
            ("CsrGraph", "degree") => Located("Degree", integer, integer),
            ("CsrGraph", "neighbor") => Located("Neighbor", integer, integer, integer),
            ("ColumnarTable", "put") => Located("Put", VelaType.Unit, VelaType.Text, new VelaType("Array", [element])),
            ("ColumnarTable", "column") => Located("Column", new VelaType("Array", [element]), VelaType.Text),
            ("Slice", "set") => Located("Set", VelaType.Unit, integer, element),
            ("Slice" or "SmallList", "get") => Located("Get", element, integer),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };

        ExpressionResult Plain(string name, VelaType result, params VelaType[] parameters) =>
            EmitCollectionOperation(call, receiver, member, name, result, arguments, parameters);

        ExpressionResult Located(string name, VelaType result, params VelaType[] parameters) =>
            EmitLocatedOperation(call, receiver, member, name, result, arguments, parameters);
    }
}
