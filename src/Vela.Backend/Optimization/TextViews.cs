using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Optimization;

/// <summary>
/// Finds the variables that can be a view of a part of a text: the program reads the part and seldom needs it as a text
/// of its own. A variable with the list of <c>split</c> or <c>lines</c> is one too when only its elements are used.
/// </summary>
/// <remarks>
/// Generated code creates the text wherever a view is not enough, so an unknown use is right but slow. A variable is
/// accepted only when that happens at most as often as before. A function value and <c>defer</c> run later, when the
/// variables of the stack no longer exist, so a view cannot be in them.
/// </remarks>
internal sealed class TextViews
{
    private readonly Func<CallExpressionSyntax, string?> _operation;
    private readonly HashSet<int> _accepted = [];
    private readonly HashSet<int> _rejected = [];
    private readonly List<Dictionary<string, Variable?>> _scopes = [];
    private readonly List<Variable> _variables = [];
    private bool _isUnderstood = true;
    private int _loops;
    private int _functions;

    private TextViews(Func<CallExpressionSyntax, string?> operation) => _operation = operation;

    private enum VariableKind
    {
        Text,
        Parts,
        Builder
    }

    /// <summary>Returns the positions of the names of the variables that can be views.</summary>
    /// <param name="parameters">The parameters of the function.</param>
    /// <param name="statements">The statements of the function, which is not asynchronous.</param>
    /// <param name="operation">Gives the name of the operation of the text module that an expression calls, or null.</param>
    internal static IReadOnlySet<int> Of(IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<StatementSyntax> statements, Func<CallExpressionSyntax, string?> operation)
    {
        var views = new TextViews(operation);
        int rejected;
        do
        {
            // A variable that is not a view needs a text from the views that it reads, so they are counted again.
            rejected = views._rejected.Count;
            views.Walk(parameters, statements);
        }
        while (views._isUnderstood && views._rejected.Count > rejected);

        return views._isUnderstood ? views._accepted : new HashSet<int>();
    }

    /// <summary>Whether an operation gives a part of its first argument.</summary>
    internal static bool GivesPart(string operation) => operation is "slice" or "trim" or "trim_start" or "trim_end";

    /// <summary>Whether an operation gives a list with the parts of its first argument.</summary>
    internal static bool GivesParts(string operation) => operation is "split" or "lines";

    /// <summary>Whether an argument of an operation can be a view.</summary>
    internal static bool Reads(string operation, int argument) => argument == 0
        ? GivesPart(operation) || GivesParts(operation) || IsSearch(operation)
            || operation is "length" or "code_at" or "try_parse_int" or "try_parse_long" or "try_parse_double" or "try_parse_bool" or "try_parse_decimal"
        : argument == 1 && IsSearch(operation);

    private static bool IsSearch(string operation) => operation is "contains" or "starts_with" or "ends_with" or "index_of" or "last_index_of";

    private void Walk(IReadOnlyList<ParameterSyntax> parameters, IReadOnlyList<StatementSyntax> statements)
    {
        _accepted.Clear();
        _variables.Clear();
        _scopes.Clear();
        _scopes.Add([]);
        _loops = 0;
        _functions = 0;
        Declare(parameters);
        Visit(statements);
        foreach (var variable in _variables)
        {
            if (variable.Kind == VariableKind.Builder)
            {
                continue;
            }

            if (!variable.IsRejected && variable is { IsPart: true, Created: <= 1 })
            {
                _accepted.Add(variable.Position);
            }
            else
            {
                _rejected.Add(variable.Position);
            }
        }
    }

    private void Declare(IReadOnlyList<ParameterSyntax> parameters)
    {
        foreach (var parameter in parameters)
        {
            Declare(parameter.Identifier, parameter.Type is NamedTypeSyntax { Identifier.Text: "TextBuilder", QuestionToken: null } ? VariableKind.Builder : null);
        }
    }

    private Variable? Declare(SyntaxToken name, VariableKind? kind)
    {
        if (kind is null || (kind != VariableKind.Builder && _rejected.Contains(name.Span.Start)))
        {
            _scopes[^1][name.Text] = null;
            return null;
        }

        var variable = new Variable(kind.Value, name.Span.Start, _loops, _functions);
        _variables.Add(variable);
        _scopes[^1][name.Text] = variable;
        return variable;
    }

