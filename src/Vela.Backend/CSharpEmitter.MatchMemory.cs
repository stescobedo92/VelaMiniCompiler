using Vela.Backend.Semantics;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Keeps in memory the values that a match reads and that are too large for registers. .NET would otherwise split a
/// variable into its fields where it expands a match, and write some of them back before each call that takes the whole
/// value. The call reads several fields at once, so it would wait for them, which costs more than what the match saves.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>.NET can keep a struct in registers when it has up to four fields. One is the tag of the enum.</summary>
    private const int MaximumRegisterSlots = 3;

    /// <summary>The variables that a part of the program both gives another variable to and passes to a function.</summary>
    private (TextSpan Part, HashSet<string> Names)? _replacedValues;

    /// <summary>
    /// Whether a match reads a variable of this type from memory. When every field fits in a register, .NET creates the
    /// argument of a call from the registers instead, which is faster than memory.
    /// </summary>
    private bool StaysInMemory(VelaType type) => _optimize && _semantic is null && !_isEmittingAsyncFunction
        && (type.IsOptional || type.Name == "Result" || (EnumOf(type) is { IsAlgebraic: true } symbol && !GetAlgebraicLayout(symbol).FitsInRegisters));

    /// <summary>Returns the code that reads the value of a match. A reference to a variable does not make .NET split it.</summary>
    private string MatchedValue(ExpressionSyntax value, ExpressionResult result, Scope scope)
    {
        if (!IsCSharpName(result.Code))
        {
            return $"({result.Code})";
        }

        return value is NameExpressionSyntax name && scope.TryLookup(name.Identifier.Text, out var variable) && variable.CSharpCode == result.Code && StaysInMemory(result.Type)
            ? $"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {result.Code})"
            : result.Code;
    }

    /// <summary>
    /// Keeps a variable in memory if it later receives the value of another one, such as the best element of a list until
    /// now. .NET would split both of them to copy the fields one by one, even though each match reads a reference.
    /// </summary>
    private void KeepInMemory(VariableSymbol variable, ReadOnlySpan<HirStatement> following)
    {
        if (!variable.Mutable || following.IsEmpty || !StaysInMemory(variable.Type))
        {
            return;
        }

        // The rest of a block holds the blocks inside it, so each statement is only inspected once.
        var part = TextSpan.FromBounds(following[0].Source.Span.Start, following[^1].Source.Span.End);
        if (_replacedValues is not { } known || known.Part.Start > part.Start || known.Part.End < part.End)
        {
            _replacedValues = known = (part, FindReplacedValues(following));
        }

        if (known.Names.Contains(variable.Name))
        {
            _writer.WriteLine($"global::Vela.Runtime.VelaMemory.Keep(ref {variable.CSharpCode});");
        }
    }

    private static HashSet<string> FindReplacedValues(ReadOnlySpan<HirStatement> statements)
    {
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        var passed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in statements)
        {
            foreach (var node in OperationTree.Walk(statement.Source))
            {
                if (node is CallArgumentSyntax { Expression: NameExpressionSyntax argument })
                {
                    _ = passed.Add(argument.Identifier.Text);
                }
                else if (node is AssignmentExpressionSyntax { IsCompound: false, Target: NameExpressionSyntax target } assignment && CanBeVariable(assignment.Value))
                {
                    _ = replaced.Add(target.Identifier.Text);
                }
            }
        }

        replaced.IntersectWith(passed);
        return replaced;
    }

    /// <summary>Whether the value of an expression can be the one of a variable, without any operation on it.</summary>
    private static bool CanBeVariable(ExpressionSyntax value)
    {
        var pending = new Stack<ExpressionSyntax>();
        pending.Push(value);
        while (pending.TryPop(out var expression))
        {
            switch (expression)
            {
                case NameExpressionSyntax:
                    return true;
                case ParenthesizedExpressionSyntax inner:
                    pending.Push(inner.Expression);
                    break;
                case IfExpressionSyntax condition:
                    pending.Push(condition.WhenTrue);
                    pending.Push(condition.WhenFalse);
                    break;
                case MatchExpressionSyntax match:
                    foreach (var arm in match.Arms)
                    {
                        pending.Push(arm.Value);
                    }

                    break;
            }
        }

        return false;
    }

    private bool FitsInRegister(VelaType type) => type is { IsNumeric: true, Name: not "Decimal" } || type.Name is "Bool" or "Text" || EnumOf(type) is { IsAlgebraic: false };
}
