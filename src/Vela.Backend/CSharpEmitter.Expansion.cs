using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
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

    // The variables that the current function has at its start, and the ones that its body declares when something has asked for them.
    private Scope? _functionScope;
    private Dictionary<string, bool>? _bodyVariables;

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
        if (_semantic is not null || function.GenericParameters.Count > 0 || KindOf(function, null) != BodyKind.AlwaysExpanded || OnlyResult(function) is not { } result
            || !IsPlainArithmetic(result, call => CallsParameter(call, function)))
        {
            return 0;
        }

        var nodes = 0;
        foreach (var node in OperationTree.Walk(result))
        {
            nodes += node is CallExpressionSyntax call && CalledFunction(call) is { } called ? ExpandedNodes(called) + DefaultNodes(call, called) : 1;
        }

        return _expandedNodes[function] = nodes <= MaximumExpandedNodes ? nodes : 0;
    }

    /// <summary>Returns the size of the values that a call leaves out, which are written where the call is.</summary>
    private static int DefaultNodes(CallExpressionSyntax call, FunctionDeclarationSyntax function) =>
        function.Parameters.Skip(call.Arguments.Count).Sum(static parameter => parameter.DefaultValue is { } value ? OperationTree.Walk(value).Count() : 0);

    /// <summary>Whether the parameters that a call leaves out have a value that calls nothing, because a function could do anything.</summary>
    private bool HasPlainDefaults(CallExpressionSyntax call, FunctionDeclarationSyntax function) =>
        call.Arguments.Count == function.Parameters.Count
        || (call.Arguments.All(static argument => !argument.IsNamed)
            && function.Parameters.Skip(call.Arguments.Count).All(parameter => parameter.DefaultValue is { } value && IsPlainArithmetic(value, static _ => true)));

    /// <summary>Whether a call in a function is to one of its parameters, or to a method of one.</summary>
    private static bool CallsParameter(CallExpressionSyntax call, FunctionDeclarationSyntax function) =>
        (call.Callee is MemberAccessExpressionSyntax member ? member.Receiver : call.Callee) is NameExpressionSyntax { Identifier.Text: var name }
        && function.Parameters.Any(parameter => parameter.Identifier.Text == name);

    /// <summary>
    /// Whether a call can be to a variable of the current function. One that has a function hides any function with its name,
    /// and any variable hides the module with its name.
    /// </summary>
    private bool CallsVariable(CallExpressionSyntax call) => call.Callee switch
    {
        // Nobody knows the variables of the code around here. A default value belongs to another function than the one that has the call.
        NameExpressionSyntax or MemberAccessExpressionSyntax when _statements is null || _functionScope is null || _isEmittingDefaultValue => true,
        NameExpressionSyntax { Identifier.Text: var name } => (_functionScope.TryLookup(name, out var variable) && variable.Type.Name == "Fn")
            || (BodyVariables.TryGetValue(name, out var canBeFunction) && canBeFunction),
        MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier.Text: var name } } =>
            _functionScope.TryLookup(name, out _) || BodyVariables.ContainsKey(name),
        _ => false
    };

    /// <summary>Gets the names that the current function gives to a value anywhere in its body, and whether that can be a function.</summary>
    private Dictionary<string, bool> BodyVariables
    {
        get
        {
            if (_bodyVariables is null)
            {
                // The value of a variable can be a call to another one, which is already here because the source declares it before.
                _bodyVariables = new(StringComparer.Ordinal);
                foreach (var (name, type, value) in (_statements ?? []).SelectMany(static statement => OperationTree.Walk(statement)).SelectMany(DeclaredNames))
                {
                    _bodyVariables[name.Text] = _bodyVariables.GetValueOrDefault(name.Text)
                        || (type is null ? value is null || CanBeFunction(value) : type is FunctionTypeSyntax);
                }
            }

            return _bodyVariables;
        }
    }

    /// <summary>Returns the names that a node gives to values, with the type or the value that the source has for each one.</summary>
    private static IEnumerable<(SyntaxToken Name, TypeSyntax? Type, ExpressionSyntax? Value)> DeclaredNames(SyntaxNode node) => node switch
    {
        LetStatementSyntax let => [(let.Identifier, let.Type, let.Initializer)],
        VarStatementSyntax variable => [(variable.Identifier, variable.Type, variable.Initializer)],
        ConstStatementSyntax constant => [(constant.Identifier, constant.Type, constant.Initializer)],
        ParameterSyntax parameter => [(parameter.Identifier, parameter.Type, null)],
        CatchClauseSyntax clause => [(clause.Identifier, clause.ExceptionType, null)],
        ForStatementSyntax { DestructuringBindings: null } loop => [(loop.Identifier, null, loop.Collection as RangeExpressionSyntax)],
        ForStatementSyntax { DestructuringBindings: { } names } => names.Select(WithoutValue),
        TupleDestructuringStatementSyntax tuple => tuple.Bindings.Select(WithoutValue),
        RecordDestructuringStatementSyntax record => record.Fields.Select(WithoutValue),
        VariantMatchPatternSyntax pattern => pattern.Bindings.Select(WithoutValue),
        _ => []
    };

    private static (SyntaxToken Name, TypeSyntax? Type, ExpressionSyntax? Value) WithoutValue(SyntaxToken name) => (name, null, null);

    /// <summary>Whether the value that the source gives to a variable of the current function can be a function.</summary>
    private bool CanBeFunction(ExpressionSyntax value) => Unwrap(value) switch
    {
        LiteralExpressionSyntax or InterpolatedStringExpressionSyntax or BinaryExpressionSyntax or UnaryExpressionSyntax or TupleExpressionSyntax
            or ListExpressionSyntax or RangeExpressionSyntax => false,
        // The language has its own function with this name, whatever the program declares.
        CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "unbox" } } => true,
        // A variable can have a function that returns another one, and a generic function can return any type.
        CallExpressionSyntax call => CallsVariable(call) || CalledFunction(call) is not { GenericParameters.Count: 0, ReturnType: not FunctionTypeSyntax },
        _ => true
    };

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
