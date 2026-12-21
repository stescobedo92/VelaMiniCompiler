using System.Globalization;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

// The portable front end never depends on generated C# or on LLVM names.
internal enum Scalar { Int, UInt, Long, Bool, Float, Double }

internal sealed record Field(string Name, Scalar Type);
internal sealed record Parameter(string Name, string? Record, Field[] Fields);
internal sealed record Signature(string Name, bool Export, Parameter[] Parameters, Scalar Result)
{
    internal Field[] Inputs { get; } = Parameters.SelectMany(p => p.Fields).ToArray();
}

internal sealed record Function(Signature Signature, Statement[] Body);
internal abstract record Statement;
internal sealed record Define(int Id, bool Mutable, Expression Value) : Statement;
internal sealed record SetLocal(int Id, Expression Value) : Statement;
internal sealed record Return(Expression Value) : Statement;
internal sealed record Branch(Expression Condition, Statement[] IfTrue, Statement[] IfFalse) : Statement;
internal sealed record Loop(Expression Condition, Statement[] Body) : Statement;
internal sealed record LoopExit(bool Continue) : Statement;
internal sealed record Check(Expression Condition) : Statement;
internal abstract record Expression(Scalar Type);
internal sealed record Literal(Scalar Kind, string Text) : Expression(Kind);
internal sealed record Local(Scalar Kind, int Id) : Expression(Kind);
internal sealed record Binary(Scalar Kind, string Op, Expression Left, Expression Right) : Expression(Kind);
internal sealed record Call(Signature Function, Expression[] Arguments) : Expression(Function.Result);
internal sealed record Negate(Expression Value) : Expression(Value.Type);

/// <summary>Resolve declarations first, then bind lexical scopes and type-check each control-flow construct.</summary>
internal sealed class PortableSemantics
{
    private readonly Dictionary<string, Signature> _signatures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Field[]> _records = new(StringComparer.Ordinal);
    private readonly Stack<Dictionary<string, (Local Value, bool Mutable)>> _scopes = new();
    private Scalar _result;
    private int _next;
    private int _loopDepth;

    internal Function[] Bind(CompilationUnitSyntax root)
    {
        foreach (var record in root.Members.OfType<RecordDeclarationSyntax>())
        {
            var fields = record.Members.OfType<RecordFieldSyntax>().ToArray();
            if (record.Attributes is { Count: > 0 } || record.GenericParameters.Count != 0 || fields.Length == 0 || fields.Length != record.Members.Count ||
                fields.Any(f => f.Visibility?.Text is "private" or "internal" || !Identifier(f.Identifier.Text)) ||
                !Identifier(record.Identifier.Text) || fields.Select(f => f.Identifier.Text).Distinct(StringComparer.Ordinal).Count() != fields.Length ||
                !_records.TryAdd(record.Identifier.Text, fields.Select(f => new Field(f.Identifier.Text, TypeOf(f.Type))).ToArray()))
            {
                throw new NotSupportedException("Portable records require unique public scalar fields.");
            }
        }

        var functions = root.Members.OfType<FunctionDeclarationSyntax>().ToArray();
        if (functions.Length == 0 || functions.Length + _records.Count != root.Members.Count)
        {
            throw new NotSupportedException("Portable input must contain functions and optional flat records.");
        }

        foreach (var fn in functions)
        {
            var name = fn.Identifier.Text;
            if (!Identifier(name) || fn.AsyncKeyword is not null || fn.FfiKeyword is not null || fn.GenericParameters.Count != 0 ||
                fn.Attributes is { Count: > 0 } || fn.Parameters.Any(p => p.IsOptional) || _records.ContainsKey(name) ||
                fn.Parameters.Select(p => p.Identifier.Text).Distinct(StringComparer.Ordinal).Count() != fn.Parameters.Count)
            {
                throw new NotSupportedException($"Unsupported portable signature '{name}'.");
            }

            var parameters = fn.Parameters.Select(p =>
            {
                var id = p.Identifier.Text;
                return p.Type is NamedTypeSyntax { QuestionToken: null, TypeArguments.Count: 0 } named &&
                    _records.TryGetValue(named.Identifier.Text, out var fields)
                    ? new Parameter(id, named.Identifier.Text, fields)
                    : new Parameter(id, null, [new Field(id, TypeOf(p.Type))]);
            }).ToArray();
            if (!_signatures.TryAdd(name, new Signature(name, fn.Visibility?.Text == "public" || name == "main", parameters, TypeOf(fn.ReturnType))))
            {
                throw new NotSupportedException($"Duplicate portable function '{name}'.");
            }
        }

        return functions.Select(BindFunction).ToArray();
    }

