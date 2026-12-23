using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Portable;

// The portable front end never depends on generated C# or on LLVM names.
internal enum Scalar { Int, UInt, Long, Bool, Float, Double, Pointer, Aggregate }

internal sealed record Field(string Name, Scalar Type);
internal sealed record Callback(Parameter[] Inputs, Scalar Result, Parameter? RecordResult = null);
internal sealed record Parameter(string Name, string? Record, Field[] Fields, Parameter[]? Children = null, Callback? Callback = null);
internal sealed record Signature(string Name, bool Export, Parameter[] Parameters, Scalar Result, Parameter? RecordResult = null)
{
    internal Field[] Inputs { get; } = Parameters.SelectMany(p => p.Fields).ToArray();
}

internal sealed record Function(Signature Signature, Statement[] Body);
internal abstract record Statement;
internal sealed record Define(int Id, bool Mutable, Expression Value) : Statement;

/// <summary>A record made of its scalar fields, or of the arguments of the function or callback that returns it.</summary>
internal sealed record RecordValue(Parameter Layout, Expression[] Fields, Signature? Producer = null, Local? Callback = null);
internal sealed record DefineRecord(int[] Ids, RecordValue Record) : Statement;
internal sealed record ReturnRecord(RecordValue Record) : Statement;
internal sealed record SetLocal(int Id, Expression Value) : Statement;
internal sealed record Return(Expression Value) : Statement;
internal sealed record Dispatch(Expression Subject, (Expression Test, Statement[] Body)[] Cases, Statement[] Fallback) : Statement;
internal sealed record Branch(Expression Condition, Statement[] IfTrue, Statement[] IfFalse) : Statement;
internal sealed record Loop(Expression Condition, Statement[] Body) : Statement;
internal sealed record RangeLoop(int Id, Expression Start, Expression End, Expression Step, bool Inclusive, Statement[] Body) : Statement;
internal sealed record Widen(Expression Value, Scalar Destination = Scalar.Long) : Expression(Destination);
internal sealed record LoopExit(bool Continue) : Statement;
internal sealed record Check(Expression Condition) : Statement;
internal abstract record Expression(Scalar Type);
internal sealed record Literal(Scalar Kind, string Text) : Expression(Kind);
internal sealed record Local(Scalar Kind, int Id) : Expression(Kind);
internal sealed record Binary(Scalar Kind, string Op, Expression Left, Expression Right) : Expression(Kind);
internal sealed record Call(Signature Function, Expression[] Arguments) : Expression(Function.Result);
internal sealed record Indirect(Scalar Result, Local Pointer, Expression[] Arguments) : Expression(Result);
internal sealed record Choice(Expression Test, Expression Yes, Expression No) : Expression(Yes.Type);
internal sealed record Negate(Expression Value) : Expression(Value.Type);

/// <summary>Resolve declarations first, then bind lexical scopes and type-check each control-flow construct.</summary>
internal sealed class PortableSemantics(Semantics.VelaIntermediate intermediate)
{
    private readonly Dictionary<string, Signature> _signatures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecordFieldSyntax[]> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Parameter> _layouts = new(StringComparer.Ordinal);
    private readonly Stack<Dictionary<string, Parameter>> _recordScopes = new();
    private readonly Dictionary<string, (Callback Signature, Local Pointer)> _callbacks = new(StringComparer.Ordinal);
    private readonly Stack<Dictionary<string, (Local Value, bool Mutable)>> _scopes = new();
    private Scalar _result;
    private Parameter? _recordResult;
    private int _next;
    private int _loopDepth;