    private void Declare(IEnumerable<SyntaxToken> names)
    {
        foreach (var name in names)
        {
            Declare(name, null);
        }
    }

    private Variable? Find(ExpressionSyntax expression)
    {
        if (expression is NameExpressionSyntax name)
        {
            for (var index = _scopes.Count - 1; index >= 0; index--)
            {
                if (_scopes[index].TryGetValue(name.Identifier.Text, out var variable))
                {
                    return variable;
                }
            }
        }

        return null;
    }

    private void Visit(BlockSyntax block) => Visit(block.Statements);

    private void Visit(IReadOnlyList<StatementSyntax> statements)
    {
        _scopes.Add([]);
        foreach (var statement in statements)
        {
            Visit(statement);
        }

        _scopes.RemoveAt(_scopes.Count - 1);
    }

    private void Visit(StatementSyntax statement)
    {
        switch (statement)
        {
            case LetStatementSyntax let:
                VisitBinding(let.Identifier, let.Initializer, isMutable: false);
                break;
            case VarStatementSyntax variable:
                VisitBinding(variable.Identifier, variable.Initializer, isMutable: true);
                break;
            case ConstStatementSyntax constant:
                Visit(constant.Initializer);
                Declare(constant.Identifier, null);
                break;
            case TupleDestructuringStatementSyntax tuple:
                Visit(tuple.Initializer);
                Declare(tuple.Bindings);
                break;
            case RecordDestructuringStatementSyntax record:
                Visit(record.Initializer);
                Declare(record.Fields);
                break;
            case ReturnStatementSyntax { Expression: var result }:
                Visit(result);
                break;
            case AssertStatementSyntax assertion:
                Visit(assertion.Condition);
                Visit(assertion.Message);
                break;
            case DeferStatementSyntax defer:
                _functions++;
                Visit(defer.Invocation);
                _functions--;
                break;
            case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }:
                VisitAssignment(assignment);
                break;
            case ExpressionStatementSyntax { Expression: var expression }:
                Visit(expression);
                break;
            case IfStatementSyntax conditional:
                Visit(conditional.Condition);
                Visit(conditional.ThenBlock);
                if (conditional.ElseClause is { } otherwise)
                {
                    Visit(otherwise.Block);
                }

                break;
            case WhileStatementSyntax loop:
                _loops++;
                Visit(loop.Condition);
                Visit(loop.Body);
                _loops--;
                break;
            case ForStatementSyntax loop:
                VisitLoop(loop);
                break;
            case TryStatementSyntax protectedStatement:
                VisitTry(protectedStatement);
                break;
            case SwitchStatementSyntax choice:
                Visit(choice.Expression);
                foreach (var option in choice.Cases)
                {
                    Visit(option.Value);
                    Visit(option.Body);
                }

                VisitDefault(choice.DefaultClause);
                break;
            case MatchStatementSyntax match:
                Visit(match.Expression);
                foreach (var option in match.Cases)
                {
                    _scopes.Add([]);
                    VisitPattern(option.Pattern);
                    Visit(option.Body);
                    _scopes.RemoveAt(_scopes.Count - 1);
                }

                VisitDefault(match.DefaultClause);
                break;
            case BreakStatementSyntax or ContinueStatementSyntax:
                break;
            default:
                _isUnderstood = false;
                break;
        }
    }

    private void VisitDefault(SwitchDefaultClauseSyntax? clause)
    {
        if (clause is not null)
        {
            Visit(clause.Body);
        }
    }

    private void VisitTry(TryStatementSyntax statement)
    {
        Visit(statement.TryBlock);
        foreach (var handler in statement.Catches)
        {
            _scopes.Add([]);
            Declare(handler.Identifier, null);
            Visit(handler.Block);
            _scopes.RemoveAt(_scopes.Count - 1);
        }

        if (statement.FinallyClause is { } last)
        {
            Visit(last.Block);
        }
    }

    private void VisitPattern(MatchPatternSyntax? pattern)
    {
        switch (pattern)
        {
            case ValueMatchPatternSyntax value:
                Visit(value.Value);
                break;
            case VariantMatchPatternSyntax variant:
                Declare(variant.Bindings);
                break;
            case null:
                break;
            default:
                _isUnderstood = false;
                break;
        }
    }

    private void VisitBinding(SyntaxToken name, ExpressionSyntax initializer, bool isMutable)
    {
        var value = Inner(initializer);
        var operation = OperationOf(value);
        VariableKind? kind = operation == "builder" ? VariableKind.Builder
            : operation is not null && GivesParts(operation) ? (isMutable ? null : VariableKind.Parts)
            : IsPart(value) || isMutable ? VariableKind.Text
            : null;
        if (kind == VariableKind.Text && !_rejected.Contains(name.Span.Start))
        {
            Visit(initializer, isRead: true);
        }
        else
        {
            Visit(initializer);
        }

        // A variable that can change is a view only if a part is stored in it somewhere.
        if (Declare(name, kind) is { } variable)
        {
            variable.IsPart = kind != VariableKind.Text || IsPart(value);
        }
    }

    private void VisitAssignment(AssignmentExpressionSyntax assignment)
    {
        switch (assignment.Target)
        {
            case NameExpressionSyntax when Find(assignment.Target) is { } variable:
                variable.IsRejected |= assignment.IsCompound || variable.Kind == VariableKind.Parts || variable.Function != _functions;
                variable.IsPart |= IsPart(Inner(assignment.Value));
                Visit(assignment.Value, isRead: variable.Kind == VariableKind.Text);
                return;
            case NameExpressionSyntax:
                break;
            case IndexExpressionSyntax index:
                Visit(index.Receiver);
                Visit(index.Index);
                break;
            default:
                Visit(assignment.Target);
                break;
        }

        Visit(assignment.Value);
    }

    private void VisitLoop(ForStatementSyntax loop)
    {
        var source = Inner(loop.Collection);
        var parts = Find(source) is { Kind: VariableKind.Parts } list ? list : null;
        var isView = !loop.IsDestructuring && (parts is not null || (OperationOf(source) is { } operation && GivesParts(operation)));
        if (parts is null)
        {
            Visit(loop.Collection);
        }
        else
        {
            parts.Use(_functions);
        }

        _loops++;
        _scopes.Add([]);
        if (loop.DestructuringBindings is { } bindings)
        {
            Declare(bindings);
        }
        else if (Declare(loop.Identifier, isView ? VariableKind.Text : null) is { } variable)
        {
            variable.IsPart = true;
        }
        else if (isView)
        {
            // The loop creates the text of each part.
            parts?.Create(_loops - 1, string.Empty);
        }

        Visit(loop.Body);
        _scopes.RemoveAt(_scopes.Count - 1);
        _loops--;
    }

    private void Visit(ExpressionSyntax? expression, bool isRead = false)
    {
        switch (expression)
        {
            case null or LiteralExpressionSyntax:
                break;
            case NameExpressionSyntax:
                VisitName(expression, isRead);
                break;
            case ParenthesizedExpressionSyntax group:
                Visit(group.Expression, isRead);
                break;
            case IndexExpressionSyntax index:
                VisitIndex(index, isRead);
                break;
            case MemberAccessExpressionSyntax member when Find(member.Receiver) is { Kind: VariableKind.Parts } parts && member.Member.Text is "count" or "is_empty":
                parts.Use(_functions);
                break;
            case MemberAccessExpressionSyntax member:
                Visit(member.Receiver);
                break;
            case CallExpressionSyntax call:
                VisitCall(call);
                break;
            case BinaryExpressionSyntax binary:
                var isComparison = binary.OperatorToken.Kind is TokenKind.EqualsEquals or TokenKind.BangEquals;
                Visit(binary.Left, isComparison);
                Visit(binary.Right, isComparison);
                break;
            case UnaryExpressionSyntax unary:
                Visit(unary.Operand);
                break;
            case AssignmentExpressionSyntax assignment:
                // An assignment inside another expression has a value, which needs a text.
                if (Find(assignment.Target) is { } assigned)
                {
                    assigned.IsRejected = true;
                }

                VisitAssignment(assignment);
                break;
            case TupleExpressionSyntax tuple:
                Visit(tuple.Elements);
                break;
            case ListExpressionSyntax list:
                Visit(list.Elements);
                break;
            case InterpolatedStringExpressionSyntax text:
                Visit(text.Holes);
                break;
            case WithExpressionSyntax copy:
                Visit(copy.Receiver);
                Visit(copy.Fields.Select(static field => field.Expression));
                break;
            case RangeExpressionSyntax range:
                Visit(range.Start);
                Visit(range.End);
                Visit(range.Step);
                break;
            case IfExpressionSyntax conditional:
                Visit(conditional.Condition);
                Visit(conditional.WhenTrue);
                Visit(conditional.WhenFalse);
                break;
            case MatchExpressionSyntax match:
                Visit(match.Subject);
                foreach (var arm in match.Arms)
                {
                    _scopes.Add([]);
                    VisitPattern(arm.Pattern);
                    Visit(arm.Value);
                    _scopes.RemoveAt(_scopes.Count - 1);
                }

                break;
            case LambdaExpressionSyntax lambda:
                VisitLambda(lambda);
                break;
            default:
                _isUnderstood = false;
                break;
        }
    }

    private void Visit(IEnumerable<ExpressionSyntax> expressions)
    {
        foreach (var expression in expressions)
        {
            Visit(expression);
        }
    }

    private void VisitName(ExpressionSyntax name, bool isRead)
    {
        if (Find(name) is not { } variable)
        {
            return;
        }

        variable.Use(_functions);
        if (variable.Kind == VariableKind.Parts)
        {
            // Something needs the list itself.
            variable.IsRejected = true;
        }
        else if (!isRead)
        {
            variable.Create(_loops, string.Empty);
        }
    }

    private void VisitIndex(IndexExpressionSyntax index, bool isRead)
    {
        Visit(index.Index);
        if (Find(index.Receiver) is not { Kind: VariableKind.Parts } parts)
        {
            // An element of split(...)[i] is a view without a variable.
            Visit(index.Receiver);
            return;
        }

        parts.Use(_functions);
        if (!isRead)
        {
            // Two elements with fixed indexes are different texts. Any other index can be the same one again.
            var place = index.Index is LiteralExpressionSyntax literal ? literal.LiteralToken.Text : null;
            parts.IsRejected |= place is null;
            parts.Create(_loops, place ?? string.Empty);
        }
    }

    private void VisitCall(CallExpressionSyntax call)
    {
        var operation = OperationOf(call);
        var isAppend = call is { Callee: MemberAccessExpressionSyntax { Member.Text: "append" or "append_line" } member, Arguments.Count: 1 }
            && Find(member.Receiver) is { Kind: VariableKind.Builder };
        if (operation is null)
        {
            Visit(call.Callee);
        }

        for (var index = 0; index < call.Arguments.Count; index++)
        {
            Visit(call.Arguments[index].Expression, isAppend || (operation is not null && Reads(operation, index)));
        }
    }

    private void VisitLambda(LambdaExpressionSyntax lambda)
    {
        // Its body has loops of its own, and runs any number of times.
        var loops = _loops;
        _loops++;
        _functions++;
        _scopes.Add([]);
        Declare(lambda.Parameters);
        Visit(lambda.Body);
        _scopes.RemoveAt(_scopes.Count - 1);
        _functions--;
        _loops = loops;
    }

    private string? OperationOf(ExpressionSyntax expression) => expression is CallExpressionSyntax call ? _operation(call) : null;

    /// <summary>Whether an expression gives a part of a text that would otherwise be created.</summary>
    private bool IsPart(ExpressionSyntax expression) => expression switch
    {
        CallExpressionSyntax => OperationOf(expression) is { } operation && GivesPart(operation),
        IndexExpressionSyntax index => Find(index.Receiver) is { Kind: VariableKind.Parts } || (OperationOf(Inner(index.Receiver)) is { } operation && GivesParts(operation)),
        _ => false
    };

    private static ExpressionSyntax Inner(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax group ? Inner(group.Expression) : expression;

    private sealed class Variable(VariableKind kind, int position, int loops, int function)
    {
        private readonly HashSet<string> _places = new(StringComparer.Ordinal);

        public VariableKind Kind { get; } = kind;

        public int Position { get; } = position;

        /// <summary>Gets the function values that are around the declaration.</summary>
        public int Function { get; } = function;

        public bool IsPart { get; set; }

        public bool IsRejected { get; set; }

        /// <summary>Gets how many times the program can create the same text.</summary>
        public int Created { get; private set; }

        public void Use(int functions) => IsRejected |= functions != Function;

        /// <summary>Counts a use that needs a text. A loop would create it again in each iteration.</summary>
        public void Create(int loopsAround, string place)
        {
            IsRejected |= loopsAround > loops;
            if (!_places.Add(place))
            {
                Created = 2;
            }
        }
    }
}
