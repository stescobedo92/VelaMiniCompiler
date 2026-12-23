using System.Runtime.InteropServices;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Core.Formatting;

/// <summary>
/// Collects the source positions of tokens whose formatting depends on grammar rather than on their kind alone:
/// '&lt;' and '&gt;' used as comparison operators (every other '&lt;'/'&gt;' is a generic bracket), '-' used as a
/// unary operator, the contextual <c>step</c> keyword of a range, the contextual <c>with</c> of a copy, and the '(' of name lists that the parser only
/// accepts on one line (<c>let (a, b) = ...</c> and variant patterns such as <c>case Some(x)</c>), which the
/// formatter must never wrap.
/// </summary>
/// <remarks>
/// Only expressions, destructuring statements, and patterns contain these tokens, so the walk never descends into
/// types. The kinds never share a position, so one sorted list serves every lookup. Positions come out in source
/// order for almost every tree; the caller still sorts them because switch and match clauses may be written in
/// any order.
/// </remarks>
internal sealed class OperatorMarkerCollector
{
    private readonly List<int> _positions = [];

    // Shared spine for walking left-nested binary chains without recursion; each walk owns the tail it pushed.
    private readonly List<BinaryExpressionSyntax> _binarySpine = [];

    private OperatorMarkerCollector()
    {
    }

    /// <summary>
    /// Returns the sorted positions of comparison '&lt;'/'&gt;', unary '-', range <c>step</c>, and one-line '(' tokens.
    /// </summary>
    public static List<int> Collect(CompilationUnitSyntax root)
    {
        var collector = new OperatorMarkerCollector();
        foreach (var member in root.Members)
        {
            collector.VisitStatement(member);
        }

        CollectionsMarshal.AsSpan(collector._positions).Sort();
        return collector._positions;
    }

    private void VisitStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case LetStatementSyntax let:
                VisitExpression(let.Initializer);
                break;
            case VarStatementSyntax var:
                VisitExpression(var.Initializer);
                break;
            case ConstStatementSyntax constant:
                VisitExpression(constant.Initializer);
                break;
            case TupleDestructuringStatementSyntax tuple:
                // The parser reads the names of 'let (a, b) = ...' without skipping line breaks.
                _positions.Add(tuple.LeftParenthesis.Span.Start);
                VisitExpression(tuple.Initializer);
                break;
            case RecordDestructuringStatementSyntax record:
                VisitExpression(record.Initializer);
                break;
            case ExpressionStatementSyntax expression:
                VisitExpression(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: { } returned }:
                VisitExpression(returned);
                break;
            case AssertStatementSyntax assert:
                VisitExpression(assert.Condition);
                VisitOptional(assert.Message);
                break;
            case DeferStatementSyntax defer:
                VisitExpression(defer.Invocation);
                break;
            case IfStatementSyntax conditional:
                VisitExpression(conditional.Condition);
                VisitBlock(conditional.ThenBlock);
                if (conditional.ElseClause is not null)
                {
                    // For 'else if' the block wraps the chained statement, so visiting it covers the chain once.
                    VisitBlock(conditional.ElseClause.Block);
                }

                break;
            case ForStatementSyntax loop:
                VisitExpression(loop.Collection);
                VisitBlock(loop.Body);
                break;
            case WhileStatementSyntax loop:
                VisitExpression(loop.Condition);
                VisitBlock(loop.Body);
                break;
            case TryStatementSyntax attempt:
                VisitTry(attempt);
                break;
            case SwitchStatementSyntax switchStatement:
                VisitSwitch(switchStatement);
                break;
            case MatchStatementSyntax match:
                VisitMatch(match);
                break;
            case FunctionDeclarationSyntax function:
                VisitFunction(function);
                break;
            case RecordDeclarationSyntax record:
                VisitRecord(record);
                break;
            case ObjectDeclarationSyntax declaration:
                VisitObject(declaration);
                break;
            case EnumDeclarationSyntax enumeration:
                VisitAttributes(enumeration.Attributes);
                foreach (var member in enumeration.Members)
                {
                    VisitAttributes(member.Attributes);
                }

