using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Resolves the methods that search, order and transform collections, and the ones that give another value.</summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>Returns the type that a method gives to an argument, which a generic function or an empty list needs.</summary>
    private static VelaType? ExpectedArgument(VelaType receiver, string method, int index) => receiver.TypeArguments is not [var first, ..]
        ? null
        : (receiver.Name, method) switch
        {
            ("List", "map" or "sort_by") => CreateFunctionType([first], VelaType.Unknown),
            ("List", "filter" or "any" or "all") => CreateFunctionType([first], VelaType.Bool),
            ("List", "sort_with") => CreateFunctionType([first, first], VelaType.Int),
            ("List", "append_all") or ("HashSet", "union" or "intersect" or "except") => receiver,
            ("Result", _) => first,
            (_, "get_or") when index == 0 => first,
            _ => receiver.TypeArguments[^1]
        };

    private ExpressionResult EmitSequenceMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments, VelaType element)
    {
        const string unordered = "Sort by a value that has an order, with 'sort_by', or compare the elements yourself, with 'sort_with'.";
        switch (member.Text)
        {
            case "sort":
                EnsureOrdered(element, member.Span, unordered);
                return EmitCollectionOperation(call, receiver, member, "Sort", VelaType.Unit, arguments, []);
            case "sort_by":
                var key = ResultOfFunction(call, member, arguments, element);
                EnsureOrdered(key, call.Arguments.Count == 0 ? call.Span : call.Arguments[0].Span, "Return a number, Bool, Text, Date, Instant or an enum without data.");
                return EmitFunctionOperation(call, receiver, member, "SortBy", VelaType.Unit, arguments, CreateFunctionType([element], key), key);
            case "sort_with":
                return EmitFunctionOperation(call, receiver, member, "SortWith", VelaType.Unit, arguments, CreateFunctionType([element, element], VelaType.Int), DeclareKeys(call.Arguments is [var only] ? only.Expression : null, arguments is [var compare] ? compare.Declaration : null, element));
            case "binary_search":
                EnsureOrdered(element, member.Span);
                return EmitCollectionOperation(call, receiver, member, "BinarySearch", new VelaType("Option", [VelaType.Int]), arguments, [element]);
            case "sum":
                if (!element.IsNumeric && !IsNumericGeneric(element) && !element.IsUnknown)
                {
                    Report("VEL3006", member.Span, $"The elements of type '{element}' cannot be added.",
                        IsGenericParameter(element) ? $"Declare the type parameter as '{element}: Numeric'." : "Get a list of numbers first, as in 'orders.map(price_of).sum()'.");
                }

                var sum = EmitLocatedOperation(call, receiver, member, "Sum", element, arguments, []);
                if (receiver.FusedSum is { } fuse && arguments.Length == 0)
                {
                    Decision(call, true, "Fused the Int transformation and sum into one traversal");
                    return sum with { Code = fuse(SourceLocationCode(call)) };
                }

                return sum;
            case "map":
                var result = ResultOfFunction(call, member, arguments, element);
                return EmitFunctionOperation(call, receiver, member, "Map", new VelaType("List", [result]), arguments, CreateFunctionType([element], result), result);
            case "filter":
                return EmitFunctionOperation(call, receiver, member, "Filter", receiver.Type, arguments, CreateFunctionType([element], VelaType.Bool));
            case "any":
                return EmitFunctionOperation(call, receiver, member, "Any", VelaType.Bool, arguments, CreateFunctionType([element], VelaType.Bool));
            case "all":
                return EmitFunctionOperation(call, receiver, member, "All", VelaType.Bool, arguments, CreateFunctionType([element], VelaType.Bool));
            case "slice":
                RejectNamedArguments(call, member);
                return EmitLocatedOperation(call, receiver, member, "Slice", receiver.Type, arguments, [VelaType.Int, VelaType.Int]);
            case "append_all" when arguments is [{ Type.Name: "Array" }]:
                return EmitLocatedOperation(call, receiver, member, "AppendAll", VelaType.Unit, arguments, [new VelaType("Array", [element])]);
            case "append_all":
                return EmitCollectionOperation(call, receiver, member, "AppendAll", VelaType.Unit, arguments, [receiver.Type]);
            case "first":
                return EmitCollectionOperation(call, receiver, member, "First", new VelaType("Option", [element]), arguments, []);
            case "last":
                return EmitCollectionOperation(call, receiver, member, "Last", new VelaType("Option", [element]), arguments, []);
            default:
                return EmitSearchMethod(call, receiver, member, arguments, element);
        }
    }

    /// <summary>Emits the methods that a list and an array have in common.</summary>
    private ExpressionResult EmitSearchMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments, VelaType element) => member.Text switch
    {
        "reverse" => EmitCollectionOperation(call, receiver, member, "Reverse", VelaType.Unit, arguments, []),
        "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [element]),
        "index_of" => EmitCollectionOperation(call, receiver, member, "IndexOf", new VelaType("Option", [VelaType.Int]), arguments, [element]),
        _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
    };

    private ExpressionResult EmitArrayMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        switch (member.Text)
        {
            case "sort":
                EnsureOrdered(element, member.Span);
                return EmitLocatedOperation(call, receiver, member, "Sort", VelaType.Unit, arguments, []);
            case "fill":
                return EmitCollectionOperation(call, receiver, member, "Fill", VelaType.Unit, arguments, [element]);
            case "copy":
                return EmitCollectionOperation(call, receiver, member, "Copy", receiver.Type, arguments, []);
            default:
                return EmitSearchMethod(call, receiver, member, arguments, element);
        }
    }

    /// <summary>Emits the methods that all the maps have in common.</summary>
    private ExpressionResult EmitMapMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        switch (member.Text)
        {
            case "keys":
                return EmitCollectionOperation(call, receiver, member, "Keys", new VelaType("List", [key]), arguments, []);
            case "values":
                return EmitCollectionOperation(call, receiver, member, "Values", new VelaType("List", [value]), arguments, []);
            case "get_or":
                RejectNamedArguments(call, member);
                return EmitCollectionOperation(call, receiver, member, "GetOr", value, arguments, [key, value]);
            default:
                return ReportUnsupportedCollectionMethod(call, receiver, member, arguments);
        }
    }

    /// <summary>Emits <c>value_or</c> on an optional value or a result.</summary>
    private ExpressionResult EmitFallbackMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments) => member.Text == "value_or"
        ? EmitCollectionOperation(call, receiver, member, "GetValueOrDefault", receiver.Type.TypeArguments[0], arguments, [receiver.Type.TypeArguments[0]])
        : ReportUnsupportedCollectionMethod(call, receiver, member, arguments);

    private ExpressionResult EmitTextBuilderMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments) => member.Text switch
    {
        "append" => EmitLocatedOperation(call, receiver, member, "AddText", VelaType.Unit, Views(arguments), [VelaType.Text]),
        "append_int" => EmitLocatedOperation(call, receiver, member, "AddInt", VelaType.Unit, arguments, [VelaType.Int]),
        "append_char" => EmitLocatedOperation(call, receiver, member, "AddChar", VelaType.Unit, arguments, [VelaType.Int]),
        "append_line" => EmitLocatedOperation(call, receiver, member, "AddLine", VelaType.Unit, Views(arguments), [VelaType.Text]),
        "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
        "to_text" when arguments.Length == 0 && IsLastText(member.Span.Start) => new ExpressionResult(VelaType.Text, $"VelaTextBuilders.Finish({receiver.Code})"),
        "to_text" => EmitCollectionOperation(call, receiver, member, "ToString", VelaType.Text, arguments, []),
        _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
    };

    /// <summary>Returns the arguments of an operation that also accepts a part of a text.</summary>
    private static ExpressionResult[] Views(ExpressionResult[] arguments) =>
        [.. arguments.Select(static argument => argument.View is { } view && argument.Type.IsSameAs(VelaType.Text) ? argument with { Code = view } : argument)];

    /// <summary>Returns the type of the values that a function argument gives.</summary>
    private VelaType ResultOfFunction(CallExpressionSyntax call, SyntaxToken member, ExpressionResult[] arguments, VelaType element)
    {
        if (arguments is [{ Type: { Name: "Fn", TypeArguments: [_, var result] } }] && !result.IsSameAs(VelaType.Unit))
        {
            return result;
        }

        if (arguments is [var other] && !HasUnknown(other.Type))
        {
            Report("VEL3002", call.Arguments[0].Span, $"Method '{member.Text}' expects a function that takes {element} and returns a value, but received {other.Type}.", "Pass the name of a function, or write one, as in 'fn(value: Int) -> Int { return value * 2; }'.");
        }

        return VelaType.Unknown;
    }

    /// <summary>Reports named arguments, whose order the method would ignore.</summary>
    private void RejectNamedArguments(CallExpressionSyntax call, SyntaxToken member)
    {
        if (call.Arguments.FirstOrDefault(static argument => argument.IsNamed) is { } named)
        {
            Report("VEL3023", named.Name!.Span, $"Method '{member.Text}' does not expose named arguments.", "Pass the arguments by position.");
        }
    }
}
