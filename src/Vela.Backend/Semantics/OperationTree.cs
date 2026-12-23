using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

// AOT-safe traversal of executable syntax and declarations. ElseIf is also the only statement of ElseClause.Block.
internal static class OperationTree
{
    internal static IEnumerable<SyntaxNode> Walk(SyntaxNode root, bool enterBlocks = true)
    {
        var pending = new Stack<SyntaxNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            yield return node;
            if (!enterBlocks && node is BlockSyntax)
            {
                continue;
            }

            var children = Children(node);
            for (var i = children.Length - 1; i >= 0; i--)
            {
                if (children[i] is { } child)
                {
                    pending.Push(child);
                }
            }
        }
    }

    internal static SyntaxNode?[] Children(SyntaxNode node) => node switch
    {
        AttributeSyntax n => [.. n.Arguments],
        CompilationUnitSyntax n => [.. n.Members],
        DocumentationCommentSyntax => [],
        EnumDeclarationSyntax n => [.. n.Members, .. (n.Attributes ?? [])],
        EnumMemberSyntax n => [.. (n.Attributes ?? []), .. (n.Fields ?? [])],
        LiteralExpressionSyntax => [],
        NameExpressionSyntax => [],
        MemberAccessExpressionSyntax n => [n.Receiver],
        IndexExpressionSyntax n => [n.Receiver, n.Index],
        UnaryExpressionSyntax n => [n.Operand],
        AwaitExpressionSyntax n => [n.Expression],
        BinaryExpressionSyntax n => [n.Left, n.Right],
        AssignmentExpressionSyntax n => [n.Target, n.Value],
        ParenthesizedExpressionSyntax n => [n.Expression],
        TupleExpressionSyntax n => [.. n.Elements],
        CallExpressionSyntax n => [n.Callee, .. n.TypeArguments, .. n.Arguments],
        CallArgumentSyntax n => [n.Expression],
        ListExpressionSyntax n => [.. n.Elements],
        WithExpressionSyntax n => [n.Receiver, .. n.Fields],
        RangeExpressionSyntax n => [n.Start, n.End, n.Step],
        InterpolatedStringExpressionSyntax n => [.. n.Holes],
        MatchExpressionSyntax n => [n.Subject, .. n.Arms],
        MatchArmSyntax n => [n.Pattern, n.Value],
        IfExpressionSyntax n => [n.Condition, n.WhenTrue, n.WhenFalse],
        LambdaExpressionSyntax n => [.. n.Parameters, n.ReturnType, n.Body],
        IncludeDirectiveSyntax => [],
        ObjectDeclarationSyntax n => [.. n.GenericParameters, .. n.ConstructorParameters, .. n.ImplementedInterfaces, .. n.Members, .. (n.Attributes ?? [])],
        ObjectFieldSyntax n => [n.Type, n.Initializer, .. (n.Attributes ?? [])],
        ObjectMethodSyntax n => [n.Function],
        InterfaceMethodSyntax n => [.. n.GenericParameters, .. n.Parameters, n.ReturnType, .. (n.Attributes ?? [])],
        RecordDeclarationSyntax n => [.. n.GenericParameters, .. n.Members, .. (n.Attributes ?? [])],
        RecordFieldSyntax n => [n.Type, .. (n.Attributes ?? [])],
        RecordMethodSyntax n => [n.Function],
        LetStatementSyntax n => [n.Type, n.Initializer],
        ConstStatementSyntax n => [n.Type, n.Initializer],
        VarStatementSyntax n => [n.Type, n.Initializer],
        TupleDestructuringStatementSyntax n => [n.Initializer],
        RecordDestructuringStatementSyntax n => [n.Initializer],
        FunctionDeclarationSyntax n => [.. n.GenericParameters, .. n.Parameters, n.ReturnType, n.Body, .. (n.Attributes ?? [])],
        ReturnStatementSyntax n => [n.Expression],
        AssertStatementSyntax n => [n.Condition, n.Message],
        DeferStatementSyntax n => [n.Invocation],
        TryStatementSyntax n => [n.TryBlock, .. n.Catches, n.FinallyClause],
        CatchClauseSyntax n => [n.ExceptionType, n.Block],
        FinallyClauseSyntax n => [n.Block],
        IfStatementSyntax n => [n.Condition, n.ThenBlock, n.ElseClause],
        ForStatementSyntax n => [n.Collection, n.Body],
        WhileStatementSyntax n => [n.Condition, n.Body],
        BreakStatementSyntax => [],
        ContinueStatementSyntax => [],
        SwitchStatementSyntax n => [n.Expression, .. n.Cases, n.DefaultClause],
        SwitchCaseSyntax n => [n.Value, n.Body],
        SwitchDefaultClauseSyntax n => [n.Body],
        MatchStatementSyntax n => [n.Expression, .. n.Cases, n.DefaultClause],
        MatchCaseSyntax n => [n.Pattern, n.Body],
        VariantMatchPatternSyntax => [],
        ValueMatchPatternSyntax n => [n.Value],
        ElseClauseSyntax n => [n.Block],
        ExpressionStatementSyntax n => [n.Expression],
        BlockSyntax n => [.. n.Statements],
        NamedTypeSyntax n => [.. n.TypeArguments],
        TupleTypeSyntax n => [.. n.Elements],
        FunctionTypeSyntax n => [.. n.ParameterTypes, n.ReturnType],
        GenericParameterSyntax n => [n.Constraint],
        ParameterSyntax n => [n.Type, n.DefaultValue],
        _ => throw new InvalidOperationException($"Missing operation for {node.GetType().Name}.")
    };
}