    internal Function[] Bind(CompilationUnitSyntax root)
    {
        foreach (var record in root.Members.OfType<RecordDeclarationSyntax>())
        {
            var fields = record.Members.OfType<RecordFieldSyntax>().ToArray();
            if (record.Attributes is { Count: > 0 } || record.GenericParameters.Count != 0 || fields.Length == 0 || fields.Length != record.Members.Count ||
                fields.Any(f => f.Visibility?.Text is "private" or "internal" || !Identifier(f.Identifier.Text)) ||
                !Identifier(record.Identifier.Text) || Enum.TryParse<Scalar>(record.Identifier.Text, out _) || fields.Select(f => f.Identifier.Text).Distinct(StringComparer.Ordinal).Count() != fields.Length ||
                !_records.TryAdd(record.Identifier.Text, fields))
            {
                throw new NotSupportedException("Portable records require unique public scalar or nested record fields.");
            }
        }

        foreach (var name in _records.Keys)
        {
            Layout(name, new HashSet<string>(StringComparer.Ordinal));
        }

        var functions = root.Members.OfType<FunctionDeclarationSyntax>().ToArray();
        var ownershipImports = root.Members.OfType<IncludeDirectiveSyntax>()
            .Count(i => !i.IsModule && i.PackageName == "vela.core.ownership");
        if (functions.Length == 0 || functions.Length + _records.Count + ownershipImports != root.Members.Count)
        {
            throw new NotSupportedException("Portable input must contain functions and optional acyclic records.");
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
                if (p.Type is FunctionTypeSyntax { QuestionToken: null } callback)
                {
                    var inputs = callback.ParameterTypes.Select((type, i) => Input("p" + i.ToString(CultureInfo.InvariantCulture), type)).ToArray();
                    var output = RecordLayout(callback.ReturnType);
                    CheckSize(inputs);
                    return new Parameter(id, null, [new Field(id, Scalar.Pointer)],
                        Callback: new(inputs, output is null ? TypeOf(callback.ReturnType) : Scalar.Aggregate, output));
                }

                return Input(id, p.Type);
            }).ToArray();
            CheckSize(parameters);
            var recordResult = RecordLayout(fn.ReturnType);
            var resultType = recordResult is null ? TypeOf(fn.ReturnType) : Scalar.Aggregate;
            if (!_signatures.TryAdd(name, new Signature(name, fn.Visibility?.Text == "public" || name == "main", parameters,
                resultType, recordResult)))
            {
                throw new NotSupportedException($"Duplicate portable function '{name}'.");
            }
        }

        return functions.Select(BindFunction).ToArray();

        static void CheckSize(Parameter[] parameters)
        {
            if (parameters.Sum(p => (long)p.Fields.Length) > 4096)
            {
                throw new NotSupportedException("Portable signature exceeds 4096 scalar inputs.");
            }
        }
    }

    private Parameter Input(string name, TypeSyntax type) =>
        RecordLayout(type) is { } layout ? layout with { Name = name } : new Parameter(name, null, [new Field(name, TypeOf(type))]);

    private Parameter? RecordLayout(TypeSyntax? type) =>
        type is NamedTypeSyntax { Qualifier: null, QuestionToken: null, TypeArguments.Count: 0 } named ? _layouts.GetValueOrDefault(named.Identifier.Text) : null;

    private static bool Identifier(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static Scalar TypeOf(TypeSyntax? syntax)
    {
        if (syntax is NamedTypeSyntax { Qualifier: null, TypeArguments.Count: 0, QuestionToken: null } name &&
            Enum.TryParse<Scalar>(name.Identifier.Text, out var type) && Enum.IsDefined(type) && type is not (Scalar.Pointer or Scalar.Aggregate))
        {
            return type;
        }

        throw new NotSupportedException("Expected Int, UInt, Long, Bool, Float or Double in the portable target.");
    }

    private Parameter Layout(string name, HashSet<string> path)
    {
        if (path.Count >= 32 || !path.Add(name))
        {
            throw new NotSupportedException($"Recursive or too deep portable record '{name}'.");
        }

        if (_layouts.TryGetValue(name, out var cached))
        {
            path.Remove(name);
            return cached;
        }

        var children = new List<Parameter>();
        var leaves = new List<Field>();
        foreach (var field in _records[name])
        {
            var key = field.Identifier.Text;
            if (field.Type is NamedTypeSyntax { Qualifier: null, TypeArguments.Count: 0, QuestionToken: null } type && _records.ContainsKey(type.Identifier.Text))
            {
                var nested = Layout(type.Identifier.Text, path);
                children.Add(nested with { Name = key });
                leaves.AddRange(nested.Fields.Select(f => f with { Name = key + "." + f.Name }));
            }
            else
            {
                var leaf = new Field(key, TypeOf(field.Type));
                leaves.Add(leaf);
                children.Add(new Parameter(key, null, [leaf]));
            }

            if (leaves.Count > 4096)
            {
                throw new NotSupportedException("Portable record exceeds 4096 flattened fields.");
            }
        }

        // Cached layouts can be reached from a deeper parent. The deepest leaf may not be last.
        if (leaves.Any(static leaf => leaf.Name.Count(c => c == '.') >= 32))
        {
            throw new NotSupportedException("Portable record exceeds 32 levels of nesting.");
        }

        path.Remove(name);
        return _layouts[name] = new Parameter(name, name, leaves.ToArray(), children.ToArray());
    }

    private Function BindFunction(FunctionDeclarationSyntax fn)
    {
        var signature = _signatures[fn.Identifier.Text];
        _result = signature.Result;
        _recordResult = signature.RecordResult;
        _callbacks.Clear();
        _next = 0;
        _scopes.Push(new(StringComparer.Ordinal));
        _recordScopes.Push(new(StringComparer.Ordinal));
        foreach (var parameter in signature.Parameters)
        {
            if (parameter.Callback is { } callback)
            {
                _callbacks.Add(parameter.Name, (callback, Declare(parameter.Name, Scalar.Pointer, false)));
                continue;
            }

            if (parameter.Record is not null)
            {
                RegisterRecord(parameter.Name, parameter);
            }

            foreach (var field in parameter.Fields)
            {
                Declare(parameter.Record is null ? parameter.Name : parameter.Name + "." + field.Name, field.Type, false);
            }
        }

        var body = intermediate.Region(fn.Body).Statements().Select(BindStatement).ToArray();
        _scopes.Pop();
        _recordScopes.Pop();
        if (!Returns(body))
        {
            throw new NotSupportedException($"Every path in '{signature.Name}' must return a value.");
        }

        return new Function(signature, body);

        static bool Returns(Statement[] block) => block.Any(s => s is Return or ReturnRecord ||
            s is Branch branch && Returns(branch.IfTrue) && Returns(branch.IfFalse) ||
            s is Dispatch dispatch && Returns(dispatch.Fallback) && dispatch.Cases.All(c => Returns(c.Body)));
    }

    private Parameter? RecordAt(string name)
    {
        foreach (var scope in _recordScopes)
        {
            if (scope.TryGetValue(name, out var layout))
            {
                return layout;
            }
        }

        return null;
    }

    private void RegisterRecord(string prefix, Parameter record)
    {
        if (RecordAt(prefix) is not null || _scopes.Any(scope => scope.ContainsKey(prefix)) ||
            !_recordScopes.Peek().TryAdd(prefix, record))
        {
            throw new NotSupportedException($"Duplicate portable binding '{prefix}'.");
        }

        foreach (var child in record.Children!.Where(p => p.Record is not null))
        {
            RegisterRecord(prefix + "." + child.Name, child);
        }
    }

    private Local Declare(string name, Scalar type, bool mutable)
    {
        var value = new Local(type, _next++);
        if (RecordAt(name) is not null || _scopes.Any(scope => scope.ContainsKey(name)) || !_scopes.Peek().TryAdd(name, (value, mutable)))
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
        _recordScopes.Push(new(StringComparer.Ordinal));
        var statements = intermediate.Region(block).Statements().Select(BindStatement).ToArray();
        _scopes.Pop();
        _recordScopes.Pop();
        return statements;
    }

    private Statement BindStatement(HirStatement statement)
    {
        // Immutable portable records have value semantics. The shared checker proves the
        // lifetime before we copy their scalar leaves and erase the marker operation.
        if (statement is HirBinding { Mutable: false, Initializer: CallExpressionSyntax call } binding &&
            intermediate.Instruction(call) is { Transfer: not null, Inputs: [_, var input] })
        {
            statement = binding with { Initializer = input };
        }

        switch (statement)
        {
            case HirBinding { Mutable: false } recordLocal when RecordType(recordLocal.Initializer) is { } layout:
                if (recordLocal.Annotation is not null && recordLocal.Annotation is not NamedTypeSyntax { Qualifier: null, TypeArguments.Count: 0, QuestionToken: null } ||
                    recordLocal.Annotation is NamedTypeSyntax named && named.Identifier.Text != layout.Record)
                {
                    throw new NotSupportedException($"Expected {layout.Record} in record binding.");
                }

                var record = BindRecord(layout, recordLocal.Initializer);
                RegisterRecord(recordLocal.Name.Text, layout);
                return new DefineRecord(layout.Fields.Select(field => Declare(recordLocal.Name.Text + "." + field.Name, field.Type, false).Id).ToArray(), record);
            case HirBinding localBinding:
                return Definition(localBinding.Name.Text, localBinding.Annotation, localBinding.Initializer, localBinding.Mutable);
            case HirEvaluate { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax name } assignment }:
                var (local, mutable) = Lookup(name.Identifier.Text);
                if (!mutable)
                {
                    throw new NotSupportedException($"Cannot update '{name.Identifier.Text}'. Declare it with var.");
                }

                var right = BindValue(assignment.Value);
                var op = assignment.EqualsToken.Text;
                return new SetLocal(local.Id, Require(op == "=" ? right : Operation(op[..^1], local, right), local.Type));
            case HirReturn { Expression: { } result } when _recordResult is not null:
                return new ReturnRecord(BindRecord(_recordResult, result));
            case HirReturn { Expression: { } value }:
                return new Return(Require(BindValue(value), _result));
            case HirCheck { Message: null } assertion:
                return new Check(Require(BindValue(assertion.Condition), Scalar.Bool));
            case HirBranch conditional:
                return new Branch(Require(BindValue(conditional.Condition), Scalar.Bool), BindBlock(conditional.Then),
                    conditional.Otherwise is null ? [] : BindBlock(conditional.Otherwise));
            case HirSelect dispatch:
                return Selection(dispatch.Expression, dispatch.Cases.Select(c => (c.Value, c.Body)), dispatch.Fallback);
            case HirMatch match when match.Syntax.Cases.All(c => c.Pattern is ValueMatchPatternSyntax):
                return Selection(match.Syntax.Expression, match.Syntax.Cases.Select(c => (((ValueMatchPatternSyntax)c.Pattern).Value, c.Body)),
                    match.Syntax.DefaultClause?.Body);
            case HirFor { Collection: RangeExpressionSyntax range, Syntax.IsDestructuring: false } each:
                var start = BindValue(range.Start);
                var end = BindValue(range.End);
                var step = range.Step is null ? new Literal(Scalar.Int, "1") : BindValue(range.Step);
                if (step is Literal { Text: "0" } || start.Type is not (Scalar.Int or Scalar.Long) ||
                    end.Type is not (Scalar.Int or Scalar.Long) || step.Type is not (Scalar.Int or Scalar.Long))
                {
                    throw new NotSupportedException("For ranges require Int or Long bounds and a non-zero signed step.");
                }

                var kind = start.Type == Scalar.Long || end.Type == Scalar.Long || step.Type == Scalar.Long ? Scalar.Long : Scalar.Int;
                Expression ConvertBound(Expression e) => e.Type == kind ? e : new Widen(e);
                _scopes.Push(new(StringComparer.Ordinal));
                var cursor = Declare(each.Syntax.Identifier.Text, kind, false);
                _loopDepth++;
                var statements = BindBlock(each.Body);
                _loopDepth--;
                _scopes.Pop();
                return new RangeLoop(cursor.Id, ConvertBound(start), ConvertBound(end), ConvertBound(step), range.IsInclusive, statements);
            case HirWhile loop:
                var condition = Require(BindValue(loop.Condition), Scalar.Bool);
                _loopDepth++;
                var body = BindBlock(loop.Body);
                _loopDepth--;
                return new Loop(condition, body);
            case HirLoopTransfer transfer when _loopDepth > 0:
                return new LoopExit(transfer.Continue);
            default:
                throw new NotSupportedException($"Unsupported portable statement at offset {statement.Source.Span.Start}.");
        }

        Dispatch Selection(ExpressionSyntax selector, IEnumerable<(ExpressionSyntax Test, BlockSyntax Body)> cases, BlockSyntax? fallback)
        {
            var subject = BindValue(selector);
            var arms = cases.Select(arm => (Require(BindValue(arm.Test), subject.Type), BindBlock(arm.Body))).ToArray();
            return new Dispatch(subject, arms, fallback is null ? [] : BindBlock(fallback));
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
        var instruction = intermediate.Instruction(expression);
        var value = BindPortableValue(instruction);
        if (instruction.Type is { IsUnknown: false } resolved &&
            resolved.Name != value.Type.ToString() && expression is not LiteralExpressionSyntax)
        {
            throw new NotSupportedException($"Portable lowering cannot represent {resolved} as {value.Type} at offset {expression.Span.Start}.");
        }

        return value;
    }

    private Expression BindPortableValue(MirValue instruction)
    {
        var expression = instruction.Source;
        switch (instruction.Opcode)
        {
            case MirOpcode.Literal:
                return Constant(((LiteralExpressionSyntax)expression).LiteralToken);
            case MirOpcode.Group:
                return BindValue(instruction.Inputs[0]);
            case MirOpcode.Read:
                if (_callbacks.ContainsKey(instruction.Symbol!))
                {
                    throw new NotSupportedException("A borrowed callback may only be invoked synchronously.");
                }

                return Lookup(instruction.Symbol!).Value;
            case MirOpcode.Member:
                return Lookup(PathOf(expression)).Value;
            case MirOpcode.Select:
                var test = Require(BindValue(instruction.Inputs[0]), Scalar.Bool);
                var yes = BindValue(instruction.Inputs[1]);
                var no = BindValue(instruction.Inputs[2]);
                var targetType = ScalarType(instruction.Type) ?? yes.Type;
                return new Choice(test, Require(yes, targetType), Require(no, targetType));
            case MirOpcode.Call when expression is CallExpressionSyntax { Callee: NameExpressionSyntax callback, TypeArguments.Count: 0 } invocation
                && _callbacks.TryGetValue(callback.Identifier.Text, out var function):
                if (function.Signature.RecordResult is not null)
                {
                    throw new NotSupportedException("Bind a returned record with let before accessing it.");
                }

                return new Indirect(function.Signature.Result, function.Pointer, BindArguments(function.Signature.Inputs, invocation));
            case MirOpcode.Unary:
                var unary = (UnaryExpressionSyntax)expression;
                if (unary.OperatorToken.Text == "-" && unary.Operand is LiteralExpressionSyntax
                    { LiteralToken: { Value: 2147483648L } min } && min.Text[^1] is not ('l' or 'L' or 'U' or 'u'))
                {
                    return new Literal(Scalar.Int, "-2147483648");
                }

                var operand = BindValue(instruction.Inputs[0]);
                return instruction.Symbol switch
                {
                    "-" when operand.Type is not (Scalar.Bool or Scalar.UInt) => new Negate(operand),
                    "!" => new Binary(Scalar.Bool, "==", Require(operand, Scalar.Bool), new Literal(Scalar.Bool, "false")),
                    "~" when operand.Type is Scalar.Int or Scalar.UInt or Scalar.Long =>
                        new Binary(operand.Type, "^", operand, new Literal(operand.Type, "-1")),
                    _ => throw new NotSupportedException("Unsupported unary operation.")
                };
            case MirOpcode.Binary or MirOpcode.AndThen or MirOpcode.OrElse:
                var left = BindValue(instruction.Inputs[0]);
                var right = BindValue(instruction.Inputs[1]);
                if (ScalarType(instruction.NumericInput) is { } promotion)
                {
                    left = Require(left, promotion);
                    right = Require(right, promotion);
                }

                return Operation(instruction.Symbol!, left, right);
            case MirOpcode.Call when expression is CallExpressionSyntax { Callee: NameExpressionSyntax callee, TypeArguments.Count: 0 } call
                && _signatures.TryGetValue(instruction.CallTarget?.Identifier.Text ?? callee.Identifier.Text, out var target) && call.Arguments.Count == target.Parameters.Length
                    && call.Arguments.All(a => !a.IsNamed):
                if (target.RecordResult is not null)
                {
                    throw new NotSupportedException("Bind a returned record with let before accessing it.");
                }

                return new Call(target, BindArguments(target.Parameters, call));
            default:
                throw new NotSupportedException($"Unsupported portable expression at offset {expression.Span.Start}.");
        }
    }

    private Expression[] BindArguments(Parameter[] parameters, CallExpressionSyntax call)
    {
        if (call.Arguments.Count != parameters.Length || call.Arguments.Any(a => a.IsNamed))
        {
            throw new NotSupportedException("Portable calls require all arguments in declaration order.");
        }

        var args = new List<Expression>();
        for (var i = 0; i < parameters.Length; i++)
        {
            Expand(parameters[i], call.Arguments[i].Expression, args);
        }

        return args.ToArray();
    }

    private Parameter? RecordType(ExpressionSyntax expression) => expression switch
    {
        CallExpressionSyntax { Callee: NameExpressionSyntax callback, TypeArguments.Count: 0 } when _callbacks.TryGetValue(callback.Identifier.Text, out var function) =>
            function.Signature.RecordResult,
        CallExpressionSyntax { Callee: NameExpressionSyntax name, TypeArguments.Count: 0 } =>
            _layouts.GetValueOrDefault(name.Identifier.Text) ?? _signatures.GetValueOrDefault(name.Identifier.Text)?.RecordResult,
        NameExpressionSyntax id => RecordAt(id.Identifier.Text),
        MemberAccessExpressionSyntax member => RecordAt(PathOf(member)),
        _ => null
    };

    private RecordValue BindRecord(Parameter layout, ExpressionSyntax expression)
    {
        if (expression is CallExpressionSyntax { Callee: NameExpressionSyntax name, TypeArguments.Count: 0 } call)
        {
            if (_callbacks.TryGetValue(name.Identifier.Text, out var function) && function.Signature.RecordResult?.Record == layout.Record)
            {
                return new RecordValue(layout, BindArguments(function.Signature.Inputs, call), Callback: function.Pointer);
            }

            if (_signatures.TryGetValue(name.Identifier.Text, out var target) && target.RecordResult?.Record == layout.Record)
            {
                return new RecordValue(layout, BindArguments(target.Parameters, call), target);
            }
        }

        var args = new List<Expression>();
        Expand(layout, expression, args);
        return new RecordValue(layout, args.ToArray());
    }

    private static string PathOf(ExpressionSyntax expression) => expression switch
    {
        NameExpressionSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax member => PathOf(member.Receiver) + "." + member.Member.Text,
        CallExpressionSyntax => throw new NotSupportedException("Bind a returned record with let before accessing it."),
        _ => throw new NotSupportedException("Expected a named portable record parameter.")
    };

    private void Expand(Parameter parameter, ExpressionSyntax argument, List<Expression> args)
    {
        if (parameter.Record is null)
        {
            args.Add(Require(BindValue(argument), parameter.Fields[0].Type));
            return;
        }

        if (argument is CallExpressionSyntax { Callee: NameExpressionSyntax constructor, TypeArguments.Count: 0 } call &&
            constructor.Identifier.Text == parameter.Record && call.Arguments.Count == parameter.Children!.Length &&
            call.Arguments.All(a => !a.IsNamed))
        {
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                Expand(parameter.Children[i], call.Arguments[i].Expression, args);
            }

            return;
        }

        var path = PathOf(argument);
        if (RecordAt(path)?.Record != parameter.Record)
        {
            throw new NotSupportedException($"Expected record '{parameter.Record}' at '{path}'.");
        }

        args.AddRange(parameter.Fields.Select(f => Lookup(path + "." + f.Name).Value));
    }

    private static Scalar? ScalarType(VelaType? type) =>
        type is not null && Enum.TryParse<Scalar>(type.Name, out var result) && result is not (Scalar.Pointer or Scalar.Aggregate)
            ? result : null;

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

        if (NumericSemantics.CanWiden(value.Type.ToString(), type.ToString()))
        {
            return new Widen(value, type);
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
