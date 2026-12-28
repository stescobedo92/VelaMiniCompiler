using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Emits <c>vela.core.app</c>. A view knows the type of the actions that it sends, so <c>View&lt;Action&gt;</c> comes from its
/// children. A view without actions is a plain <c>View</c>, which fits in every screen.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string AppNamespace = "global::Vela.App.";

    private ExpressionResult EmitAppCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        const string views = AppNamespace + "VelaView.";
        const string app = AppNamespace + "VelaApp.";
        return operation.Text switch
        {
            "column" or "row" or "card" => EmitAppContainer(call, operation, arguments),
            "virtual_list" or "memo" or "lazy" => EmitViewFactory(call, operation, arguments),
            "screen" => EmitAppScreen(call, operation, arguments),
            "heading" => EmitCoreFunction(call, operation, arguments, VelaType.View, [VelaType.Text], values => $"{views}Heading({values[0]})"),
            "text" => EmitCoreFunction(call, operation, arguments, VelaType.View, [VelaType.Text], values => $"{views}Text({values[0]})"),
            "button" => EmitAppButton(call, operation, arguments),
            "input" => EmitAppControl(call, operation, arguments, "Input", [VelaType.Text, VelaType.Text], VelaType.Text),
            "check" => EmitAppControl(call, operation, arguments, "Check", [VelaType.Text, VelaType.Bool], VelaType.Bool),
            "select" => EmitAppControl(call, operation, arguments, "Select", [VelaType.Text, new VelaType("List", [VelaType.Text]), VelaType.Int], VelaType.Int),
            "image" => EmitCoreFunction(call, operation, arguments, VelaType.View, [VelaType.Text, VelaType.Text], values => $"{views}Image({values[0]}, {values[1]})"),
            "link" => EmitCoreFunction(call, operation, arguments, VelaType.View, [VelaType.Text, VelaType.Text], values => $"{views}Link({values[0]}, {values[1]})"),
            "divider" => EmitCoreFunction(call, operation, arguments, VelaType.View, [], _ => $"{views}Divider()"),
            "progress" => EmitCoreFunction(call, operation, arguments, VelaType.View, [VelaType.Int], values => $"{views}Progress({values[0]})"),
            "empty" => EmitCoreFunction(call, operation, arguments, VelaType.View, [], _ => $"{views}Empty()"),
            "run" or "test" => EmitAppRun(call, operation, arguments),
            "platform" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => $"{app}Platform()"),
            "is_online" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [], _ => $"{app}IsOnline()"),
            "load" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text], values => $"{app}Load({values[0]})"),
            "save" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text, VelaType.Text], values => $"{app}Save({values[0]}, {values[1]})"),
            "remove" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text], values => $"{app}Remove({values[0]})"),
            "request_async" => EmitAppRequest(call, operation, arguments),
            _ => ReportUnknownCoreOperation(operation, "vela.core.app")
        };
    }

    /// <summary>Gets whether a view, or a list of views, without actions is used where one with actions is expected.</summary>
    private static bool IsViewWithoutActions(VelaType expected, VelaType actual) =>
        expected.Name == actual.Name && (expected.Name == "View" ? actual.TypeArguments.Count == 0
            : expected.Name == "List" && IsViewWithoutActions(expected.TypeArguments[0], actual.TypeArguments[0]));

    /// <summary>Returns the type of two values that share a list or a branch: the view that has actions wins.</summary>
    private static VelaType UnifyViews(VelaType first, VelaType second) => IsViewWithoutActions(second, first) ? second : first;

    private static VelaType ViewOf(VelaType action) => action.IsUnknown ? VelaType.View : new VelaType("View", [action]);

    /// <summary>Returns the type of an argument, by its name or its position, before the arguments are checked.</summary>
    private static VelaType ArgumentType(CallExpressionSyntax call, ExpressionResult[] arguments, string name, int position)
    {
        for (var index = 0; index < arguments.Length; index++)
        {
            if (call.Arguments[index].Name is { } given ? given.Text == name : index == position)
            {
                return arguments[index].Type;
            }
        }

        return VelaType.Unknown;
    }

    private static VelaType ViewsType(VelaType argument) =>
        argument is { Name: "List", TypeArguments: [{ Name: "View" }] } ? argument : new VelaType("List", [VelaType.View]);

    private ExpressionResult EmitViewFactory(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var factory = arguments.Length == 0 ? VelaType.Unknown : arguments[^1].Type;
        var result = factory is { Name: "Fn", TypeArguments: [.., { Name: "View" } view] } ? view : VelaType.View;
        var create = CreateFunctionType([], result);
        const string views = AppNamespace + "VelaView.";
        return operation.Text switch
        {
            "virtual_list" => EmitCoreFunction(call, operation, arguments, result,
                [VelaType.Int, VelaType.Int, VelaType.Int, CreateFunctionType([VelaType.Int], result)],
                values => $"{views}VirtualList({string.Join(", ", values)})"),
            "memo" => EmitCoreFunction(call, operation, arguments, result, [VelaType.Text, VelaType.Int, create],
                values => $"{views}Memo({string.Join(", ", values)}, {SourceLocationCode(call)})"),
            _ => EmitCoreFunction(call, operation, arguments, result, [VelaType.Bool, create],
                values => $"{views}Lazy({string.Join(", ", values)})")
        };
    }

    private ExpressionResult EmitAppContainer(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var children = ViewsType(ArgumentType(call, arguments, "children", 0));
        var member = operation.Text switch { "column" => "Column", "row" => "Row", _ => "Card" };
        return EmitCoreFunction(call, operation, arguments, children.TypeArguments[0], [children], values => $"{AppNamespace}VelaView.{member}({values[0]})");
    }

    private ExpressionResult EmitAppScreen(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var children = ViewsType(ArgumentType(call, arguments, "children", 1));
        var back = ArgumentType(call, arguments, "back", 2);
        CheckAction(back, call, operation);
        var values = BindNamedCoreArguments(call, operation, arguments,
        [
            new("title", VelaType.Text), new("children", children), new("back", back, "")
        ]);
        if (values[2].Length == 0 || back.IsUnknown)
        {
            return new ExpressionResult(children.TypeArguments[0], $"{AppNamespace}VelaView.Screen({values[0]}, {values[1]})");
        }

        var view = UnifyViews(children.TypeArguments[0], ViewOf(back));
        EnsureAssignable(view, ViewOf(back), call.Span);
        return new ExpressionResult(view, $"{AppNamespace}VelaView.Screen<{CSharpType(back)}>({values[0]}, {values[1]}, {values[2]})");
    }

    private ExpressionResult EmitAppButton(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var action = arguments.Length > 1 ? arguments[1].Type : VelaType.Unknown;
        return !CheckAction(action, call, operation)
            ? new ExpressionResult(VelaType.View, "default")
            : EmitCoreFunction(call, operation, arguments, ViewOf(action), [VelaType.Text, action],
                values => action.IsUnknown ? "default" : $"{AppNamespace}VelaView.Button<{CSharpType(action)}>({values[0]}, {values[1]})");
    }

    /// <summary>Emits a control whose last argument turns its new value into an action.</summary>
    private ExpressionResult EmitAppControl(
        CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, string member, VelaType[] values, VelaType changed)
    {
        var change = arguments.Length > values.Length ? arguments[values.Length].Type : VelaType.Unknown;
        var action = change is { Name: "Fn", TypeArguments: [_, var result] } && change.TypeArguments[0].IsSameAs(changed) ? result : VelaType.Unknown;
        if (!change.IsUnknown && (action.IsUnknown || IsNoAction(action)))
        {
            Report("VEL3002", call.Arguments[values.Length].Span,
                $"The last argument of 'app.{operation.Text}' must be fn({changed}) -> Action, but received '{change}'.",
                "Return the action that the update function must handle, for example with the name of an enum variant that carries the value.");
            return new ExpressionResult(VelaType.View, "default");
        }

        return EmitCoreFunction(call, operation, arguments, ViewOf(action), [.. values, change],
            codes => action.IsUnknown ? "default" : $"{AppNamespace}VelaView.{member}<{CSharpType(action)}>({string.Join(", ", codes)})");
    }

    private ExpressionResult EmitAppRequest(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var values = BindNamedCoreArguments(call, operation, arguments,
        [
            new("method", VelaType.Text), new("url", VelaType.Text), new("body", VelaType.Text, "\"\""),
            new("headers", new VelaType("HashMap", [VelaType.Text, VelaType.Text]), "null"), new("timeout_ms", VelaType.Int, "30000")
        ]);
        return new ExpressionResult(new VelaType("Future", [new VelaType("Result", [VelaType.AppResponse, VelaType.Text])]),
            $"{AppNamespace}VelaApp.RequestAsync({string.Join(", ", values)})");
    }

    /// <summary>Emits <c>app.run</c> and <c>app.test</c>. The state and the action come from the update function.</summary>
    private ExpressionResult EmitAppRun(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var state = ArgumentType(call, arguments, "state", 0);
        var update = ArgumentType(call, arguments, "update", 1);
        var view = ArgumentType(call, arguments, "view", 2);
        var isRun = operation.Text == "run";
        var unknown = new ExpressionResult(isRun ? VelaType.Int : VelaType.Unknown, "default");
        if (state.IsUnknown || update.IsUnknown || view.IsUnknown)
        {
            // Without them there are no types to check. A wrong name has its own message.
            BindNamedCoreArguments(call, operation, arguments, [new("state", state), new("update", update), new("view", view), new("start", VelaType.Unknown, "")]);
            return unknown;
        }

        var action = update is { Name: "Fn", TypeArguments.Count: 3 or 4 } ? update.TypeArguments[1] : VelaType.Unknown;
        var context = new VelaType("AppContext", [action]);
        var takesContext = update.TypeArguments.Count == 4;
        if (action.IsUnknown || !update.TypeArguments[0].IsSameAs(state) || !update.TypeArguments[^1].IsSameAs(state) ||
            (takesContext && !update.TypeArguments[2].IsSameAs(context)))
        {
            Report("VEL3002", call.Span, $"The update function of 'app.{operation.Text}' must be fn({state}, Action) -> {state}, but received '{update}'.",
                "It can also take an AppContext<Action> as its last parameter.");
            return unknown;
        }

        if (view is not { Name: "Fn", TypeArguments: [var shown, var screen] } || !shown.IsSameAs(state) ||
            (!screen.IsSameAs(ViewOf(action)) && !IsViewWithoutActions(ViewOf(action), screen)))
        {
            Report("VEL3002", call.Span, $"The view function of 'app.{operation.Text}' must be fn({state}) -> View<{action}>, but received '{view}'.");
            return unknown;
        }

        var types = $"<{CSharpType(state)}, {CSharpType(action)}>";
        var values = BindNamedCoreArguments(call, operation, arguments,
        [
            new("state", state), new("update", update), new("view", view), new("start", action, "")
        ]);
        var handler = takesContext ? values[1] : $"{AppNamespace}VelaApp.Update{types}({values[1]})";
        var start = values[3].Length == 0 ? "default" : $"global::Vela.Runtime.Option.Some<{CSharpType(action)}>({values[3]})";
        return new ExpressionResult(
            isRun ? VelaType.Int : new VelaType("AppTest", [state, action]),
            $"{AppNamespace}VelaApp.{(isRun ? "Run" : "Test")}{types}({values[0]}, {handler}, {values[2]}, {start})");
    }

    private ExpressionResult EmitViewMethod(CallExpressionSyntax call, ExpressionResult view, SyntaxToken member, ExpressionResult[] arguments)
    {
        ExpressionResult Style(string name) => EmitCollectionOperation(call, view, member, name, view.Type, arguments, []);
        switch (member.Text)
        {
            case "key": return EmitCollectionOperation(call, view, member, "Key", view.Type, arguments, [VelaType.Text]);
            case "enabled": return EmitCollectionOperation(call, view, member, "Enabled", view.Type, arguments, [VelaType.Bool]);
            case "primary": return Style("Primary");
            case "danger": return Style("Danger");
            case "muted": return Style("Muted");
            case "grow": return Style("Grow");
            case "password": return Style("Password");
            case "numeric": return Style("Numeric");
            case "email": return Style("Email");
            case "multiline": return Style("Multiline");
            case "on":
                var action = arguments.Length == 1 ? arguments[0].Type : VelaType.Unknown;
                if (!CheckAction(action, call, member))
                {
                    return view;
                }

                var type = UnifyViews(view.Type, ViewOf(action));
                action = action.IsUnknown || type.TypeArguments.Count == 0 ? action : type.TypeArguments[0];
                return EmitCollectionOperation(call, view, member, action.IsUnknown ? "On" : $"On<{CSharpType(action)}>", type, arguments, [action]);
            default: return ReportUnsupportedCollectionMethod(call, view, member, arguments);
        }
    }

    private ExpressionResult EmitAppContextMethod(CallExpressionSyntax call, ExpressionResult context, SyntaxToken member, ExpressionResult[] arguments)
    {
        var action = context.Type.TypeArguments[0];
        if (member.Text == "batch")
        {
            return EmitCollectionOperation(call, context, member, "Batch", VelaType.Unit, arguments, [new VelaType("List", [action])]);
        }

        if (member.Text == "after")
        {
            return EmitCollectionOperation(call, context, member, "After", VelaType.Unit, arguments, [VelaType.Int, action]);
        }

        if (member.Text != "perform")
        {
            return ReportUnsupportedCollectionMethod(call, context, member, arguments);
        }

        var work = arguments.Length > 0 ? arguments[0].Type : VelaType.Unknown;
        if (!work.IsUnknown && !work.IsFuture)
        {
            Report("VEL3002", call.Arguments[0].Span, $"'perform' waits for a Future, but received '{work}'.", "Call an async function here, without 'await'.");
            return new ExpressionResult(VelaType.Unit, "");
        }

        var result = work.IsFuture ? work.TypeArguments[0] : VelaType.Unknown;
        var next = result.IsUnknown ? VelaType.Unknown : CreateFunctionType(result.IsSameAs(VelaType.Unit) ? [] : [result], action);
        return EmitCollectionOperation(call, context, member, "Perform", VelaType.Unit, arguments, [work, next]);
    }

    private ExpressionResult EmitAppTestMethod(CallExpressionSyntax call, ExpressionResult test, SyntaxToken member, ExpressionResult[] arguments)
    {
        ExpressionResult Operation(string name, VelaType result, params VelaType[] parameters) =>
            EmitCollectionOperation(call, test, member, name, result, arguments, parameters);
        return member.Text switch
        {
            "send" => Operation("Send", VelaType.Unit, test.Type.TypeArguments[1]),
            "click" => Operation("Click", VelaType.Unit, VelaType.Text),
            "write" => Operation("Write", VelaType.Unit, VelaType.Text, VelaType.Text),
            "submit" => Operation("Submit", VelaType.Unit, VelaType.Text),
            "check" => Operation("Check", VelaType.Unit, VelaType.Text, VelaType.Bool),
            "choose" => Operation("Choose", VelaType.Unit, VelaType.Text, VelaType.Text),
            "back" => Operation("Back", VelaType.Bool),
            "respond" => Operation("Respond", VelaType.Unit, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Text),
            "settled_async" => Operation("SettleAsync", new VelaType("Future", [VelaType.Unit])),
            "screen" => Operation("Screen", VelaType.Text),
            _ => ReportUnsupportedCollectionMethod(call, test, member, arguments)
        };
    }

    /// <summary>Reports a value that cannot be an action. A function is the usual mistake of somebody who knows event handlers.</summary>
    private bool CheckAction(VelaType action, CallExpressionSyntax call, SyntaxToken operation)
    {
        if (action.IsUnknown || !IsNoAction(action))
        {
            return true;
        }

        Report("VEL3002", call.Span, $"The action of '{operation.Text}' must be a value, but received '{action}'.",
            "Pass a value such as Action.Save. The update function receives it and returns the new state.");
        return false;
    }

    private static bool IsNoAction(VelaType type) => type.Name is "Fn" or "Unit" or "Nil" or "View" or "Future";
}
