using Vela.Backend.Semantics;
using Vela.Core.Lexing;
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

    private void WriteInliningHint(FunctionDeclarationSyntax function)
    {
        if (IsShort(function))
        {
            _writer.WriteLine("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        }
    }

    /// <summary>
    /// Whether a function only returns a short expression, or the one that a match picks. Its checks make it look large to
    /// .NET, which would then call it instead of computing the expression in the loop that needs it. A call also copies
    /// every field of an enum with data, and the loop only needs the ones of one variant. A match that creates texts or
    /// lists, or that compares texts, stays a call: that work costs much more than the call, and its code would make every
    /// caller larger, with more stack for each level of a recursion.
    /// </summary>
    private bool IsShort(FunctionDeclarationSyntax function)
    {
        if (!_optimize || _options.Profile || _options.Coverage || _options.DebugHooks || function.AsyncKeyword is not null || function.FfiKeyword is not null
            || (OnlyResult(function) ?? (SyntaxNode?)OnlyMatch(function)) is not { } result)
        {
            return false;
        }

        var limit = _options.HotFunctions?.Contains(_modules.FunctionKey(function.Identifier)) == true ? 2 * MaximumShortNodes : MaximumShortNodes;
        var nodes = 0;
        var hasMatch = false;
        var hasLargePart = false;
        foreach (var node in OperationTree.Walk(result))
        {
            // Both ways to write a match have the same size here.
            nodes += node is BlockSyntax or ReturnStatementSyntax ? 0 : 1;
            hasMatch |= node is MatchExpressionSyntax or MatchStatementSyntax;
            hasLargePart |= IsLargePart(node, function);
            if (nodes > limit || (hasMatch && hasLargePart) || node is LambdaExpressionSyntax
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

    /// <summary>Whether a part of a function with a match creates a text or a list, itself or in a call, or compares texts.</summary>
    private bool IsLargePart(SyntaxNode part, FunctionDeclarationSyntax function) => part switch
    {
        InterpolatedStringExpressionSyntax or ListExpressionSyntax => true,
        CallExpressionSyntax call => IsTextOrList(function.ReturnType) || IsTextOrList(CalledFunction(call)?.ReturnType),
        ValueMatchPatternSyntax pattern => OperationTree.Walk(pattern.Value).Any(IsText),
        _ => false
    };

    private static bool IsTextOrList(TypeSyntax? type) => type is NamedTypeSyntax { Identifier.Text: "Text" or "List" };

    /// <summary>Whether an operand of the constant of a case is a text. The case then compares texts.</summary>
    private bool IsText(SyntaxNode operand) => operand switch
    {
        LiteralExpressionSyntax literal => literal.LiteralToken.Kind == TokenKind.StringLiteral,
        NameExpressionSyntax name => _textConstants.Contains(name.Identifier.Text),
        MemberAccessExpressionSyntax member => _textConstants.Contains(member.Member.Text),
        _ => false
    };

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
                _writer.WriteLine("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            }

            _writer.AppendGenerated(text
                .Replace(SelfNamePlaceholder, CopyName(name, level), StringComparison.Ordinal)
                .Replace(SelfCallPlaceholder, CopyName(name, level == levels ? 0 : level + 1), StringComparison.Ordinal));
        }
    }

    private static string CopyName(string name, int level) => level == 0 ? name : $"{name}__velaLevel{level}";
}