                break;
        }
    }

    private void VisitBlock(BlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            VisitStatement(statement);
        }
    }

    private void VisitTry(TryStatementSyntax attempt)
    {
        VisitBlock(attempt.TryBlock);
        foreach (var handler in attempt.Catches)
        {
            VisitBlock(handler.Block);
        }

        if (attempt.FinallyClause is not null)
        {
            VisitBlock(attempt.FinallyClause.Block);
        }
    }

    private void VisitSwitch(SwitchStatementSyntax switchStatement)
    {
        VisitExpression(switchStatement.Expression);
        foreach (var switchCase in switchStatement.Cases)
        {
            VisitExpression(switchCase.Value);
            VisitBlock(switchCase.Body);
        }

        if (switchStatement.DefaultClause is not null)
        {
            VisitBlock(switchStatement.DefaultClause.Body);
        }
    }

    private void VisitMatch(MatchStatementSyntax match)
    {
        VisitExpression(match.Expression);
        foreach (var matchCase in match.Cases)
        {
            VisitPattern(matchCase.Pattern);
            VisitBlock(matchCase.Body);
        }

        if (match.DefaultClause is not null)
        {
            VisitBlock(match.DefaultClause.Body);
        }
    }

    private void VisitPattern(MatchPatternSyntax? pattern)
    {
        switch (pattern)
        {
            case ValueMatchPatternSyntax value:
                VisitExpression(value.Value);
                break;
            case VariantMatchPatternSyntax { LeftParenthesis: { } left }:
                // Variant bindings are read without skipping line breaks, like destructuring names.
                _positions.Add(left.Span.Start);
                break;
        }
    }

    private void VisitFunction(FunctionDeclarationSyntax function)
    {
        VisitAttributes(function.Attributes);
        VisitParameters(function.Parameters);
        VisitBlock(function.Body);
    }

    private void VisitRecord(RecordDeclarationSyntax record)
    {
        VisitAttributes(record.Attributes);
        foreach (var member in record.Members)
        {
            switch (member)
            {
                case RecordFieldSyntax field:
                    VisitAttributes(field.Attributes);
                    break;
                case RecordMethodSyntax method:
                    VisitFunction(method.Function);
                    break;
            }
        }
    }

    private void VisitObject(ObjectDeclarationSyntax declaration)
    {
        VisitAttributes(declaration.Attributes);
        VisitParameters(declaration.ConstructorParameters);
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case ObjectFieldSyntax field:
                    VisitAttributes(field.Attributes);
                    VisitOptional(field.Initializer);
                    break;
                case ObjectMethodSyntax method:
                    VisitFunction(method.Function);
                    break;
                case InterfaceMethodSyntax method:
                    VisitAttributes(method.Attributes);
                    VisitParameters(method.Parameters);
                    break;
            }
        }
    }

    private void VisitAttributes(IReadOnlyList<AttributeSyntax>? attributes)
    {
        if (attributes is null)
        {
            return;
        }

        foreach (var attribute in attributes)
        {
            foreach (var argument in attribute.Arguments)
            {
                VisitExpression(argument);
            }
        }
    }

    private void VisitParameters(IReadOnlyList<ParameterSyntax> parameters)
    {
        foreach (var parameter in parameters)
        {
            VisitOptional(parameter.DefaultValue);
        }
    }

    private void VisitOptional(ExpressionSyntax? expression)
    {
        if (expression is not null)
        {
            VisitExpression(expression);
        }
    }

    private void VisitExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case BinaryExpressionSyntax binary:
                VisitBinaryChain(binary);
                break;
            case UnaryExpressionSyntax unary:
                if (unary.OperatorToken.Kind == TokenKind.Minus)
                {
                    _positions.Add(unary.OperatorToken.Span.Start);
                }

                VisitExpression(unary.Operand);
                break;
            case AwaitExpressionSyntax awaited:
                VisitExpression(awaited.Expression);
                break;
            case AssignmentExpressionSyntax assignment:
                // A marked '>>=' is a compound assignment; an unmarked one is two generic closes and '='.
                if (assignment.EqualsToken.Kind == TokenKind.GreaterGreaterEquals)
                {
                    _positions.Add(assignment.EqualsToken.Span.Start);
                }

                VisitExpression(assignment.Target);
                VisitExpression(assignment.Value);
                break;
            case MemberAccessExpressionSyntax member:
                VisitExpression(member.Receiver);
                break;
            case IndexExpressionSyntax index:
                VisitExpression(index.Receiver);
                VisitExpression(index.Index);
                break;
            case CallExpressionSyntax call:
                VisitExpression(call.Callee);
                foreach (var argument in call.Arguments)
                {
                    VisitExpression(argument.Expression);
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                VisitExpression(parenthesized.Expression);
                break;
            case TupleExpressionSyntax tuple:
                VisitExpressions(tuple.Elements);
                break;
            case ListExpressionSyntax list:
                VisitExpressions(list.Elements);
                break;
            case WithExpressionSyntax copy:
                VisitExpression(copy.Receiver);
                _positions.Add(copy.WithKeyword.Span.Start);
                foreach (var field in copy.Fields)
                {
                    VisitExpression(field.Expression);
                }

                break;
            case RangeExpressionSyntax range:
                VisitExpression(range.Start);
                VisitExpression(range.End);
                if (range.StepKeyword is not null)
                {
                    _positions.Add(range.StepKeyword.Span.Start);
                }

                VisitOptional(range.Step);
                break;
            case InterpolatedStringExpressionSyntax interpolated:
                VisitExpressions(interpolated.Holes);
                break;
            case MatchExpressionSyntax match:
                VisitExpression(match.Subject);
                foreach (var arm in match.Arms)
                {
                    VisitPattern(arm.Pattern);
                    VisitExpression(arm.Value);
                }

                break;
            case IfExpressionSyntax conditional:
                VisitExpression(conditional.Condition);
                VisitExpression(conditional.WhenTrue);
                VisitExpression(conditional.WhenFalse);
                break;
            case LambdaExpressionSyntax lambda:
                VisitParameters(lambda.Parameters);
                VisitBlock(lambda.Body);
                break;
        }
    }

    private void VisitExpressions(IReadOnlyList<ExpressionSyntax> expressions)
    {
        foreach (var expression in expressions)
        {
            VisitExpression(expression);
        }
    }

    /// <summary>
    /// Visits a left-nested chain such as <c>a + b + c + ...</c> iteratively: the parser builds long chains in a
    /// loop, so recursing on the left operand could overflow the stack for generated code.
    /// </summary>
    private void VisitBinaryChain(BinaryExpressionSyntax binary)
    {
        var spineStart = _binarySpine.Count;
        ExpressionSyntax current = binary;
        while (current is BinaryExpressionSyntax nested)
        {
            _binarySpine.Add(nested);
            current = nested.Left;
        }

        VisitExpression(current);
        for (var index = _binarySpine.Count - 1; index >= spineStart; index--)
        {
            var link = _binarySpine[index];
            // '>=' is marked too: an unmarked '>=' token is a generic '>' the parser split from a following '='.
            // '>>' is marked as well: an unmarked '>>' token is two generic closing brackets, not a shift.
            if (link.OperatorToken.Kind is TokenKind.Less or TokenKind.Greater or TokenKind.GreaterOrEqual or TokenKind.GreaterGreater)
            {
                _positions.Add(link.OperatorToken.Span.Start);
            }

            VisitExpression(link.Right);
        }

        _binarySpine.RemoveRange(spineStart, _binarySpine.Count - spineStart);
    }
}
