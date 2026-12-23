using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Unrolls small functions that call themselves. .NET never expands a recursive call, so the compiler writes copies of the
/// function that do the work of the next calls, and only the last copy really calls.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Stand for the name of the function and the name of the function that its calls run, which differ in each copy.
    private const string SelfNamePlaceholder = "__velaSelfName";
    private const string SelfCallPlaceholder = "__velaSelfCall";
    private const int MaximumUnrolledNodes = 90;

    private FunctionDeclarationSyntax? _unrolled;

    /// <summary>Returns how many levels of calls a function can do by itself, or zero to leave it as it is.</summary>
    private int UnrolledLevels(FunctionDeclarationSyntax function)
    {
        if (!_optimize || _options.Profile || function.AsyncKeyword is not null || function.FfiKeyword is not null || function.GenericParameters.Count > 0)
        {
            return 0;
        }

        var calls = 0;
        var nodes = 0;
        foreach (var node in OperationTree.Walk(function.Body))
        {
            switch (node)
            {
                // Loops hide the cost of the calls, and .NET does not expand functions with handlers or closures.
                case LambdaExpressionSyntax or TryStatementSyntax or DeferStatementSyntax or ForStatementSyntax or WhileStatementSyntax:
                    return 0;
                case CallExpressionSyntax { Callee: NameExpressionSyntax callee } when callee.Identifier.Text == function.Identifier.Text:
                    calls++;
                    break;
            }

            if (++nodes > MaximumUnrolledNodes)
            {
                return 0;
            }
        }

        return calls switch
        {
            0 or > 4 => 0,
            <= 2 => 2,
            _ => 1
        };
    }

    /// <summary>Replaces the function written since <paramref name="start"/> with its copies.</summary>
    private void WriteUnrolled(int start, string name, int levels)
    {
        var text = _writer.Since(start);
        if (!text.Contains(SelfCallPlaceholder, StringComparison.Ordinal))
        {
            levels = 0;
        }

        _writer.Truncate(start);
        for (var level = 0; level <= levels; level++)
        {
            if (level > 0)
            {
                _writer.WriteLine();
                _writer.WriteLine("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            }

            _writer.AppendGenerated(text
                .Replace(SelfNamePlaceholder, CopyName(name, level), StringComparison.Ordinal)
                .Replace(SelfCallPlaceholder, CopyName(name, level == levels ? 0 : level + 1), StringComparison.Ordinal));
        }
    }

    private static string CopyName(string name, int level) => level == 0 ? name : $"{name}__velaLevel{level}";
}
