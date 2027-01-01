using System.Runtime.InteropServices;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Knows which variables the code of a function sees at any of its places, also before the emitter writes their declarations.
/// A variable with a function hides the function of the program with the same name.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // A function that declares one name many times would look through all those variables in each call.
    private const int MaximumSameNames = 64;

    /// <summary>A variable, and the code that sees it.</summary>
    /// <param name="Declaration">Where its name is.</param>
    /// <param name="Start">Where that code starts, which is after the declaration.</param>
    /// <param name="End">Where that code ends.</param>
    /// <param name="MayBeFunction">Whether its value may be a function.</param>
    /// <param name="Collection">The type of the collection that its declaration creates, without the type of its elements, or null.</param>
    private readonly record struct VisibleVariable(int Declaration, int Start, int End, bool MayBeFunction, VelaType? Collection = null);

    // The code that is being written, and the parameters that all of it sees.
    private IReadOnlyList<SyntaxNode> _code = [];
    private IReadOnlyList<ParameterSyntax> _parameters = [];
    private Dictionary<string, List<VisibleVariable>>? _visibleVariables;

    // The parameters of the constructor of its class, by name. All the methods of the class share them.
    private Dictionary<string, VisibleVariable>? _constructorVariables;
    private (ObjectDeclarationSyntax Class, Dictionary<string, VisibleVariable> Variables)? _inspectedClass;

    // Whether each variable that the emitter has already written has a function.
    private readonly Dictionary<int, bool> _writtenVariables = [];

    /// <summary>Starts to write some code.</summary>
    /// <param name="owner">The type that has the code, or null. The code of a class sees the parameters of its constructor.</param>
    /// <param name="parameters">The parameters that all of the code sees.</param>
    /// <param name="code">The code, in the order of the source.</param>
    private void InspectNames(ObjectDeclarationSyntax? owner, IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<SyntaxNode> code)
    {
        (_parameters, _code, _visibleVariables, _indexedNames) = (parameters, code, null, null);
        _writtenVariables.Clear();
        _fieldTypes.Clear();
        _constructorVariables = owner is { Kind: ObjectDeclarationKind.Class, ConstructorParameters.Count: > 0 } ? VariablesOf(owner) : null;
    }

    private Dictionary<string, VisibleVariable> VariablesOf(ObjectDeclarationSyntax owner)
    {
        if (_inspectedClass is not { } inspected || !ReferenceEquals(inspected.Class, owner))
        {
            var variables = new Dictionary<string, VisibleVariable>(StringComparer.Ordinal);
            foreach (var parameter in owner.ConstructorParameters)
            {
                variables[parameter.Identifier.Text] = new VisibleVariable(parameter.Identifier.Span.Start, int.MinValue, int.MaxValue, IsFunctionType(parameter.Type));
            }

            _inspectedClass = inspected = (owner, variables);
        }

        return inspected.Variables;
    }

    private static bool IsFunctionType(TypeSyntax? type) => type is FunctionTypeSyntax { QuestionToken: null };

    /// <summary>Whether a variable hides the function, the type or the module that a call names. It is true for a call in other code.</summary>
    private bool IsHidden(ExpressionSyntax callee)
    {
        if (_code.Count == 0 || callee.Span.Start < _code[0].Span.Start || callee.Span.End > _code[^1].Span.End)
        {
            return true;
        }

        return callee switch
        {
            NameExpressionSyntax name => VariableAt(name.Identifier) is { MayBeFunction: true } variable
                && _writtenVariables.GetValueOrDefault(variable.Declaration, true),

            // The name of a module of the library always means the module.
            MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax { Identifier: var module } } =>
                !_coreModuleAliases.ContainsKey(module.Text) && VariableAt(module) is not null,
            _ => false
        };
    }

    /// <summary>Returns the variable that a name means at its place, or null.</summary>
    private VisibleVariable? VariableAt(SyntaxToken name)
    {
        _visibleVariables ??= FindVariables();
        if (_visibleVariables.TryGetValue(name.Text, out var variables))
        {
            // An inner block comes after the ones around it.
            for (var index = variables.Count - 1; index >= 0; index--)
            {
                if (variables[index].Start <= name.Span.Start && name.Span.Start < variables[index].End)
                {
                    return variables[index];
                }
            }
        }

        return _constructorVariables is not null && _constructorVariables.TryGetValue(name.Text, out var outer) ? outer : null;
    }

    private Dictionary<string, List<VisibleVariable>> FindVariables()
    {
        // A value that calls a variable needs the ones that were found before it.
        var variables = _visibleVariables = new(StringComparer.Ordinal);
        var (start, end) = (_code[0].Span.Start, _code[^1].Span.End);
        AddParameters(_parameters, start, end);
        AddDeclarations(_code, end);
        foreach (var node in _code.SelectMany(static part => OperationTree.Walk(part)))
        {
            switch (node)
            {
                case BlockSyntax block:
                    AddDeclarations(block.Statements, block.Span.End);
                    break;
                case ForStatementSyntax { Body.Span: var body } loop:
                    AddAll([loop.Identifier, .. loop.DestructuringBindings ?? []], body.Start, body.End);
                    break;
                case MatchCaseSyntax { Pattern: VariantMatchPatternSyntax pattern } matchCase:
                    AddAll(pattern.Bindings, pattern.Span.End, matchCase.Span.End);
                    break;
                case MatchArmSyntax { Pattern: VariantMatchPatternSyntax pattern } arm:
                    AddAll(pattern.Bindings, pattern.Span.End, arm.Span.End);
                    break;
                case CatchClauseSyntax { Block.Span: var handler } clause:
                    Add(clause.Identifier, handler.Start, handler.End, false);
                    break;
                case LambdaExpressionSyntax lambda:
                    AddParameters(lambda.Parameters, lambda.Span.Start, lambda.Span.End);
                    break;
            }
        }

        return variables;

        void AddDeclarations(IReadOnlyList<SyntaxNode> statements, int end)
        {
            foreach (var statement in statements)
            {
                var start = statement.Span.End;
                switch (statement)
                {
                    case LetStatementSyntax let:
                        AddValue(let.Identifier, start, end, let.Type, let.Initializer);
                        break;
                    case VarStatementSyntax variable:
                        AddValue(variable.Identifier, start, end, variable.Type, variable.Initializer);
                        break;
                    case ConstStatementSyntax constant:
                        AddValue(constant.Identifier, start, end, constant.Type, constant.Initializer);
                        break;
                    case TupleDestructuringStatementSyntax tuple:
                        AddAll(tuple.Bindings, start, end);
                        break;
                    case RecordDestructuringStatementSyntax record:
                        AddAll(record.Fields, start, end);
                        break;
                }
            }
        }

        void AddParameters(IReadOnlyList<ParameterSyntax> parameters, int start, int end)
        {
            foreach (var parameter in parameters)
            {
                Add(parameter.Identifier, start, end, IsFunctionType(parameter.Type));
            }
        }

        void AddAll(IReadOnlyList<SyntaxToken> names, int start, int end)
        {
            foreach (var name in names)
            {
                Add(name, start, end, true);
            }
        }

        void AddValue(SyntaxToken name, int start, int end, TypeSyntax? type, ExpressionSyntax value) =>
            Add(name, start, end, MayBeFunction(type, value), NewCollection(Unwrap(value)));

        void Add(SyntaxToken name, int start, int end, bool mayBeFunction, VelaType? collection = null)
        {
            ref var same = ref CollectionsMarshal.GetValueRefOrAddDefault(variables, name.Text, out _);
            same ??= [];
            if (same.Count < MaximumSameNames)
            {
                same.Add(new VisibleVariable(name.Span.Start, start, end, mayBeFunction, collection));
                return;
            }

            // One that all the code sees takes the place of the rest and of the parameter of the constructor, and only loses optimizations.
            var isFunction = mayBeFunction || same.Exists(static variable => variable.MayBeFunction)
                || (_constructorVariables is not null && _constructorVariables.GetValueOrDefault(name.Text).MayBeFunction);
            same[^1] = new VisibleVariable(-1, int.MinValue, int.MaxValue, isFunction);
        }

        bool MayBeFunction(TypeSyntax? type, ExpressionSyntax initializer) => type is not null ? IsFunctionType(type) : Unwrap(initializer) switch
        {
            LiteralExpressionSyntax or BinaryExpressionSyntax or UnaryExpressionSyntax or InterpolatedStringExpressionSyntax or ListExpressionSyntax or TupleExpressionSyntax => false,
            // The type arguments can be the ones of `unbox`, which gives a value of any type.
            CallExpressionSyntax { TypeArguments.Count: 0, Callee: NameExpressionSyntax { Identifier: var name } } call when VariableAt(name) is not { MayBeFunction: true } && CalledFunction(call) is { } function =>
                IsFunctionType(function.ReturnType) || function.GenericParameters.Count > 0,
            _ => true
        };
    }
}
