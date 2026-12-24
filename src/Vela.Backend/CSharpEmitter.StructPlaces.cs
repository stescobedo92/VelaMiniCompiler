using Vela.Core.Diagnostics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Changes to a struct in the place where it is: a variable, a field, or an element of a list or an array. Any other
/// expression gives a copy, and a change to a copy would be lost without a message.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // The element that is about to change, which needs its place instead of its value.
    private IndexExpressionSyntax? _placeTarget;

    private bool IsStruct(VelaType type) => _objects.TryGetValue(type.Name, out var symbol) && symbol.Syntax.Kind == ObjectDeclarationKind.Struct;

    /// <summary>Emits the object of a field or of a method, which can change in its place.</summary>
    private ExpressionResult EmitPlace(ExpressionSyntax target, Scope scope)
    {
        var outer = _placeTarget;
        _placeTarget = ElementOf(target);
        try
        {
            return EmitExpression(target, scope);
        }
        finally
        {
            _placeTarget = outer;
        }
    }

    private static IndexExpressionSyntax? ElementOf(ExpressionSyntax target) => target switch
    {
        IndexExpressionSyntax index => index,
        MemberAccessExpressionSyntax member => ElementOf(member.Receiver),
        ParenthesizedExpressionSyntax group => ElementOf(group.Expression),
        _ => null
    };

    /// <summary>Whether an expression uses the place of an element, and not a copy of the element.</summary>
    private bool UsesPlace(ExpressionSyntax target) =>
        ElementOf(target) is { } index && Intermediate.Instruction(index.Receiver).Type is { } collection && HasStructs(collection);

    // The element of a generic collection can be a struct too.
    private bool HasStructs(VelaType collection) =>
        collection is { Name: "List" or "Array", TypeArguments: [var element] } && (IsStruct(element) || IsGenericParameter(element));

    /// <summary>Reports a change to a struct that only a copy would receive.</summary>
    /// <returns>Whether the change is right.</returns>
    private bool CheckPlace(ExpressionSyntax target, Scope scope)
    {
        if (Intermediate.Instruction(target).Type is not { } type || !IsStruct(type))
        {
            return true;
        }

        switch (target)
        {
            case ParenthesizedExpressionSyntax group:
                return CheckPlace(group.Expression, scope);
            case NameExpressionSyntax name:
                if (!scope.TryLookup(name.Identifier.Text, out var variable) || variable.Kind is not (BindingKind.LoopVariable or BindingKind.PatternVariable))
                {
                    return true;
                }

                Report("VEL3031", target.Span, $"'{name.Identifier.Text}' is a copy of a struct, so this change would be lost.", variable.Kind == BindingKind.LoopVariable
                    ? "Loop over the indexes and change the element itself, for example 'items[index].field = value;'."
                    : "Store the struct in a 'var' binding, update it, and assign it back.");
                return false;
            case IndexExpressionSyntax index when Intermediate.Instruction(index.Receiver).Type is { Name: "List" or "Array" }:
                return true;
            case MemberAccessExpressionSyntax member when Intermediate.Instruction(member.Receiver).Type is { } owner && _objects.TryGetValue(owner.Name, out var symbol):
                if (symbol.Syntax.Members.OfType<ObjectFieldSyntax>().FirstOrDefault(field => field.Identifier.Text == member.Member.Text) is { IsMutable: false })
                {
                    Report("VEL3004", member.Member.Span, $"Cannot change the struct in the immutable field '{member.Member.Text}'.", "Prefix the field declaration with 'var' to make it mutable.");
                    return false;
                }

                return CheckPlace(member.Receiver, scope);
            default:
                Report("VEL3031", target.Span, "This expression gives a copy of a struct, so this change would be lost.", "Store the struct in a 'var' binding, update it, and assign it back.");
                return false;
        }
    }

    /// <summary>Whether a method only exists to change its object: it returns nothing and assigns one of its fields.</summary>
    private static bool OnlyChangesItself(FunctionDeclarationSyntax method) => method.ReturnType is null or NamedTypeSyntax { Identifier.Text: "Void" } && Semantics.OperationTree.Walk(method.Body)
        .Any(static node => node is AssignmentExpressionSyntax { Target: MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier.Text: "self" } } });

    /// <summary>
    /// Computes the parts of a place once, for an assignment that reads it and writes it. The struct stays where it is.
    /// </summary>
    private ExpressionSyntax StabilizePlace(ExpressionSyntax place, Scope scope, Scope statementScope)
    {
        switch (place)
        {
            case not null when IsStableOperand(place):
                return place;
            case ParenthesizedExpressionSyntax group:
                return StabilizePlace(group.Expression, scope, statementScope);
            case MemberAccessExpressionSyntax member:
                return member with { Receiver = StabilizePlace(member.Receiver, scope, statementScope) };
            case IndexExpressionSyntax index:
                var element = index with { Receiver = StabilizeOperand(index.Receiver, scope, statementScope, isFieldReceiver: false) };
                return HasStructs(EmitExpression(element.Receiver, statementScope).Type)
                    ? element with { Index = StabilizeOperand(index.Index, scope, statementScope, isFieldReceiver: false) }
                    : StabilizeOperand(element, statementScope, statementScope, isFieldReceiver: true);
            default:
                return StabilizeOperand(place!, scope, statementScope, isFieldReceiver: true);
        }
    }
}