    private static bool Identifier(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static Scalar TypeOf(TypeSyntax? syntax)
    {
        if (syntax is NamedTypeSyntax { TypeArguments.Count: 0, QuestionToken: null } name &&
            Enum.TryParse<Scalar>(name.Identifier.Text, out var type) && Enum.IsDefined(type))
        {
            return type;
        }

        throw new NotSupportedException("Expected Int, UInt, Long, Bool, Float or Double in the portable target.");
    }

    private Function BindFunction(FunctionDeclarationSyntax fn)
    {
        var signature = _signatures[fn.Identifier.Text];
        _result = signature.Result;
        _next = 0;
        _scopes.Push(new(StringComparer.Ordinal));
        foreach (var parameter in signature.Parameters)
        {
            foreach (var field in parameter.Fields)
            {
                Declare(parameter.Record is null ? parameter.Name : parameter.Name + "." + field.Name, field.Type, false);
            }
        }

        var body = fn.Body.Statements.Select(BindStatement).ToArray();
        _scopes.Pop();
        if (!Returns(body))
        {
            throw new NotSupportedException($"Every path in '{signature.Name}' must return a value.");
        }

        return new Function(signature, body);

        static bool Returns(Statement[] block) => block.Any(s => s is Return ||
            s is Branch branch && Returns(branch.IfTrue) && Returns(branch.IfFalse));
    }

    private Local Declare(string name, Scalar type, bool mutable)
    {
        var value = new Local(type, _next++);
        if (_scopes.Any(scope => scope.ContainsKey(name)) || !_scopes.Peek().TryAdd(name, (value, mutable)))
        {
            throw new NotSupportedException($"Duplicate local '{name}'.");
        }

        return value;
    }

    private (Local Value, bool Mutable) Lookup(string name)
    {
        foreach (var scope in _scopes)
        {
            if (scope.TryGetValue(name, out var value))
            {
                return value;
            }
        }

        throw new NotSupportedException($"Unknown portable variable '{name}'.");
    }

    private Statement[] BindBlock(BlockSyntax block)
    {
        _scopes.Push(new(StringComparer.Ordinal));
        var statements = block.Statements.Select(BindStatement).ToArray();
        _scopes.Pop();
        return statements;
    }

    private Statement BindStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case LetStatementSyntax let:
                return Definition(let.Identifier.Text, let.Type, let.Initializer, false);
            case VarStatementSyntax variable:
                return Definition(variable.Identifier.Text, variable.Type, variable.Initializer, true);
            case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax name } assignment }:
                var (local, mutable) = Lookup(name.Identifier.Text);
                if (!mutable)
                {
                    throw new NotSupportedException($"Cannot update '{name.Identifier.Text}'. Declare it with var.");
                }

                var right = BindValue(assignment.Value);
                var op = assignment.EqualsToken.Text;
                return new SetLocal(local.Id, Require(op == "=" ? right : Operation(op[..^1], local, right), local.Type));
            case ReturnStatementSyntax { Expression: { } value }:
                return new Return(Require(BindValue(value), _result));
            case AssertStatementSyntax { Message: null } assertion:
                return new Check(Require(BindValue(assertion.Condition), Scalar.Bool));
            case IfStatementSyntax conditional:
                var fallback = conditional.ElseClause;
                return new Branch(Require(BindValue(conditional.Condition), Scalar.Bool), BindBlock(conditional.ThenBlock),
                    fallback is null ? [] : fallback.ElseIf is { } nested ? [BindStatement(nested)] : BindBlock(fallback.Block));
            case WhileStatementSyntax loop:
                var condition = Require(BindValue(loop.Condition), Scalar.Bool);
                _loopDepth++;
                var body = BindBlock(loop.Body);
                _loopDepth--;
                return new Loop(condition, body);
            case BreakStatementSyntax or ContinueStatementSyntax when _loopDepth > 0:
                return new LoopExit(statement is ContinueStatementSyntax);
            default:
                throw new NotSupportedException($"Unsupported portable statement at offset {statement.Span.Start}.");
        }

        Define Definition(string name, TypeSyntax? annotation, ExpressionSyntax initializer, bool mutable)
        {
            var expression = BindValue(initializer);
            var typed = annotation is null ? expression : Require(expression, TypeOf(annotation));
            return new Define(Declare(name, typed.Type, mutable).Id, mutable, typed);
        }
    }

    private Expression BindValue(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return Constant(literal.LiteralToken);
            case ParenthesizedExpressionSyntax group:
                return BindValue(group.Expression);
            case NameExpressionSyntax id:
                return Lookup(id.Identifier.Text).Value;
            case MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax receiver } member:
                return Lookup(receiver.Identifier.Text + "." + member.Member.Text).Value;
            case UnaryExpressionSyntax unary:
                if (unary.OperatorToken.Text == "-" && unary.Operand is LiteralExpressionSyntax
                    { LiteralToken: { Value: 2147483648L } min } && min.Text[^1] is not ('l' or 'L' or 'U' or 'u'))
                {
                    return new Literal(Scalar.Int, "-2147483648");
                }

                var operand = BindValue(unary.Operand);
                return unary.OperatorToken.Text switch
                {
                    "-" when operand.Type is not (Scalar.Bool or Scalar.UInt) => new Negate(operand),
                    "!" => new Binary(Scalar.Bool, "==", Require(operand, Scalar.Bool), new Literal(Scalar.Bool, "false")),
                    "~" when operand.Type is Scalar.Int or Scalar.UInt or Scalar.Long =>
                        new Binary(operand.Type, "^", operand, new Literal(operand.Type, "-1")),
                    _ => throw new NotSupportedException("Unsupported unary operation.")
                };
            case BinaryExpressionSyntax binary:
                return Operation(binary.OperatorToken.Text, BindValue(binary.Left), BindValue(binary.Right));
            case CallExpressionSyntax { Callee: NameExpressionSyntax callee, TypeArguments.Count: 0 } call
                when _signatures.TryGetValue(callee.Identifier.Text, out var target) && call.Arguments.Count == target.Parameters.Length
                    && call.Arguments.All(a => !a.IsNamed):
                var args = new List<Expression>();
                for (var i = 0; i < target.Parameters.Length; i++)
                {
                    var parameter = target.Parameters[i];
                    var argument = call.Arguments[i].Expression;
                    if (parameter.Record is null)
                    {
                        args.Add(Require(BindValue(argument), parameter.Fields[0].Type));
                    }
                    else if (argument is CallExpressionSyntax { Callee: NameExpressionSyntax constructor, TypeArguments.Count: 0 } record &&
                        constructor.Identifier.Text == parameter.Record && record.Arguments.Count == parameter.Fields.Length &&
                        record.Arguments.All(a => !a.IsNamed))
                    {
                        args.AddRange(record.Arguments.Select((a, j) => Require(BindValue(a.Expression), parameter.Fields[j].Type)));
                    }
                    else
                    {
                        throw new NotSupportedException("Pass a positional record constructor to the portable function.");
                    }
                }

                return new Call(target, args.ToArray());
            default:
                throw new NotSupportedException($"Unsupported portable expression at offset {expression.Span.Start}.");
        }
    }

    private static Expression Require(Expression value, Scalar type)
    {
        if (value.Type == type)
        {
            return value;
        }

        if (value is Literal { Type: Scalar.Int } number &&
            (type == Scalar.Long || type == Scalar.UInt && number.Text[0] != '-'))
        {
            return new Literal(type, number.Text);
        }

        throw new NotSupportedException($"Expected {type}, got {value.Type}. Use matching numeric types.");
    }

    private static Binary Operation(string op, Expression left, Expression right)
    {
        var shift = op is "<<" or ">>";
        if (!shift && left.Type != right.Type && left is Literal { Type: Scalar.Int })
        {
            left = Require(left, right.Type);
        }

        right = Require(right, shift ? Scalar.Int : left.Type);
        var type = left.Type;
        var result = op switch
        {
            "==" or "!=" => Scalar.Bool,
            "&&" or "||" when type == Scalar.Bool => Scalar.Bool,
            "<" or "<=" or ">" or ">=" when type != Scalar.Bool => Scalar.Bool,
            "+" or "-" or "*" or "/" when type != Scalar.Bool => type,
            "%" or "&" or "|" or "^" or "<<" or ">>" when type is Scalar.Int or Scalar.UInt or Scalar.Long => type,
            _ => throw new NotSupportedException($"Unsupported portable operator '{op}' on {type}.")
        };

        return new Binary(result, op, left, right);
    }

    private static Literal Constant(SyntaxToken token)
    {
        if (token.Kind is TokenKind.TrueKeyword or TokenKind.FalseKeyword)
        {
            return new Literal(Scalar.Bool, token.Text);
        }

        if (token.Value is long integer)
        {
            var type = token.Text[^1] switch
            {
                'l' or 'L' => Scalar.Long,
                'u' or 'U' when integer <= uint.MaxValue => Scalar.UInt,
                _ when integer <= int.MaxValue => Scalar.Int,
                _ => throw new NotSupportedException("Portable literal outside its declared range.")
            };
            return new Literal(type, integer.ToString(CultureInfo.InvariantCulture));
        }

        if (token.Value is float or double)
        {
            var number = Convert.ToDouble(token.Value, CultureInfo.InvariantCulture);
            return new Literal(token.Value is float ? Scalar.Float : Scalar.Double,
                "0x" + BitConverter.DoubleToInt64Bits(number).ToString("X16", CultureInfo.InvariantCulture));
        }

        throw new NotSupportedException("Portable literals support scalar numbers and booleans.");
    }
}
