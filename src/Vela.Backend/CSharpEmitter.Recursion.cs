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
    private const int MaximumShortNodes = 40;

    private FunctionDeclarationSyntax? _unrolled;
    private FunctionDeclarationSyntax? _tailFunction;
    private bool _hasTailJump;

    private void WriteTiming(FunctionDeclarationSyntax function, string name)
    {
        var enter = function.AsyncKeyword is null ? "Enter" : "EnterAsync";
        _writer.WriteLine($"using var __velaTiming = global::Vela.Runtime.VelaProfiler.{enter}({QuoteString(name)});");
    }

    // Only direct positional self calls can be lowered. A handler or a captured variable would need
    // a distinct activation for each invocation. Keep those calls, and instrumented programs, intact.
    private bool AllowsTailJump(FunctionDeclarationSyntax function) =>
        _optimize && !_options.Profile && !_options.Coverage && !_options.DebugHooks && _semantic is null && !_hasHandlers && !_hasClosures
        && function.AsyncKeyword is null && function.FfiKeyword is null && function.GenericParameters.Count == 0
        && function.Parameters.Count > 0 && !Mentions(_body, "defer") && Mentions(_body, function.Identifier.Text)
        && !OperationTree.Walk(function.Body).Any(static node => node is LambdaExpressionSyntax or TryStatementSyntax or DeferStatementSyntax);

    private void WriteTailJump(FunctionDeclarationSyntax function, string arguments, SyntaxNode site)
    {
        var parameters = string.Join(", ", function.Parameters.Select(ParameterName));
        // Evaluate all arguments against the old frame before writing any parameter, including permutations.
        if (parameters != arguments)
        {
            _writer.WriteLine(function.Parameters.Count == 1
                ? $"{parameters} = {arguments};"
                : $"({parameters}) = ({arguments});");
        }
        _writer.WriteLine("goto __velaTail;");
        _hasTailJump = true;
        Decision(site, true, "Replaced a direct tail call with a jump");
    }

    /// <summary>Returns how many levels of calls a function can do by itself, or zero to leave it as it is.</summary>
    private int UnrolledLevels(FunctionDeclarationSyntax function)
    {
        if (!_optimize || _options.Profile || function.AsyncKeyword is not null || function.FfiKeyword is not null || function.GenericParameters.Count > 0
            || SpecializedParameters(function).Length > 0)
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

    /// <summary>Asks .NET to expand the calls to a function that has just been written, if it is short.</summary>
    /// <param name="start">Where its declaration starts.</param>
    private void WriteInliningHint(FunctionDeclarationSyntax function, int start)
    {
        if (IsShort(function) || IsShortBody(function))
        {
            _writer.InsertLine(start, "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        }
    }

    /// <summary>
    /// Whether a function only returns a short expression. Its checks make it look large to .NET, which would then call it
    /// instead of computing the expression in the loop that needs it.
    /// </summary>
    private bool IsShort(FunctionDeclarationSyntax function)
    {
        if (!_optimize || _options.Profile || _options.Coverage || _options.DebugHooks || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || OnlyResult(function) is not { } result)
        {
            return false;
        }

        var limit = _options.HotFunctions?.Contains(_modules.FunctionKey(function.Identifier)) == true ? 2 * MaximumShortNodes : MaximumShortNodes;
        var nodes = 0;
        foreach (var node in OperationTree.Walk(result))
        {
            if (++nodes > limit || node is LambdaExpressionSyntax or MatchExpressionSyntax
                || (node is CallExpressionSyntax { Callee: NameExpressionSyntax callee } && callee.Identifier.Text == function.Identifier.Text))
            {
                return false;
            }
        }

        if (nodes > MaximumShortNodes)
        {
            Decision(function, true, "Profile raised the inlining limit for a frequently called function");
        }

        return true;
    }

    /// <summary>Returns the expression of a function that does nothing but return it, or null for any other function.</summary>
    private static ExpressionSyntax? OnlyResult(FunctionDeclarationSyntax function) => function.Body.Statements switch
    {
        [ReturnStatementSyntax { Expression: { } value }] => value,
        [ExpressionStatementSyntax { Expression: not AssignmentExpressionSyntax and var value }] => value,
        _ => null
    };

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
