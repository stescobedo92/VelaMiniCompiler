using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Reads a part of a text without creating another text. An expression that gives a part has two codes: the one of a
/// view, for what only reads it, and the one that creates the text, for everything else.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string TextModule = "vela.core.text";
    private const string MathModule = "vela.core.math";

    // The positions of the names of the variables that can be views.
    private IReadOnlySet<int> _textViews = new HashSet<int>();

    /// <summary>Gets whether a view can be in the generated code. An asynchronous function keeps its variables outside the stack.</summary>
    private bool UsesViews => _optimize && !_isEmittingAsyncFunction && !_options.DebugHooks;

    /// <summary>Finds the variables of a function that can be views, and those whose collection or text builder nothing else has.</summary>
    /// <param name="parameters">The parameters of the function.</param>
    /// <param name="statements">The statements of the function.</param>
    /// <param name="isAsync">Whether the function is asynchronous.</param>
    /// <param name="result">The type that the function returns.</param>
    /// <param name="name">The name of the function, or null for the statements outside any function.</param>
    private void FindTextViews(IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<StatementSyntax> statements, bool isAsync, VelaType result, string? name)
    {
        InspectStatements(statements);
        InspectNames(_currentObject?.Syntax, parameters, statements);
        _owned = _optimize && !isAsync && !_options.DebugHooks ? OwnedCollections.Of(statements, TextOperation) : OwnedCollections.None;
        _builderEnds = BuilderEnds.Of(statements, !result.IsSameAs(VelaType.Unit), _owned.Builders, result.IsSameAs(VelaType.Text) ? null : name);
        _textViews = _optimize && !isAsync && !_options.DebugHooks && _coreModuleAliases.ContainsValue(TextModule)
            ? TextViews.Of(parameters, statements, TextOperation)
            : new HashSet<int>();
    }

    /// <summary>Returns the name of the operation of the text module that a call uses, or null.</summary>
    private string? TextOperation(CallExpressionSyntax call) =>
        call.Callee is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier: var alias } } member
        && _modules.ResolveAlias(alias) is null
        && _coreModuleAliases.TryGetValue(alias.Text, out var module) && module == TextModule
        && call.Arguments.All(static argument => !argument.IsNamed) ? member.Member.Text : null;

    /// <summary>Adds the code of a view to an operation that gives or reads a part of a text.</summary>
    private ExpressionResult WithView(CallExpressionSyntax call, string operation, ExpressionResult[] arguments, ExpressionResult result)
    {
        var hasView = arguments.Any(static argument => argument.View is not null);
        if (!UsesViews || arguments is not [{ Type: var first }, ..] || !first.IsSameAs(VelaType.Text) || !TextViews.Reads(operation, 0)
            || !(hasView || TextViews.GivesPart(operation) || TextViews.GivesParts(operation))
            || call.Arguments.Any(static argument => argument.IsNamed))
        {
            return result;
        }

        var values = new string[arguments.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            if (!arguments[index].Type.IsSameAs(VelaType.Text) && !arguments[index].Type.IsSameAs(VelaType.Int))
            {
                // The wrong type has been reported.
                return result;
            }

            values[index] = TextViews.Reads(operation, index) ? arguments[index].View ?? arguments[index].Code : arguments[index].Code;
        }

        var list = string.Join(", ", values);
        var location = SourceLocationCode(call);
        switch (operation)
        {
            case "split":
                var parts = $"VelaTextParts.Split({list}, {location})";
                return result with { View = parts, EachPart = $"VelaTextSequence.Split({list}, {location})", Code = hasView ? parts + ".ToList()" : result.Code };
            case "lines":
                var lines = $"VelaTextParts.SplitLines({list})";
                return result with { View = lines, EachPart = $"VelaTextSequence.Lines({list})", Code = hasView ? lines + ".ToList()" : result.Code };
            default:
                var name = string.Concat(operation.Split('_').Select(static word => char.ToUpperInvariant(word[0]) + word[1..]));
                var code = $"VelaTextView.{name}({list}{(operation is "slice" or "code_at" ? ", " + location : string.Empty)})";
                return TextViews.GivesPart(operation)
                    ? result with { View = code, Code = hasView ? code + ".ToString()" : result.Code }
                    : result with { Code = code };
        }
    }

    /// <summary>Returns an element of a list that has only the positions of its parts.</summary>
    private ExpressionResult PartRead(string parts, ExpressionResult index, SyntaxNode source)
    {
        var view = $"{parts}.Get({index.Code}, {SourceLocationCode(source)})";
        return new ExpressionResult(VelaType.Text, view + ".ToString()") { View = view };
    }

    /// <summary>Compares two texts when one of them is a view, or returns null.</summary>
    private static string? ViewComparison(ExpressionResult left, ExpressionResult right) =>
        (left.View ?? right.View) is not null && left.Type.IsSameAs(VelaType.Text) && right.Type.IsSameAs(VelaType.Text)
            ? $"VelaTextView.Equal({left.View ?? left.Code}, {right.View ?? right.Code})"
            : null;

    /// <summary>Declares a variable as a view, if it can be one.</summary>
    /// <returns>Whether the variable is declared.</returns>
    private bool TryDeclareView(int position, VariableSymbol symbol, ExpressionResult value)
    {
        if (!UsesViews || !_textViews.Contains(position))
        {
            return false;
        }

        var name = symbol.CSharpCode;
        if (symbol.Type.IsSameAs(VelaType.Text))
        {
            FlushGroup();
            _writer.WriteLine($"ReadOnlySpan<char> {name} = {value.View ?? value.Code};");
            MakeView(symbol);
            return true;
        }

        if (value.View is not { } parts || !symbol.Type.IsSameAs(value.Type))
        {
            return false;
        }

        FlushGroup();
        _writer.WriteLine($"VelaTextParts {name} = {parts};");
        symbol.View = name;
        symbol.CSharpCode = name + ".ToList()";
        return true;
    }

    /// <summary>Makes a variable give its view, or a text where a view is not enough.</summary>
    private static void MakeView(VariableSymbol symbol)
    {
        symbol.View = symbol.CSharpCode;
        symbol.CSharpCode += ".ToString()";
    }

    /// <summary>Starts a loop over the parts of a text, which finds each one when it needs it.</summary>
    /// <returns>Whether the loop has parts of a text.</returns>
    private bool TryStartPartLoop(ExpressionResult collection, int position, VariableSymbol symbol)
    {
        if (!UsesViews || (collection.EachPart ?? collection.View) is not { } parts)
        {
            return false;
        }

        var name = symbol.CSharpCode;
        var isView = _textViews.Contains(position);
        var part = isView ? name : "__velaPart" + _destructuringIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"foreach (ReadOnlySpan<char> {part} in {parts})");
        _writer.WriteLine("{");
        _writer.Indent();
        if (isView)
        {
            MakeView(symbol);
        }
        else
        {
            _writer.WriteLine($"string {name} = {part}.ToString();");
        }

        return true;
    }
}
