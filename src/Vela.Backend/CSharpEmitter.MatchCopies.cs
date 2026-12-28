using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Gives a second C# variable to a value that a body matches and also passes on. The matches read the copy. Where .NET
/// expands a match, it keeps the fields that the match reads in registers. With one variable, it writes some of them back
/// before each call that takes the whole value, and the call then waits, because it reads several fields at once.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>What a body does with the names of its variables.</summary>
    private sealed class BodyNames(IReadOnlyList<SyntaxNode> statements)
    {
        public IReadOnlyList<SyntaxNode> Statements => statements;

        /// <summary>Gets or sets the names that the body matches and also uses in another way, once a variable needs them.</summary>
        public HashSet<string>? MatchedAndPassed { get; set; }
    }

    private BodyNames? _bodyNames;

    /// <summary>The names of the functions and methods with a match that .NET expands where they are called.</summary>
    private Lazy<HashSet<string>> _expandedMatches = null!;

    private void DeclareCopies(Scope scope)
    {
        foreach (var variable in scope.Declared)
        {
            DeclareCopy(variable);
        }
    }

    /// <summary>Declares the copy of a variable, when it helps. The variable cannot change, so both always have the same value.</summary>
    private void DeclareCopy(VariableSymbol variable)
    {
        if (!_optimize || _semantic is not null || _isEmittingAsyncFunction || variable.Mutable || _bodyNames is not { } names || !IsReadFromMemory(variable)
            || !(names.MatchedAndPassed ??= FindMatchedAndPassed(names.Statements)).Contains(variable.Name))
        {
            return;
        }

        var copy = "__velaCopy" + _valueIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"var {copy} = {variable.CSharpCode};");
        variable.Copy = (copy, names);
    }

    /// <summary>
    /// Whether a call reads the whole value of a variable from memory. A local with four fields or fewer, one of them the tag,
    /// has all of them in registers if something reads one, and .NET builds the argument from there. A copy would prevent it.
    /// </summary>
    private bool IsReadFromMemory(VariableSymbol variable) => variable.Type.IsOptional || variable.Type.Name == "Result"
        || (EnumOf(variable.Type) is { IsAlgebraic: true } symbol && (variable.Kind == BindingKind.Parameter || GetAlgebraicLayout(symbol).Slots.Count > 3));

    /// <summary>Returns the copy that a match reads instead of <paramref name="value"/>, or null. A lambda reads the variables outside it without one.</summary>
    private ExpressionResult? CopyOf(ExpressionSyntax value, Scope scope) =>
        value is NameExpressionSyntax name && scope.TryLookup(name.Identifier.Text, out var variable) && variable.Copy is var (code, body) && body == _bodyNames
            ? new ExpressionResult(variable.Type, code)
            : null;

    private bool ExpandsMatch(CallExpressionSyntax call) => CalledName(call) is { } name && _expandedMatches.Value.Contains(name);

    /// <summary>Finds the names that some statements give to a match, itself or in a function that .NET expands, and also use as a whole.</summary>
    private HashSet<string> FindMatchedAndPassed(IReadOnlyList<SyntaxNode> statements)
    {
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var passed = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<SyntaxNode>(statements);
        while (pending.TryPop(out var node))
        {
            // The variables that a lambda uses are fields of an object, which are always in memory.
            if (node is LambdaExpressionSyntax)
            {
                continue;
            }

            var isExpanded = node is MatchExpressionSyntax || (node is CallExpressionSyntax call && ExpandsMatch(call));
            foreach (var child in OperationTree.Children(node))
            {
                if ((child is CallArgumentSyntax argument ? argument.Expression : child) is not NameExpressionSyntax name)
                {
                    if (child is not null)
                    {
                        pending.Push(child);
                    }
                }
                else if (isExpanded)
                {
                    _ = matched.Add(name.Identifier.Text);
                }
                else if (node is not (MatchStatementSyntax or MemberAccessExpressionSyntax))
                {
                    // A match that is a statement copies its value, and an access only reads a member.
                    _ = passed.Add(name.Identifier.Text);
                }
            }
        }

        matched.IntersectWith(passed);
        return matched;
    }

    /// <summary>Finds the functions and methods with a match that get the hint. Two methods can share a name, which only changes how fast a program is.</summary>
    private HashSet<string> FindExpandedMatches(CompilationUnitSyntax root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in root.Members)
        {
            IEnumerable<FunctionDeclarationSyntax> functions = member switch
            {
                FunctionDeclarationSyntax function => [function],
                RecordDeclarationSyntax record => record.Members.OfType<RecordMethodSyntax>().Select(static method => method.Function),
                ObjectDeclarationSyntax type => type.Members.OfType<ObjectMethodSyntax>().Select(static method => method.Function),
                _ => []
            };
            foreach (var function in functions)
            {
                if (ShortValue(function) is { HasMatch: true })
                {
                    _ = names.Add(function.Identifier.Text);
                }
            }
        }

        return names;
    }
}
