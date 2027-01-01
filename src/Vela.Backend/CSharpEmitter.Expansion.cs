using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes the expression of a short function instead of a call to it. .NET expands these calls too, but only the compiler
/// knows the values that the arguments can have, and can test the operations of both functions at once.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Counts the functions that a function expands, so that a chain of them cannot make the program much larger.
    private const int MaximumExpandedNodes = 120;
    private const int MaximumRepeatedCode = 200;

    private readonly Dictionary<FunctionDeclarationSyntax, int> _expandedNodes = new(ReferenceEqualityComparer.Instance);

    /// <summary>Returns the function that a call names. A variable with the same name can hide it.</summary>
    private FunctionDeclarationSyntax? CalledFunction(CallExpressionSyntax call)
    {
        var key = call.Callee switch
        {
            NameExpressionSyntax name => _modules.FunctionKey(name.Identifier),
            MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax alias } member when _modules.ResolveAlias(alias.Identifier) is { } module =>
                _modules.Key(module, member.Member.Text),
            _ => null
        };
        return key is not null && _functions.TryGetValue(key, out var function) ? function.Syntax : null;
    }

    private bool IsExpandable(FunctionDeclarationSyntax function) => ExpandedNodes(function) > 0;

    /// <summary>Returns the size of the expression that replaces a call to a function, or zero to call it.</summary>
    private int ExpandedNodes(FunctionDeclarationSyntax function)
    {
        if (_expandedNodes.TryGetValue(function, out var known))
        {
            return known;
        }

        // A function that reaches itself through others finds this zero, and none of them is expanded.
        _expandedNodes[function] = 0;
        if (_semantic is not null || function.GenericParameters.Count > 0 || !IsShort(function, null) || OnlyResult(function) is not { } result || !IsPlainResult())
        {
            return 0;
        }

        var nodes = 0;
        foreach (var node in OperationTree.Walk(result))
        {
            nodes += node is CallExpressionSyntax call && CalledFunction(call) is { } called ? ExpandedNodes(called) : 1;
        }

        return _expandedNodes[function] = nodes <= MaximumExpandedNodes ? nodes : 0;

        bool IsPlainResult()
        {
            // Only the parameters of the function itself can hide what its expression names.
            var outer = (_code, _parameters, _visibleVariables, _constructorVariables);
            (_code, _parameters, _visibleVariables, _constructorVariables) = ([result], function.Parameters, null, null);
            var isPlain = IsPlainArithmetic(result);
            (_code, _parameters, _visibleVariables, _constructorVariables) = outer;
            return isPlain;
        }
    }

    /// <summary>Whether a call gives every argument of a short function by position, so that nothing changes their order.</summary>
    private bool CanExpand(CallExpressionSyntax call, FunctionDeclarationSyntax function) =>
        call.TypeArguments.Count == 0
        && call.Arguments.Count == function.Parameters.Count
        && call.Arguments.All(static argument => !argument.IsNamed)
        && IsExpandable(function);

    /// <summary>
    /// Returns the expression of a function for some arguments, or null when they have to be computed before it: an argument
    /// that can fail or that reads memory does it before the function starts, and only once.
    /// </summary>
    private ExpressionResult? Expand(FunctionDeclarationSyntax function, ExpressionResult[] arguments, Scope scope)
    {
        var result = OnlyResult(function)!;
        var parameters = scope.Detach();
        foreach (var (index, argument) in arguments.Index())
        {
            var name = function.Parameters[index].Identifier.Text;
            if (PureOf(argument) is not { Checks: 0, Steps.Count: 0, Reads.Count: 0, Kept.Count: 0 } value
                || !(argument.IsConstant || IsCSharpName(value.Code) || value.Code.Length * CountUses(result, name) <= MaximumRepeatedCode))
            {
                return null;
            }

            _ = parameters.TryAdd(name, new VariableSymbol(argument.Type, false, argument.Code)
            {
                Name = name,
                Kind = BindingKind.Argument,
                Value = WithoutConstant(argument)
            });
        }

        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var type = CallResultType(function.ReturnType, null, function.Identifier, [], []);
            var value = type.IsNumeric ? EmitExpression(result, parameters, type) : null;
            var expanded = value is { Type.IsNumeric: true } ? Coerce(type, value, result) : null;
            if (_diagnostics.Items.Count == diagnostics)
            {
                return expanded is null ? null : WithoutConstant(expanded);
            }

            // The function reports its own errors.
            _diagnostics.Truncate(diagnostics);
            return null;
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>
    /// Returns a value that is known, but that the rules for constants do not see. A call is not a constant, and a warning
    /// about a constant that cannot be right belongs to the function, which knows nothing about its arguments.
    /// </summary>
    private static ExpressionResult WithoutConstant(ExpressionResult value) => value with
    {
        IntConstant = null,
        IsConstant = false,
        Pure = PureOf(value),
        Range = HasRange(value.Type) ? RangeOf(value) : null
    };

    private static int CountUses(ExpressionSyntax expression, string name) =>
        OperationTree.Walk(expression).Count(node => node is NameExpressionSyntax read && read.Identifier.Text == name);
}
