using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Unrolls small functions that call themselves. .NET never expands a recursive call, so the compiler writes copies of the
/// function that do the work of the next calls, and only the last copy really calls.
/// </summary>
internal sealed partial class CSharpEmitter
{
    // Stand for the name of the function and the name of the function that its calls run, which differ in each copy. No name
    // has these characters, and a text has them only as escapes, so nothing that the program writes can be one of them.
    private const string SelfNamePlaceholder = "\u0001";
    private const string SelfCallPlaceholder = "\u0002";
    private const int MaximumUnrolledNodes = 90;
    private const int MaximumShortNodes = 40;

    // It starts at the root because a field or a function can have the name System.
    private const string InliningHint = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]";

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

    private void WriteInliningHint(FunctionDeclarationSyntax function, TypeSymbol? owner)
    {
        if (ShortValueNodes(function, owner) is not { } nodes)
        {
            return;
        }

        if (nodes > MaximumShortNodes)
        {
            Decision(function, true, "Profile raised the inlining limit for a frequently called function");
        }

        _writer.WriteLine(InliningHint);
    }

    /// <summary>Whether a function gets the inlining hint.</summary>
    private bool IsShort(FunctionDeclarationSyntax function, TypeSymbol? owner) => ShortValueNodes(function, owner) is not null;

    /// <summary>
    /// Returns the nodes of a function that only returns a short expression, or the one that a match picks, or null for any
    /// other. Its checks make it look large to .NET, which would then call it instead of computing the expression in the loop
    /// that needs it. A call also copies every field of an enum with data, and the loop only needs the ones of one variant.
    /// </summary>
    /// <param name="owner">The type that has the method, or null for a function.</param>
    private int? ShortValueNodes(FunctionDeclarationSyntax function, TypeSymbol? owner)
    {
        if (!_optimize || _options.Profile || _options.Coverage || _options.DebugHooks || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || OnlyValue(function) is not { } result)
        {
            return null;
        }

        var limit = ShortNodes(function);
        var nodes = 0;
        var hasMatch = false;
        foreach (var node in OperationTree.Walk(result))
        {
            nodes += CountsAsNode(node) ? 1 : 0;
            var isMatch = node is MatchExpressionSyntax or MatchStatementSyntax;
            hasMatch |= isMatch;
            if (nodes > limit || (isMatch && !(IsCalledOften(function) && ReceivesSmallValues(function, owner))) || node is LambdaExpressionSyntax
                || (node is CallExpressionSyntax { Callee: NameExpressionSyntax callee } && callee.Identifier.Text == function.Identifier.Text))
            {
                return null;
            }
        }

        return hasMatch && CreatesOrComparesTexts(result) ? null : nodes;
    }

    /// <summary>Returns the most nodes that a short function can have.</summary>
    private int ShortNodes(FunctionDeclarationSyntax function) => IsHot(function) ? 2 * MaximumShortNodes : MaximumShortNodes;

    /// <summary>Whether a profile says that a function is called many times.</summary>
    private bool IsHot(FunctionDeclarationSyntax function) => _options.HotFunctions?.Contains(_modules.FunctionKey(function.Identifier)) == true;

    /// <summary>Whether a node adds to the size of a function. Every way to return a value or a match has the same size.</summary>
    private static bool CountsAsNode(SyntaxNode node) => node is not (BlockSyntax or ReturnStatementSyntax or ExpressionStatementSyntax);

    /// <summary>Returns the expression or the match that is all the work of a function, or null for any other function.</summary>
    private static SyntaxNode? OnlyValue(FunctionDeclarationSyntax function) => OnlyResult(function) ?? (SyntaxNode?)OnlyMatch(function);

    /// <summary>Returns the expression of a function that does nothing but return it, or null for any other function.</summary>
    private static ExpressionSyntax? OnlyResult(FunctionDeclarationSyntax function) => function.Body.Statements switch
    {
        [ReturnStatementSyntax { Expression: { } value }] => value,
        [ExpressionStatementSyntax { Expression: not AssignmentExpressionSyntax and var value }] => value,
        _ => null
    };

    /// <summary>Returns the match of a function that does nothing but return a value in each case, or null for any other function.</summary>
    private static MatchStatementSyntax? OnlyMatch(FunctionDeclarationSyntax function) =>
        function.Body.Statements is [MatchStatementSyntax match]
        && match.Cases.All(static item => OnlyReturns(item.Body))
        && (match.DefaultClause is null || OnlyReturns(match.DefaultClause.Body))
            ? match
            : null;

    private static bool OnlyReturns(BlockSyntax block) => block.Statements is [ReturnStatementSyntax { Expression: not null }];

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
                _writer.WriteLine(InliningHint);
            }

            _writer.AppendGenerated(text
                .Replace(SelfNamePlaceholder, CopyName(name, level), StringComparison.Ordinal)
                .Replace(SelfCallPlaceholder, CopyName(name, level == levels ? 0 : level + 1), StringComparison.Ordinal));
        }
    }

    private static string CopyName(string name, int level) => level == 0 ? name : $"{name}__velaLevel{level}";
}
