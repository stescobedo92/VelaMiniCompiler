using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Vela.Backend.Emission;
using Vela.Backend.Semantics;
using Vela.Backend.Optimization;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private void EmitScript(MirRegion statements)
    {
        BeginDeclaration();
        _writer.WriteLine("private static int __script()");
        _writer.WriteLine("{");
        _writer.Indent();
        if (_options.Profile)
        {
            _writer.WriteLine("using var __velaTiming = global::Vela.Runtime.VelaProfiler.Enter(\"<script>\");");
        }
        var scope = new Scope(null);
        var script = TextSpan.FromBounds(statements.Operations[0].Source.Span.Start, statements.Operations[^1].Source.Span.End);
        _bindingScope = script;
        InspectBody(script);
        FindTextViews([], [.. statements.Operations.Select(static operation => operation.Source).OfType<StatementSyntax>()], isAsync: false, VelaType.Unit, name: null);

        // No function has an empty name, so no other one gives these names to its structs.
        BeginFunctionStructs(string.Empty, script, isGeneric: false);
        BeginReused();
        _ = EmitStatements(statements, scope, VelaType.WholeNumber, tailReturnsValue: false);
        WriteReused();
        ReportUnusedBindings(scope);
        _writer.WriteLine("return 0;");
        _writer.Unindent();
        _writer.WriteLine("}");
        WriteFunctionStructs();
    }

    private bool EmitBlock(BlockSyntax block, Scope parent, VelaType returnType, bool isTailBlock)
    {
        // Bindings declared here are visible only inside this block (tooling scope; C# scoping is separate).
        var outerBindingScope = _bindingScope;
        _bindingScope = block.Span;
        try
        {
            return EmitBlockCore(block, parent, returnType, isTailBlock);
        }
        finally
        {
            _bindingScope = outerBindingScope;
        }
    }

    private bool EmitBlockCore(BlockSyntax block, Scope parent, VelaType returnType, bool isTailBlock)
    {
        var scope = new Scope(parent);
        var region = Intermediate.Region(block);
        if (!region.HasDefers)
        {
            var blockReturns = EmitStatements(region, scope, returnType, isTailBlock);
            ReportUnusedBindings(scope);
            return blockReturns;
        }

        var identifier = _deferScopeIdentifier++.ToString(CultureInfo.InvariantCulture);
        var deferScope = "__velaDefers" + identifier;
        var primaryException = "__velaPrimaryException" + identifier;
        _writer.WriteLine($"var {deferScope} = new VelaDeferScope();");
        _writer.WriteLine($"Exception {primaryException} = null;");
        _writer.WriteLine("try");
        _writer.WriteLine("{");
        _writer.Indent();
        _deferScopes.Push(deferScope);
        bool returns;
        try
        {
            returns = EmitStatements(region, scope, returnType, isTailBlock);
        }
        finally
        {
            _ = _deferScopes.Pop();
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine($"catch (Exception __velaFailure{identifier})");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{primaryException} = __velaFailure{identifier};");
        _writer.WriteLine("throw;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine("finally");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{deferScope}.Run({primaryException});");
        _writer.Unindent();
        _writer.WriteLine("}");
        ReportUnusedBindings(scope);
        return returns;
    }

    private bool EmitStatements(MirRegion region, Scope scope, VelaType returnType, bool tailReturnsValue)
    {
        var index = 0;
        foreach (var statement in region.Statements())
        {
            var isTail = tailReturnsValue && index == region.Operations.Length - 1;
            var returns = EmitStatement(statement, scope, returnType, isTail, region.Operations.AsSpan(index + 1));
            if (returns && index < region.Operations.Length - 1)
            {
                Report("VEL3011", region.Operations[index + 1].Source.Span, "Unreachable statement after a return.", "Remove the statement or move it before the return.");
            }

            if (!returns)
            {
                GiveBuilders(_builderEnds.After(statement.Source.Span.Start));
            }

            if (isTail)
            {
                FlushGroup();
                return returns;
            }

            index++;
        }

        FlushGroup();
        return false;
    }

    private bool EmitStatement(HirStatement operation, Scope scope, VelaType returnType, bool isTail, ReadOnlySpan<HirStatement> following)
    {
        // An expression can contain statements, whose variables are not the ones of the statement around it.
        var namesAround = _namesUsed;
        var returns = EmitOneStatement(operation, scope, returnType, isTail, following);
        _namesUsed = namesAround;
        return returns;
    }

    private bool EmitOneStatement(HirStatement operation, Scope scope, VelaType returnType, bool isTail, ReadOnlySpan<HirStatement> following)
    {
        var statement = operation.Source;
        _namesUsed = _optimize && operation is HirBinding or HirEvaluate { Expression: AssignmentExpressionSyntax } ? [] : null;
        if (!_optimize || !MayJoinGroup(operation, returnType, isTail))
        {
            FlushGroup();
        }

        WriteLineDirective(statement);
        if (_options.Coverage)
        {
            // Statement-granularity coverage: the key matches the analyzer's statement locations exactly.
            _writer.WriteLine($"VelaCoverage.Hit({SourceLocationCode(statement)});");
        }

        if (_options.DebugHooks)
        {
            _writer.WriteLine($"VelaDebugger.Statement({SourceLocationCode(statement)}{DebugVariablesCode(scope)});");
        }

        switch (operation)
        {
            case HirBinding local when _reachedValues is not null && _reachedValues.TryGetValue(local.Syntax, out var reached):
                var reachedName = AddVariable(scope, local.Name.Text, new VariableSymbol(reached.Type, local.Mutable), local.Name.Span);
                FlushGroup();
                _writer.WriteLine($"{CSharpType(reached.Type)} {reachedName} = {reached.Code};");
                return false;
            case HirBinding local:
                EmitVariable(local, scope, following);
                return false;
            case HirDeclaration { Syntax: ConstStatementSyntax constant }:
                EmitLocalConstant(constant, scope);
                return false;
            case HirDeclaration { Syntax: TupleDestructuringStatementSyntax tupleDestructuring }:
                EmitTupleDestructuring(tupleDestructuring, scope);
                return false;
            case HirDeclaration { Syntax: RecordDestructuringStatementSyntax recordDestructuring }:
                EmitRecordDestructuring(recordDestructuring, scope);
                return false;
            case HirReturn result:
                GiveBuilders(_builderEnds.Before(statement.Span.Start));
                EmitReturn(result.Syntax, scope, returnType);
                return true;
            case HirCheck assertion:
                EmitAssert(assertion.Syntax, scope);
                return false;
            case HirDefer defer:
                EmitDefer(defer.Syntax, scope);
                return false;
            case HirProtect guard:
                return EmitTry(guard.Syntax, scope, returnType, isTail);
            case HirEvaluate eval:
                return EmitExpressionStatement(eval.Expression, scope, returnType, isTail);
            case HirBranch conditional:
                return EmitIf(conditional, scope, returnType, isTail, following);
            case HirFor loop:
                EmitFor(loop, scope, returnType);
                return false;
            case HirWhile loop:
                EmitWhile(loop, scope, returnType);
                return false;
            case HirLoopTransfer transfer:
                GiveBuilders(_builderEnds.Before(statement.Span.Start));
                return EmitLoopControl(transfer.Keyword, transfer.Continue ? "continue" : "break");
            case HirSelect selection:
                return EmitSwitch(selection, scope, returnType, isTail);
            case HirMatch match:
                return EmitMatch(match.Syntax, scope, returnType, isTail);
            case HirDeclaration { Syntax: FunctionDeclarationSyntax or RecordDeclarationSyntax }:
                Report("VEL3012", statement.Span, "Declarations are only allowed at the top level.", "Move this declaration outside the current function or block.");
                return false;
            default:
                Report("VEL3013", statement.Span, "Unsupported statement.");
                return false;
        }
    }

    /// <summary>
    /// Builds the lazy variable accessors passed to a debug hook. Synthetic bindings are excluded because
    /// their replacement code is not guaranteed to be a side-effect-free variable read.
    /// </summary>
    private static string DebugVariablesCode(Scope scope)
    {
        var builder = new StringBuilder();
        foreach (var variable in scope.VisibleVariables())
        {
            // An argument that a default value reads has no name.
            if (variable.Kind == BindingKind.Synthetic || variable.Name is "_" or "" || variable.Type.IsUnknown)
            {
                continue;
            }

            builder.Append(", new VelaDebugVariable(")
                .Append(QuoteString(variable.Name)).Append(", ")
                .Append(QuoteString(variable.Type.ToString())).Append(", () => (object)(")
                .Append(variable.CSharpCode).Append("))");
        }

        return builder.ToString();
    }

    private void EmitVariable(HirBinding local, Scope scope, ReadOnlySpan<HirStatement> following)
    {
        var (name, span, initializer, mutable, declaredTypeSyntax) = (local.Name.Text, local.Name.Span, local.Initializer, local.Mutable, local.Annotation);
        var annotation = declaredTypeSyntax is null ? null : ResolveWrittenType(declaredTypeSyntax, declaredTypeSyntax.Span);
        var initializerResult = LinearValue(initializer, EmitExpression(initializer, scope, annotation));
        if (_optimize && initializer is CallExpressionSyntax { Arguments.Count: 0 }
            && initializerResult.Type.Name is "List" or "HashMap" or "HashSet")
        {
            initializerResult = WithInitialCapacity(local, initializerResult, scope, following);
        }
        var declaredType = annotation ?? (RequireValue(initializerResult, initializer) ? initializerResult.Type : VelaType.Unknown);
        EnsureAssignable(declaredType, initializerResult.Type, initializer.Span);
        var symbol = new VariableSymbol(declaredType, mutable);
        var variable = AddVariable(scope, name, symbol, span);
        var value = Coerce(declaredType, initializerResult, initializer);
        if (_optimize && !mutable && initializer is CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: "Array" } })
        {
            symbol.FixedLength = value.FixedLength;
        }

        SetRange(scope, symbol, value);
        symbol.Known = mutable ? null : value.Known;
        if (TryScratch(local, symbol, value, following))
        {
            return;
        }

        if (!TryDeclareView(span.Start, symbol, value) && !TryDeclareOwned(span.Start, symbol, value) && !TryDeclareBuilder(span.Start, symbol, value) && !TryDeclareShared(symbol, name, variable, value.Code) && !TryJoinGroup(variable, declaredType, value, initializer))
        {
            FlushGroup();
            _writer.WriteLine($"{CSharpType(declaredType)} {variable} = {value.Code};");
            DeclareItems(symbol);
        }
    }

    private void EmitTupleDestructuring(TupleDestructuringStatementSyntax statement, Scope scope)
    {
        var value = EmitExpression(statement.Initializer, scope);
        if (value.Type.Name != "Tuple")
        {
            Report("VEL3025", statement.Initializer.Span, $"Cannot tuple-destructure a value of type '{value.Type}'.", "Use a tuple value with the same number of elements.");
        }
        else if (value.Type.TypeArguments.Count != statement.Bindings.Count)
        {
            Report("VEL3025", statement.Span, $"Tuple destructuring expects {statement.Bindings.Count} element(s), but the value contains {value.Type.TypeArguments.Count}.", "Use exactly one binding per tuple element.");
        }

        var temporary = "__velaDestructure" + _destructuringIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"var {temporary} = {value.Code};");
        for (var index = 0; index < statement.Bindings.Count; index++)
        {
            var binding = statement.Bindings[index];
            if (binding.Text == "_")
            {
                continue;
            }

            var elementType = value.Type.Name == "Tuple" && index < value.Type.TypeArguments.Count
                ? value.Type.TypeArguments[index]
                : VelaType.Unknown;
            var variable = AddVariable(scope, binding.Text, new VariableSymbol(elementType, false), binding.Span);
            _writer.WriteLine($"{CSharpType(elementType)} {variable} = {temporary}.Item{(index + 1).ToString(CultureInfo.InvariantCulture)};");
        }
    }

    private void EmitRecordDestructuring(RecordDestructuringStatementSyntax statement, Scope scope)
    {
        var value = EmitExpression(statement.Initializer, scope);

        // The value already says which record this is, so a name shared by several modules needs no qualifier here.
        if (!(_records.TryGetValue(value.Type.Name, out var record) && record.Syntax.Identifier.Text == statement.RecordType.Text)
            && !_records.TryGetValue(_modules.TypeKey(statement.RecordType), out record))
        {
            Report("VEL3025", statement.RecordType.Span, $"Unknown record '{statement.RecordType.Text}' in destructuring pattern.", "Use a declared record type.");
            return;
        }

        if (!string.Equals(value.Type.Name, record.Key, StringComparison.Ordinal))
        {
            Report("VEL3025", statement.Initializer.Span, $"Record destructuring expects '{statement.RecordType.Text}', but found '{value.Type}'.", "Use a value of the record type named by the pattern.");
        }

        ReferenceType(statement.RecordType, record.Key);
        var fields = record.Syntax.Members.OfType<RecordFieldSyntax>().DistinctBy(field => field.Identifier.Text)
            .ToDictionary(static field => field.Identifier.Text, StringComparer.Ordinal);
        var namedFields = statement.Fields.Where(static field => field.Text != "_").Select(static field => field.Text).ToHashSet(StringComparer.Ordinal);
        var missing = fields.Keys.Where(name => !namedFields.Contains(name)).OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
        {
            Report("VEL3025", statement.Span, $"Record destructuring is missing field(s): {string.Join(", ", missing)}.", "List every record field exactly once or use tuple destructuring for positional data.");
        }

        var temporary = "__velaDestructure" + _destructuringIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"var {temporary} = {value.Code};");
        var substitutions = CreateGenericSubstitutions(record.GenericNames, value.Type.TypeArguments.ToArray());
        foreach (var binding in statement.Fields)
        {
            if (binding.Text == "_")
            {
                continue;
            }

            if (!fields.TryGetValue(binding.Text, out var field))
            {
                Report("VEL3025", binding.Span, $"Record '{statement.RecordType.Text}' has no field named '{binding.Text}'.", "Use one of the declared record fields.");
                continue;
            }

            _modules.CheckMember(binding, field.Visibility, record.ToType(), CurrentOwner);
            var fieldType = FieldType(field.Type, record.GenericNames, substitutions);
            var variable = AddVariable(scope, binding.Text, new VariableSymbol(fieldType, false), binding.Span);
            _writer.WriteLine($"{CSharpType(fieldType)} {variable} = {temporary}.{EscapeIdentifier(binding.Text)};");
        }
    }

    private void EmitReturn(ReturnStatementSyntax statement, Scope scope, VelaType returnType)
    {
        if (statement.Expression is null)
        {
            if (!returnType.IsSameAs(VelaType.Unit))
            {
                Report("VEL3007", statement.ReturnKeyword.Span, $"A function returning {returnType} requires a value.", "Return an expression with the declared return type.");
            }

            _writer.WriteLine("return;");
            return;
        }

        var expression = EmitExpression(statement.Expression, scope, returnType);
        if (returnType.IsSameAs(VelaType.Unit))
        {
            Report("VEL3020", statement.Expression.Span, "A Void function cannot return a value.", "Remove the expression and use 'return;'.");
            _writer.WriteLine($"{expression.Code};");
            _writer.WriteLine("return;");
            return;
        }

        RecordReturn(expression);
        if (statement.Expression is CallExpressionSyntax && _tailFunction is { } function && expression.TailArguments is { } arguments)
        {
            WriteTailJump(function, arguments, statement);
            return;
        }

        _writer.WriteLine($"return {ConvertCode(returnType, expression, statement.Expression)};");
    }

    private void EmitAssert(AssertStatementSyntax assertion, Scope scope)
    {
        var condition = EmitExpression(assertion.Condition, scope);
        EnsureAssignable(VelaType.Bool, condition.Type, assertion.Condition.Span);
        var messageCode = QuoteString($"assertion failed: {DescribeSource(assertion.Condition)}");
        if (assertion.Message is not null)
        {
            var messageExpression = EmitExpression(assertion.Message, scope);
            EnsureAssignable(VelaType.Text, messageExpression.Type, assertion.Message.Span);
            messageCode = messageExpression.Code;
        }

        // The message is built only when the assertion fails, so a passing assert allocates nothing.
        _writer.WriteLine($"if (!({condition.Code}))");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"global::Vela.Runtime.Contract.Fail({messageCode}, {SourceLocationCode(assertion)});");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private bool EmitTry(TryStatementSyntax protectedStatement, Scope scope, VelaType returnType, bool isTail)
    {
        _writer.WriteLine("try");
        _writer.WriteLine("{");
        _writer.Indent();
        var tryReturns = EmitBlock(protectedStatement.TryBlock, scope, returnType, isTail);
        _writer.Unindent();
        _writer.WriteLine("}");

        var catchReturns = new List<bool>();
        var caughtTypes = new HashSet<string>(StringComparer.Ordinal);
        var caughtBaseException = false;
        foreach (var catchClause in protectedStatement.Catches)
        {
            var exceptionType = ResolveWrittenType(catchClause.ExceptionType, catchClause.ExceptionType.Span);
            if (!RuntimeExceptionRanks.TryGetValue(exceptionType.Name, out var rank))
            {
                Report("VEL3018", catchClause.ExceptionType.Span, $"Type '{exceptionType}' cannot be used in a Vela catch clause.", "Catch one of the documented Vela runtime exception types.");
            }
            else
            {
                if (!caughtTypes.Add(exceptionType.Name))
                {
                    Report("VEL3018", catchClause.ExceptionType.Span, $"Duplicate catch for '{exceptionType.Name}'.", "Keep one handler for each exception type.");
                }

                if (caughtBaseException && rank > 0)
                {
                    Report("VEL3018", catchClause.ExceptionType.Span, $"Catch for '{exceptionType.Name}' is unreachable after VelaRuntimeException.", "Place more-specific exception types before VelaRuntimeException.");
                }

                caughtBaseException |= rank == 0;
            }

            var catchScope = new Scope(scope);
            var caught = AddVariable(catchScope, catchClause.Identifier.Text, new VariableSymbol(exceptionType, false), catchClause.Identifier.Span, BindingKind.CatchVariable, catchClause.Span);
            // Vela permits a handler to ignore its exception binding.
            _writer.WriteLine("#pragma warning disable CS0168");
            _writer.WriteLine($"catch ({CSharpType(exceptionType)} {caught})");
            _writer.WriteLine("#pragma warning restore CS0168");
            _writer.WriteLine("{");
            _writer.Indent();
            catchReturns.Add(EmitBlock(catchClause.Block, catchScope, returnType, isTail));
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        if (protectedStatement.FinallyClause is not null)
        {
            _writer.WriteLine("finally");
            _writer.WriteLine("{");
            _writer.Indent();
            _ = EmitBlock(protectedStatement.FinallyClause.Block, scope, returnType, isTailBlock: false);
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        return isTail && tryReturns && (catchReturns.Count == 0 || catchReturns.All(static returns => returns));
    }

    private void EmitDefer(DeferStatementSyntax defer, Scope scope)
    {
        if (!_deferScopes.TryPeek(out var deferScope))
        {
            Report("VEL3017", defer.Span, "A defer statement is only valid inside a block.", "Move the deferred call into a function or control-flow block.");
            return;
        }

        if (defer.Invocation is not CallExpressionSyntax call)
        {
            Report("VEL3017", defer.Invocation.Span, "A defer statement requires a call expression.", "Use syntax such as 'defer tcp.close(connection);'.");
            return;
        }

        var snapshotScope = new Scope(scope);
        var callee = SnapshotDeferredCallee(call.Callee, scope, snapshotScope);
        var arguments = new List<CallArgumentSyntax>(call.Arguments.Count);
        foreach (var argument in call.Arguments)
        {
            var value = EmitExpression(argument.Expression, scope);
            var name = CreateDeferSnapshot(value, snapshotScope);
            arguments.Add(new CallArgumentSyntax(
                argument.Name,
                argument.ColonToken,
                new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, argument.Span, name))));
        }

        var snapshot = new CallExpressionSyntax(
            callee,
            call.LessToken,
            call.TypeArguments,
            call.GreaterToken,
            call.LeftParenthesis,
            arguments,
            call.RightParenthesis);
        var invocation = EmitCall(snapshot, snapshotScope);
        _writer.WriteLine($"{deferScope}.Push(() => {{ {(invocation.Type.IsSameAs(VelaType.Unit) ? string.Empty : "_ = ")}{invocation.Code}; }});");
    }

    private ExpressionSyntax SnapshotDeferredCallee(ExpressionSyntax callee, Scope scope, Scope snapshotScope)
    {
        if (callee is NameExpressionSyntax)
        {
            return callee;
        }

        if (callee is MemberAccessExpressionSyntax member)
        {
            if (member.Receiver is NameExpressionSyntax { Identifier.Text: var alias }
                && (_coreModuleAliases.ContainsKey(alias) || _importsByAlias.ContainsKey(alias)))
            {
                return member;
            }

            var receiver = EmitExpression(member.Receiver, scope);
            var name = CreateDeferSnapshot(receiver, snapshotScope);
            return new MemberAccessExpressionSyntax(
                new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, member.Receiver.Span, name)),
                member.DotToken,
                member.Member);
        }

        return new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, callee.Span, CreateDeferSnapshot(EmitExpression(callee, scope), snapshotScope)));
    }

    private string CreateDeferSnapshot(ExpressionResult value, Scope scope)
    {
        var name = "__velaDeferValue" + _deferSnapshotIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"{(IsUntyped(value.Type) ? "object" : "var")} {name} = {value.Code};");
        AddVariable(scope, name, new VariableSymbol(value.Type, false), default, BindingKind.Synthetic);
        return name;
    }

    private bool EmitExpressionStatement(ExpressionSyntax expression, Scope scope, VelaType returnType, bool isTail)
    {
        var returns = isTail && !returnType.IsSameAs(VelaType.Unit);
        if (expression is AssignmentExpressionSyntax { IsCompound: true } compound)
        {
            EmitCompoundAssignment(compound, scope);
            return false;
        }

        var result = EmitExpression(expression, scope, returns ? returnType : null);
        if (expression is AssignmentExpressionSyntax assignment && !returns)
        {
            WriteAssignment(result, assignment, scope);
            return false;
        }

        if (returns)
        {
            RecordReturn(result);
            if (expression is CallExpressionSyntax && _tailFunction is { } function && result.TailArguments is { } arguments)
            {
                WriteTailJump(function, arguments, expression);
                return true;
            }

            _writer.WriteLine($"return {ConvertCode(returnType, result, expression)};");
            return true;
        }

        if (expression is not (CallExpressionSyntax or AwaitExpressionSyntax))
        {
            Report("VEL3053", expression.Span, $"The value of '{DescribeSource(expression)}' is not used.", "Assign it, pass it to a call, or remove the statement.");
        }
        else if (expression is CallExpressionSyntax && result.Type.Name == "Future" && _isEmittingAsyncFunction)
        {
            Report("VEL3053", expression.Span, $"The result of '{DescribeSource(expression)}' is not used, so its errors would be lost.", "Write 'await' before the call, or keep the task with 'let' and wait for it later.");
        }

        // C# accepts only some expressions as a statement, and the code of a call can be any other one, such as a cast.
        var discards = !result.Type.IsSameAs(VelaType.Unit);
        _writer.WriteLine($"{(discards ? "_ = " : string.Empty)}{result.Code};");
        return false;
    }

    /// <summary>
    /// Lowers <c>target op= value</c> to <c>target = target op value</c>. A receiver or index that is not a
    /// plain name, literal, or field read is evaluated once into a local first, so side effects in the target
    /// run exactly once, left to right, without closures or allocations.
    /// </summary>
    private void EmitCompoundAssignment(AssignmentExpressionSyntax assignment, Scope scope)
    {
        var statementScope = new Scope(scope);
        var target = assignment.Target switch
        {
            MemberAccessExpressionSyntax member => member with { Receiver = StabilizePlace(member.Receiver, scope, statementScope) },
            IndexExpressionSyntax index when LinearElement(index) is not null => index,
            IndexExpressionSyntax index => index with
            {
                Receiver = StabilizeOperand(index.Receiver, scope, statementScope, isFieldReceiver: false),
                Index = StabilizeOperand(index.Index, scope, statementScope, isFieldReceiver: false, isRealIndex: HasRealElements(index.Receiver, scope))
            },
            _ => assignment.Target
        };

        var operatorToken = new SyntaxToken(assignment.BinaryOperatorKind, assignment.EqualsToken.Span, assignment.EqualsToken.Text[..^1]);
        var equalsToken = new SyntaxToken(TokenKind.Equals, assignment.EqualsToken.Span, "=");
        if (assignment.Target is IndexExpressionSyntax original)
        {
            _keptLoop?.Elements.Replace(original, (IndexExpressionSyntax)target);
        }

        var lowered = new AssignmentExpressionSyntax(target, equalsToken, new BinaryExpressionSyntax(target, operatorToken, assignment.Value));
        WriteAssignment(EmitAssignment(lowered, statementScope), assignment, scope);
    }

    private static bool HasRealElements(ExpressionSyntax collection, Scope scope) => collection is NameExpressionSyntax name
        && scope.TryLookup(name.Identifier.Text, out var variable)
        && variable.Type is { Name: "List" or "Array", TypeArguments: [var element] } && IsReal(element);

    private ExpressionSyntax StabilizeOperand(ExpressionSyntax operand, Scope scope, Scope statementScope, bool isFieldReceiver, bool isRealIndex = false)
    {
        if (IsStableOperand(operand))
        {
            return operand;
        }

        var value = EmitExpression(operand, scope);
        if (isFieldReceiver && _objects.TryGetValue(value.Type.Name, out var objectSymbol) && objectSymbol.Syntax.Kind == ObjectDeclarationKind.Struct)
        {
            // Updating a field of a struct copy would silently lose the write.
            Report("VEL3031", operand.Span, $"Cannot compound-assign a field of the struct value produced by this expression.", "Store the struct in a 'var' binding, update it, and assign it back.");
        }

        var name = "__velaCompound" + _compoundIdentifier++.ToString(CultureInfo.InvariantCulture);
        var symbol = new VariableSymbol(value.Type, false, name) { Name = name, Kind = BindingKind.Synthetic };
        if (_optimize && isRealIndex && value.Pure is null && value.Wide is { HasTestedFactors: false } wide)
        {
            // Computed with 64 bits, the index needs no test of its own: a wrong one finds no element.
            _writer.WriteLine($"long {name} = {wide.Code};");
            _ = statementScope.TryAdd(name, symbol with
            {
                Value = value with { Code = WideIndex.Exact(name, value.CheckedCode), Wide = wide.Named(name), IsReadBefore = true }
            });
            return new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, operand.Span, name));
        }

        if (value.Pure is null)
        {
            FlushGroup();
        }

        _writer.WriteLine($"var {name} = {value.Pure?.Code ?? value.Code};");
        _ = statementScope.TryAdd(name, _optimize
            ? symbol with { Value = new ExpressionResult(value.Type, name) { Range = value.Range, Pure = new PureValue(name) } }
            : symbol);
        return new NameExpressionSyntax(new SyntaxToken(TokenKind.Identifier, operand.Span, name));
    }

    private static bool IsStableOperand(ExpressionSyntax operand) => operand switch
    {
        NameExpressionSyntax or LiteralExpressionSyntax => true,
        MemberAccessExpressionSyntax member => IsStableOperand(member.Receiver),
        ParenthesizedExpressionSyntax parenthesized => IsStableOperand(parenthesized.Expression),
        UnaryExpressionSyntax unary => IsStableOperand(unary.Operand),
        _ => false
    };

    private bool EmitIf(HirBranch conditional, Scope scope, VelaType returnType, bool isTail, ReadOnlySpan<HirStatement> following)
    {
        if (TryEmitChoice(conditional, scope) || ((!isTail || returnType.IsSameAs(VelaType.Unit)) && TryEmitMapSum(conditional, scope)))
        {
            return false;
        }

        var condition = EmitCondition(conditional.Condition, conditional.Then, conditional.Otherwise, following, scope);
        EnsureAssignable(VelaType.Bool, condition.Type, conditional.Condition.Span);
        _writer.WriteLine($"if ({condition.Code})");
        _writer.WriteLine("{");
        _writer.Indent();
        var thenScope = new Scope(scope);
        Assume(conditional.Condition, true, thenScope);
        var thenReturns = EmitBlock(conditional.Then, thenScope, returnType, isTail);
        _writer.Unindent();
        _writer.WriteLine("}");

        if (conditional.Otherwise is null)
        {
            if (AlwaysLeaves(conditional.Then))
            {
                // Only a false condition reaches the next statement.
                Assume(conditional.Condition, false, scope);
            }

            return false;
        }

        var elseScope = new Scope(scope);
        Assume(conditional.Condition, false, elseScope);

        if (conditional.Chained && Intermediate.Region(conditional.Otherwise).Operations is [HirBranch elseIf])
        {
            // Emit a real C# `else if` chain: no extra block, scope, or nesting per branch.
            _writer.WriteLine("else");
            WriteLineDirective(elseIf.Source);
            var chainReturns = EmitIf(elseIf, elseScope, returnType, isTail, following: []);
            return isTail && thenReturns && chainReturns;
        }

        _writer.WriteLine("else");
        _writer.WriteLine("{");
        _writer.Indent();
        var elseReturns = EmitBlock(conditional.Otherwise, elseScope, returnType, isTail);
        _writer.Unindent();
        _writer.WriteLine("}");
        return isTail && thenReturns && elseReturns;
    }

    private void EmitFor(HirFor loop, Scope scope, VelaType returnType)
    {
        if (loop.Collection is RangeExpressionSyntax range)
        {
            if (loop.Syntax.IsDestructuring)
            {
                Report("VEL3032", loop.Syntax.LeftParenthesis!.Span, "A range yields one number per iteration and cannot be destructured.", "Bind one name, for example 'for i in 0..n { ... }'.");
            }

            EmitRangeFor(loop, range, scope, returnType);
            return;
        }

        var collection = EmitExpression(loop.Collection, scope);
        var elementType = GetIterationElementType(collection.Type, loop.Collection.Span);
        var loopScope = new Scope(scope);
        var element = new VariableSymbol(elementType, false);
        string entryName;
        if (loop.Syntax.DestructuringBindings is { } bindings)
        {
            if (elementType.Name != "Tuple")
            {
                Report("VEL3025", loop.Collection.Span, $"Cannot destructure elements of type '{elementType}' in a for loop.", "Destructuring needs tuple elements, such as the (key, value) entries of a HashMap or SortedMap.");
            }
            else if (elementType.TypeArguments.Count != bindings.Count)
            {
                Report("VEL3025", loop.Syntax.LeftParenthesis!.Span, $"Loop destructuring expects {bindings.Count} element(s), but each entry contains {elementType.TypeArguments.Count}.", "Use exactly one binding per tuple element, or '_' to discard one.");
            }

            entryName = "__velaEntry" + _destructuringIdentifier++.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            entryName = AddVariable(loopScope, loop.Syntax.Identifier.Text, element, loop.Syntax.Identifier.Span, BindingKind.LoopVariable, loop.Syntax.Span);
        }

        var loopStart = _writer.Length;
        if (loop.Syntax.IsDestructuring
            || (!TryStartPartLoop(collection, loop.Syntax.Identifier.Span.Start, element) && !TryStartRowLoop(collection, loop.Syntax.Identifier.Span.Start, element)))
        {
            _writer.WriteLine($"foreach (var {entryName} in {LoopSource(collection)})");
            _writer.WriteLine("{");
            _writer.Indent();
        }

        if (loop.Syntax.DestructuringBindings is { } destructured)
        {
            // Fresh bindings per iteration, matching tuple destructuring of a let statement.
            for (var index = 0; index < destructured.Count; index++)
            {
                var binding = destructured[index];
                if (binding.Text == "_")
                {
                    continue;
                }

                var bindingType = elementType.Name == "Tuple" && index < elementType.TypeArguments.Count
                    ? elementType.TypeArguments[index]
                    : VelaType.Unknown;
                var variable = AddVariable(loopScope, binding.Text, new VariableSymbol(bindingType, false), binding.Span, BindingKind.LoopVariable, loop.Syntax.Span);
                _writer.WriteLine($"{CSharpType(bindingType)} {variable} = {entryName}.Item{(index + 1).ToString(CultureInfo.InvariantCulture)};");
            }
        }

        var outerSums = EnterLoop(loop.Syntax, scope, loopScope, IterationsOver(collection.Type));
        _loopDepth++;
        try
        {
            _ = EmitBlock(loop.Body, loopScope, returnType, isTailBlock: false);
        }
        finally
        {
            _loopDepth--;
        }

        LeaveLoop(outerSums, scope);
        _writer.Unindent();
        _writer.WriteLine("}");
        if (TableLoopOver(loop, scope, element) is var (before, after))
        {
            var normalLoop = _writer.Since(loopStart);
            _writer.Truncate(loopStart);
            foreach (var line in before)
            {
                _writer.WriteLine(line);
            }

            _writer.AppendGenerated(normalLoop);
            foreach (var line in after)
            {
                _writer.WriteLine(line);
            }
        }
        else if (WholeSumOver(loop, scope, elementType, _writer.Since(loopStart)) is { } sum)
        {
            _writer.Truncate(loopStart);
            _writer.AppendGenerated(sum);
        }
    }

    /// <summary>
    /// Lowers a range loop to a plain counted C# loop with no allocation. Start, end and step are evaluated once,
    /// in that order. An exclusive range with the default step uses the JIT's preferred shape
    /// (<c>for (i = start; i &lt; end; i++)</c>), which cannot overflow because <c>i &lt; end</c>. Other ranges use the
    /// same shape when their step has a known sign and the counter has a type where passing the end does not overflow.
    /// The rest iterate an unsigned counter up to <see cref="Vela.Runtime.VelaRange.Count"/>.
    /// </summary>
    private void EmitRangeFor(HirFor loop, RangeExpressionSyntax range, Scope scope, VelaType returnType)
    {
        var start = EmitExpression(range.Start, scope);
        var end = EmitExpression(range.End, scope);
        var step = range.Step is null ? null : EmitExpression(range.Step, scope);
        RequireRangeBound(start, range.Start);
        RequireRangeBound(end, range.End);
        if (step is not null)
        {
            RequireRangeBound(step, range.Step!);
            if (step.IntConstant == 0)
            {
                Report("VEL3032", range.Step!.Span, "A range step cannot be zero.", "Use a positive step to count up or a negative step to count down.");
            }
        }

        var elementType = start.Type.IsSameAs(VelaType.Long) || end.Type.IsSameAs(VelaType.Long) || step?.Type.IsSameAs(VelaType.Long) == true
            ? VelaType.Long
            : VelaType.Int;
        var elementCSharp = CSharpType(elementType);
        var identifier = _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
        var endName = "__velaRangeEnd" + identifier;
        var loopScope = new Scope(scope);
        var loopVariable = new VariableSymbol(elementType, false);
        var variable = AddVariable(loopScope, loop.Syntax.Identifier.Text, loopVariable, loop.Syntax.Identifier.Span, BindingKind.LoopVariable, loop.Syntax.Span);

        var first = RangeOf(start);
        var last = RangeOf(end);
        var stride = step is null ? ValueRange.Of(1) : RangeOf(step);
        if (_optimize && (stride.Min > 0 || stride.Max < 0) && HasRange(start.Type) && HasRange(end.Type))
        {
            // Every value of the loop lies between the start and the end.
            loopVariable.Range = (stride.Min > 0
                ? new ValueRange(first.Min, Math.Max(first.Min, last.Max - (range.IsInclusive ? 0 : 1)))
                : new ValueRange(Math.Min(first.Max, last.Min + (range.IsInclusive ? 0 : 1)), first.Max)).Intersect(FullRange(elementType));
            if (stride.Min > 0)
            {
                // The body only runs when the start comes before the end. A bound with the name of the loop variable is another
                // variable, which the body cannot read.
                void RefineBound(ExpressionSyntax bound, TokenKind operation, ValueRange other)
                {
                    if (Unwrap(bound) is not NameExpressionSyntax name || name.Identifier.Text != loop.Syntax.Identifier.Text)
                    {
                        Refine(bound, operation, other, loopScope);
                    }
                }

                RefineBound(range.End, range.IsInclusive ? TokenKind.GreaterOrEqual : TokenKind.Greater, first);
                RefineBound(range.Start, range.IsInclusive ? TokenKind.LessOrEqual : TokenKind.Less, last);
            }
        }

        var outerSums = EnterLoop(loop.Syntax, scope, loopScope, IterationsOver(loopVariable.Range ?? FullRange(elementType)));
        var wasInBatch = _isInBatch;
        var (loopStart, bodyStart) = (0, 0);
        string? vectorStart = null;
        var header = string.Empty;
        var condition = string.Empty;
        var binding = string.Empty;
        var isLongCursor = false;
        if (step is null && !range.IsInclusive)
        {
            var cursor = "__velaRangeValue" + identifier;
            var firstName = "__velaRangeStart" + identifier;
            _writer.WriteLine($"{elementCSharp} {firstName} = {CoerceCode(elementType, start, range.Start)};");
            _writer.WriteLine($"{elementCSharp} {endName} = {CoerceCode(elementType, end, range.End)};");
            if (!_localStorage && BatchLoopText(loop, loopScope, loopVariable, identifier, firstName, endName) is { } batches)
            {
                _writer.AppendGenerated(batches);
                _isInBatch = true;
            }

            loopStart = _writer.Length;
            vectorStart = firstName;
            header = $"for ({elementCSharp} {cursor} = {firstName}; {cursor} < {endName}; {cursor}++)";
            condition = $"{firstName} < {endName}";
            _writer.WriteLine(header);
            _writer.WriteLine("{");
            _writer.Indent();
            bodyStart = _writer.Length;

            // A fresh binding per iteration, so lambdas capture the value of their own iteration.
            binding = $"{elementCSharp} {variable} = {cursor};";
            _writer.WriteLine(binding);
            WriteListsAhead(loop.Body, loop.Syntax.Identifier.Text, loopScope);
        }
        else if (_optimize && CountedLoopType(range, elementType, stride, last) is { } cursorType)
        {
            var cursor = "__velaRangeValue" + identifier;
            var firstName = "__velaRangeStart" + identifier;
            var stepName = "__velaRangeStep" + identifier;
            var cursorCSharp = CSharpType(cursorType);
            _writer.WriteLine($"{cursorCSharp} {firstName} = {CoerceCode(cursorType, start, range.Start)};");
            _writer.WriteLine($"{cursorCSharp} {endName} = {CoerceCode(cursorType, end, range.End)};");
            var advance = cursor + "++";
            if (step is not null)
            {
                _writer.WriteLine($"{cursorCSharp} {stepName} = {CoerceCode(cursorType, step, range.Step!)};");
                advance = $"{cursor} += {stepName}";
            }

            var comparison = (stride.Min > 0 ? "<" : ">") + (range.IsInclusive ? "=" : string.Empty);
            loopStart = _writer.Length;
            vectorStart = firstName;
            isLongCursor = cursorType.IsSameAs(VelaType.Long);
            header = $"for ({cursorCSharp} {cursor} = {firstName}; {cursor} {comparison} {endName}; {advance})";
            condition = $"{firstName} {comparison} {endName}";
            _writer.WriteLine(header);
            _writer.WriteLine("{");
            _writer.Indent();
            bodyStart = _writer.Length;
            binding = $"{elementCSharp} {variable} = {(cursorType.IsSameAs(elementType) ? string.Empty : "(int)")}{cursor};";
            _writer.WriteLine(binding);
        }
        else
        {
            var startName = "__velaRangeStart" + identifier;
            var stepName = "__velaRangeStep" + identifier;
            var countName = "__velaRangeCount" + identifier;
            var indexName = "__velaRangeIndex" + identifier;
            _writer.WriteLine($"long {startName} = {CoerceCode(VelaType.Long, start, range.Start)};");
            _writer.WriteLine($"long {endName} = {CoerceCode(VelaType.Long, end, range.End)};");
            _writer.WriteLine($"long {stepName} = {(step is null ? "1L" : CoerceCode(VelaType.Long, step, range.Step!))};");
            _writer.WriteLine($"ulong {countName} = VelaRange.Count({startName}, {endName}, {stepName}, {(range.IsInclusive ? "true" : "false")}, {SourceLocationCode(range)});");
            loopStart = _writer.Length;
            _writer.WriteLine($"for (ulong {indexName} = 0; {indexName} < {countName}; {indexName}++)");
            _writer.WriteLine("{");
            _writer.Indent();

            // Wrapping arithmetic is exact here: every produced value lies between start and end.
            var value = $"unchecked({startName} + (long){indexName} * {stepName})";
            _writer.WriteLine($"{elementCSharp} {variable} = {(elementType.IsSameAs(VelaType.Int) ? $"(int){value}" : value)};");
        }

        _loopDepth++;
        try
        {
            _ = EmitBlock(loop.Body, loopScope, returnType, isTailBlock: false);
        }
        finally
        {
            _loopDepth--;
            _isInBatch = wasInBatch;
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        if (_localStorage && !_diagnostics.HasErrors)
        {
            FillBeforeRange(loop, range, loopScope, identifier, loopStart, loopVariable.Range ?? FullRange(elementType), stride);
        }

        if (!_optimize || vectorStart is null || _hasShortRows || _localStorage || _diagnostics.HasErrors)
        {
            LeaveLoop(outerSums, scope);
            return;
        }

        if (TryJoinIterations(loop, range, loopScope, loopVariable, returnType, identifier, vectorStart, endName, loopStart, header, binding))
        {
            Decision(loop.Syntax, true, "Combined independent iterations");
            LeaveLoop(outerSums, scope);
            return;
        }

        if ((VectorLoopLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName, isLongCursor)
            ?? PairedSumLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName, isLongCursor)
            ?? TableLoopLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName)
            ?? WholeSumLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName)) is { } lines)
        {
            Decision(loop.Syntax, true, "Generated a vector, table or reduction fast path with scalar fallback");
            InsertBefore(loopStart, lines);
            LeaveLoop(outerSums, scope);
            return;
        }

        // Nobody knows how many iterations this loop has, so the first ones have the tests of the normal one.
        var canEndEarly = CanEndEarly(loop);
        var linear = canEndEarly && !CanRepeatFirst(loop.Body) ? null
            : LinearForOf(loop, range, loopScope, loopVariable, identifier, vectorStart, endName, stride, step is null ? 1 : step.IntConstant);
        if (range.Step is null && KeptLoopText(loop, loopScope, returnType, identifier, vectorStart, condition, header, binding, loopVariable, linear: null) is { } keptLoop)
        {
            Decision(loop.Syntax, true, "Reused elements across iterations");
            var normalLoop = _writer.Since(loopStart);
            _writer.Truncate(loopStart);
            foreach (var line in RowLoopLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName, isLongCursor)
                ?? ChoiceLoopLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName) ?? [])
            {
                _writer.WriteLine(line);
            }

            if (linear is not null && !canEndEarly
                && KeptLoopText(loop, loopScope, returnType, identifier, vectorStart, condition, header, binding, loopVariable, linear) is { } testedLoop)
            {
                _writer.AppendGenerated(testedLoop);
                _writer.WriteLine("else");
            }

            _writer.AppendGenerated(keptLoop);
            _writer.WriteLine("else");
            _writer.WriteLine("{");
            _writer.AppendGenerated(normalLoop);
            _writer.WriteLine("}");
        }
        else if (ChoiceLoopLines(loop, range, loopScope, loopVariable, identifier, vectorStart, endName) is { } choices)
        {
            // Nothing in this loop ends it, so the tests of its indexes go right before the iterations that the blocks leave.
            if (linear is not null && LinearForText(loop, range, linear, loopScope, loopVariable, returnType) is { } linearLoop)
            {
                TestIndexesOnce(linear, linearLoop);
            }

            InsertBefore(loopStart, choices);
        }
        else if (TwinLoopText(loop, range, loopScope, loopVariable, returnType, identifier, vectorStart, endName, isLongCursor) is { } twinLoop)
        {
            Decision(loop.Syntax, true, "Paired independent loops");
            var normalLoop = _writer.Since(loopStart);
            _writer.Truncate(loopStart);
            _writer.AppendGenerated(twinLoop);
            _writer.AppendGenerated(normalLoop);
        }
        else if (linear is not null && (!canEndEarly || IsWorthwhile(linear, loop.Body))
            && LinearForText(loop, range, linear, loopScope, loopVariable, returnType) is { } linearLoop)
        {
            if (canEndEarly)
            {
                Decision(loop.Syntax, true, "Checked the indexes once");
                var cursor = $"{(isLongCursor ? "long" : elementCSharp)} __velaRangeValue{identifier} = {vectorStart};";
                var advance = step is null ? $"{vectorStart}++;" : $"{vectorStart} += __velaRangeStep{identifier};";
                WriteFirstIterations(condition, linear, linearLoop, loopStart, bodyStart, (cursor, advance));
            }
            else
            {
                TestIndexesOnce(linear, linearLoop);
            }
        }
        else
        {
            Decision(loop.Syntax, false, "No independent vector, table or reduction pattern proven for this range");
        }

        LeaveLoop(outerSums, scope);

        void TestIndexesOnce(LinearLoop indexes, string text)
        {
            Decision(loop.Syntax, true, "Checked the indexes once");
            var normalLoop = _writer.Since(loopStart);
            _writer.Truncate(loopStart);
            WriteTestedLoop(indexes, text, normalLoop);
        }
    }

    /// <summary>Writes some lines before a loop that is already written.</summary>
    private void InsertBefore(int loopStart, List<string> lines)
    {
        var normalLoop = _writer.Since(loopStart);
        _writer.Truncate(loopStart);
        foreach (var line in lines)
        {
            _writer.WriteLine(line);
        }

        _writer.WriteLine();
        _writer.AppendGenerated(normalLoop);
    }

    /// <summary>Chooses the type of the counter of a loop, or null when advancing past the end could overflow a Long.</summary>
    private static VelaType? CountedLoopType(RangeExpressionSyntax range, VelaType elementType, ValueRange stride, ValueRange last)
    {
        if (stride.Min <= 0 && stride.Max >= 0)
        {
            return null;
        }

        var overshoot = stride.Min > 0
            ? ValueRange.Apply(TokenKind.Plus, ValueRange.Of(last.Max), ValueRange.Of(range.IsInclusive ? stride.Max : stride.Max - 1))
            : ValueRange.Apply(TokenKind.Plus, ValueRange.Of(last.Min), ValueRange.Of(range.IsInclusive ? stride.Min : stride.Min + 1));
        return overshoot is not { } reached ? null
            : elementType.IsSameAs(VelaType.Int) && reached.IsInside(ValueRange.Int) ? VelaType.Int
            : VelaType.Long;
    }

    private void RequireRangeBound(ExpressionResult value, SyntaxNode source)
    {
        if (!value.Type.IsUnknown && !value.Type.IsSameAs(VelaType.Int) && !value.Type.IsSameAs(VelaType.Long))
        {
            Report("VEL3032", source.Span, $"Range bounds and steps must be Int or Long, but found {value.Type}.", "Convert the value with Int(...) or Long(...).");
        }
    }

    private void EmitWhile(HirWhile loop, Scope scope, VelaType returnType)
    {
        var known = MayHaveLinearIndexes(loop) && CanRepeatFirst(loop.Body) ? RangesOfAssigned(loop.Syntax, scope) : null;
        var start = _writer.Length;
        var (condition, bodyStart, choices) = WriteWhile(loop, scope, returnType);
        if (known is not null && LinearWhileText(loop, scope, returnType, known) is var (linear, linearLoop))
        {
            Decision(loop.Syntax, true, "Checked the indexes once");
            WriteFirstIterations(condition, linear, linearLoop, start, bodyStart);
        }

        if (choices is not null)
        {
            InsertBefore(start, choices);
        }
    }

    /// <summary>
    /// Writes a <c>while</c> loop, and returns its condition, where its body starts, and the lines that do its first iterations
    /// in blocks, if it has them. Those go before everything else that the loop needs.
    /// </summary>
    private (string Condition, int BodyStart, List<string>? Choices) WriteWhile(HirWhile loop, Scope scope, VelaType returnType)
    {
        var outerSums = EnterLoop(loop.Syntax, scope, scope, iterations: null);

        // Each version of the loop has its own searches, so it has its own scope for the values that they find.
        var loopScope = new Scope(scope);
        var condition = EmitCondition(loop.Condition, loop.Body, whenFalse: null, following: [], loopScope);
        EnsureAssignable(VelaType.Bool, condition.Type, loop.Condition.Span);
        var loopStart = _writer.Length;
        _writer.WriteLine($"while ({condition.Code})");
        _writer.WriteLine("{");
        _writer.Indent();
        var bodyStart = _writer.Length;
        var bodyScope = new Scope(loopScope);
        Assume(loop.Condition, true, bodyScope);
        WriteListsAhead(loop.Body, cursor: null, bodyScope);
        _loopDepth++;
        try
        {
            _ = EmitBlock(loop.Body, bodyScope, returnType, isTailBlock: false);
        }
        finally
        {
            _loopDepth--;
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        var choices = ChoiceWhileLines(loop, scope);
        LeaveLoop(outerSums, scope);
        if (_localStorage && !_diagnostics.HasErrors)
        {
            FillBeforeWhile(loop, scope, bodyScope, loopStart);
        }

        return (condition.Code, bodyStart, choices);
    }

    private bool EmitLoopControl(SyntaxToken keyword, string emittedKeyword)
    {
        if (_loopDepth == 0)
        {
            Report("VEL3015", keyword.Span, $"'{emittedKeyword}' is only valid inside a loop.", "Place it inside a while or for block.");
        }

        _writer.WriteLine(emittedKeyword + ";");
        return true;
    }

    private bool EmitSwitch(HirSelect selection, Scope scope, VelaType returnType, bool isTail)
    {
        var subject = EmitExpression(selection.Expression, scope);
        var enumSymbol = EnumOf(subject.Type);
        var isEnum = enumSymbol is not null;
        if (isEnum && enumSymbol!.IsAlgebraic)
        {
            Report("VEL3024", selection.Expression.Span, $"Switch does not support '{subject.Type}' because its variants carry data.", "Use match, which can bind the variant fields.");
        }

        if (!isEnum && subject.Type.Name is not "Int" and not "UInt" and not "Long" and not "Bool" and not "Text")
        {
            Report("VEL3006", selection.Expression.Span, $"Switch does not support values of type '{subject.Type}'.", "Use Int, UInt, Long, Bool, Text, or an enum.");
        }

        var subjectName = "__velaSwitch" + _switchIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"var {subjectName} = {subject.Code};");
        var seenCases = new HashSet<string>(StringComparer.Ordinal);
        var hasCase = false;
        var everyCaseReturns = true;
        foreach (var switchCase in selection.Cases)
        {
            string? memberName = null;
            ExpressionResult value;
            if (isEnum && switchCase.Value is MemberAccessExpressionSyntax member && IsCaseQualifier(member.Receiver, enumSymbol!, out var enumName))
            {
                memberName = member.Member.Text;
                value = EmitCaseMember(member, enumName, enumSymbol!);
            }
            else
            {
                value = EmitExpression(switchCase.Value, scope);
            }

            if (!isEnum && !value.IsConstant)
            {
                Report("VEL3006", switchCase.Value.Span, "Switch case values must be constants.", "Use an Int, UInt, Long, Bool, or Text literal or const.");
            }

            if (isEnum && switchCase.Value is not MemberAccessExpressionSyntax)
            {
                Report("VEL3006", switchCase.Value.Span, $"Switch cases for enum '{subject.Type}' must use a qualified enum member.", $"Use '{subject.Type}.Member'.");
            }

            if (!subject.Type.IsSameAs(value.Type))
            {
                if (subject.Type.IsNumeric && value.Type.IsNumeric)
                {
                    value = new ExpressionResult(subject.Type, CoerceNumeric(subject.Type, value, switchCase.Value));
                }
                else
                {
                    Report("VEL3002", switchCase.Value.Span, $"Switch case type '{value.Type}' does not match subject type '{subject.Type}'.");
                }
            }

            if (!seenCases.Add(memberName ?? "value|" + CaseKey(value)))
            {
                Report("VEL3000", switchCase.Value.Span, "Duplicate switch case value.", "Keep each case value unique.");
            }

            _writer.WriteLine(hasCase ? $"else if ({subjectName} == {value.Code})" : $"if ({subjectName} == {value.Code})");
            _writer.WriteLine("{");
            _writer.Indent();
            var caseReturns = EmitBlock(switchCase.Body, scope, returnType, isTailBlock: isTail);
            _writer.Unindent();
            _writer.WriteLine("}");
            hasCase = true;
            everyCaseReturns &= caseReturns;
        }

        var isExhaustiveEnum = isEnum && enumSymbol!.Syntax.Members.All(member => seenCases.Contains(member.Identifier.Text));
        var defaultReturns = false;
        if (selection.Fallback is not null)
        {
            _writer.WriteLine(hasCase ? "else" : "if (true)");
            _writer.WriteLine("{");
            _writer.Indent();
            defaultReturns = EmitBlock(selection.Fallback, scope, returnType, isTailBlock: isTail);
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        if (isEnum && selection.Fallback is null && !isExhaustiveEnum)
        {
            var missing = enumSymbol!.Syntax.Members
                .Where(member => !seenCases.Contains(member.Identifier.Text))
                .Select(member => member.Identifier.Text)
                .ToArray();
            Report("VEL3016", selection.Source.Span, $"Switch over enum '{subject.Type}' is not exhaustive; missing: {string.Join(", ", missing)}.", "Handle every enum member or add a default block.");
        }

        if (isExhaustiveEnum && selection.Fallback is null)
        {
            _writer.WriteLine("else");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine("throw new InvalidOperationException(\"Unreachable exhaustive Vela enum switch.\");");
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        return isTail && everyCaseReturns && (defaultReturns || isExhaustiveEnum);
    }

    private bool EmitMatch(MatchStatementSyntax match, Scope scope, VelaType returnType, bool isTail)
    {
        var subject = EmitExpression(match.Expression, scope);
        var isOption = subject.Type.Name == "Option" && subject.Type.TypeArguments.Count == 1;
        var isResult = subject.Type.Name == "Result" && subject.Type.TypeArguments.Count == 2;
        var enumSymbol = EnumOf(subject.Type);
        var isEnum = enumSymbol is not null;
        var isLiteralType = subject.Type.Name is "Int" or "UInt" or "Long" or "Bool" or "Text";
        if (!isOption && !isResult && !isEnum && !isLiteralType)
        {
            Report("VEL3024", match.Expression.Span, $"Match does not support values of type '{subject.Type}'.", "Use an enum, Option, Result, Int, UInt, Long, Bool, or Text value.");
        }

        var subjectName = "__velaMatch" + _switchIdentifier++.ToString(CultureInfo.InvariantCulture);
        _writer.WriteLine($"var {subjectName} = {subject.Code};");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hasCase = false;
        var isExhaustive = false;
        var everyCaseReturns = match.Cases.Count > 0;
        var outerBindingScope = _bindingScope;
        foreach (var matchCase in match.Cases)
        {
            // Pattern bindings are visible in their case only.
            _bindingScope = matchCase.Span;
            var caseScope = new Scope(scope);
            string condition;
            switch (matchCase.Pattern)
            {
                case VariantMatchPatternSyntax variant when isEnum && enumSymbol!.IsAlgebraic:
                    condition = BindAlgebraicPattern(variant.Qualifier, variant.Variant, variant, enumSymbol, subjectName, caseScope, seen, variant.ModuleQualifier);
                    break;
                case ValueMatchPatternSyntax { Value: MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax or MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax } } unitVariant }
                    when isEnum && enumSymbol!.IsAlgebraic:
                    condition = BindUnitVariant(unitVariant, enumSymbol, subjectName, caseScope, seen);
                    break;
                case var bareUnit when isEnum && enumSymbol!.IsAlgebraic && IsBareEnumMember(bareUnit, enumSymbol, out var unitVariantName):
                    condition = BindAlgebraicPattern(null, unitVariantName, null, enumSymbol, subjectName, caseScope, seen);
                    break;
                case var bareMember when isEnum && IsBareEnumMember(bareMember, enumSymbol, out var memberName):
                    condition = $"{subjectName} == {BindBareEnumMember(memberName, enumSymbol!, seen)}";
                    break;
                case ValueMatchPatternSyntax { Value: MemberAccessExpressionSyntax member } when isEnum && IsCaseQualifier(member.Receiver, enumSymbol!, out var enumName):
                    condition = $"{subjectName} == {BindEnumMember(member, enumName, enumSymbol!, seen)}";
                    break;
                case VariantMatchPatternSyntax variant:
                    condition = BindVariantPattern(variant, subject.Type, subjectName, isOption, isResult, caseScope, seen);
                    break;
                case ValueMatchPatternSyntax valuePattern:
                    if (isOption || isResult)
                    {
                        Report("VEL3024", valuePattern.Span, $"Type '{subject.Type}' requires variant patterns.", isOption ? "Use Some(value) or None." : "Use Ok(value) or Err(error).");
                    }

                    var value = EmitExpression(valuePattern.Value, scope);
                    if (isEnum && valuePattern.Value is not MemberAccessExpressionSyntax)
                    {
                        Report("VEL3024", valuePattern.Span, $"'{DescribeSource(valuePattern)}' is not a member of enum '{subject.Type}'.", $"Use a member name such as '{FirstMemberName(enumSymbol!)}' or '{subject.Type}.{FirstMemberName(enumSymbol!)}'.");
                    }
                    else if (!isEnum && !value.IsConstant)
                    {
                        Report("VEL3024", valuePattern.Span, "Primitive match cases must be constants.", "Use a literal or const value, or add a default block.");
                    }

                    EnsureAssignable(subject.Type, value.Type, valuePattern.Span);
                    var key = "value|" + CaseKey(value);
                    if (!seen.Add(key))
                    {
                        Report("VEL3024", valuePattern.Span, "Duplicate match pattern.", "Keep each match pattern unique.");
                    }

                    condition = $"{subjectName} == {CoerceCode(subject.Type, value, valuePattern)}";
                    break;
                default:
                    Report("VEL3024", matchCase.Pattern.Span, "Unsupported match pattern.");
                    condition = "false";
                    break;
            }

            isExhaustive = ReferenceEquals(matchCase, match.Cases[^1]) && IsExhaustiveMatch(subject.Type, isOption, isResult, enumSymbol, seen);
            _writer.WriteLine((hasCase, isExhaustive && match.DefaultClause is null && IsLastCaseCertain(enumSymbol)) switch
            {
                (false, false) => $"if ({condition})",
                (false, true) => "if (true)",
                (true, false) => $"else if ({condition})",
                (true, true) => "else"
            });
            _writer.WriteLine("{");
            _writer.Indent();
            everyCaseReturns &= EmitBlock(matchCase.Body, caseScope, returnType, isTailBlock: isTail);
            _writer.Unindent();
            _writer.WriteLine("}");
            hasCase = true;
        }

        _bindingScope = outerBindingScope;

        var defaultReturns = false;
        if (match.DefaultClause is not null)
        {
            if (isExhaustive && !subject.Type.IsSameAs(VelaType.Bool))
            {
                Report("VEL3024", match.DefaultClause.Span, "The default block is unreachable because all variants are already matched.", "Remove the default block or one of the exhaustive cases.");
            }

            _writer.WriteLine(hasCase ? "else" : "if (true)");
            _writer.WriteLine("{");
            _writer.Indent();
            defaultReturns = EmitBlock(match.DefaultClause.Body, scope, returnType, isTailBlock: isTail);
            _writer.Unindent();
            _writer.WriteLine("}");
        }
        else if (!isExhaustive)
        {
            var missing = GetMissingMatchPatterns(subject.Type, enumSymbol, seen);
            Report("VEL3024", match.Span, $"Match over '{subject.Type}' is not exhaustive; missing: {string.Join(", ", missing)}.", "Handle every variant/member or add a default block.");
        }
        else if (!IsLastCaseCertain(enumSymbol))
        {
            _writer.WriteLine("else");
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine("throw new InvalidOperationException(\"Unreachable exhaustive Vela match.\");");
            _writer.Unindent();
            _writer.WriteLine("}");
        }

        return isTail && everyCaseReturns && (defaultReturns || isExhaustive);
    }

    private string BindVariantPattern(
        VariantMatchPatternSyntax pattern,
        VelaType subjectType,
        string subjectName,
        bool isOption,
        bool isResult,
        Scope caseScope,
        HashSet<string> seen)
    {
        var variant = pattern.Variant.Text;
        var expectedBinding = variant is "Some" or "Ok" or "Err";
        var valid = isOption && variant is "Some" or "None"
            || isResult && variant is "Ok" or "Err";
        if (!valid)
        {
            Report("VEL3024", pattern.Variant.Span, $"Variant '{variant}' is not valid for '{subjectType}'.", isOption ? "Use Some(value) or None." : isResult ? "Use Ok(value) or Err(error)." : "Use a literal or qualified enum member pattern.");
        }

        if (expectedBinding && pattern.Binding is null)
        {
            Report("VEL3024", pattern.Span, $"Variant '{variant}' requires exactly one binding.", $"Use '{variant}(value)'.");
        }
        else if (!expectedBinding && pattern.Binding is not null)
        {
            Report("VEL3024", pattern.Binding.Span, $"Variant '{variant}' does not carry a value.", $"Use '{variant}' without parentheses.");
        }

        if (!seen.Add("variant|" + variant))
        {
            Report("VEL3024", pattern.Span, $"Duplicate match pattern '{variant}'.", "Keep each variant pattern unique.");
        }

        if (pattern.Binding is not null && pattern.Binding.Text != "_" && valid && expectedBinding)
        {
            var bindingType = variant switch
            {
                "Some" or "Ok" => subjectType.TypeArguments[0],
                "Err" => subjectType.TypeArguments[1],
                _ => VelaType.Unknown
            };
            var bindingCode = variant == "Err" ? $"{subjectName}.Error" : $"{subjectName}.Value";
            AddVariable(caseScope, pattern.Binding.Text, new VariableSymbol(bindingType, false, bindingCode), pattern.Binding.Span, BindingKind.PatternVariable);
        }

        return variant switch
        {
            "Some" => $"{subjectName}.HasValue",
            "None" => $"{subjectName}.IsNone",
            "Ok" => $"{subjectName}.IsSuccess",
            "Err" => $"{subjectName}.IsFailure",
            _ => "false"
        };
    }

    /// <summary>
    /// Validates a pattern on an algebraic enum and binds its fields to <c>subject.slot</c> reads. A pattern
    /// without a field list (<paramref name="pattern"/> is null or has no parentheses) only tests the variant.
    /// Returns the C# condition that tests the variant's tag.
    /// </summary>
    private string BindAlgebraicPattern(
        SyntaxToken? qualifier,
        SyntaxToken variantName,
        VariantMatchPatternSyntax? pattern,
        EnumSymbol symbol,
        string subjectName,
        Scope caseScope,
        HashSet<string> seen,
        SyntaxToken? moduleQualifier = null)
    {
        // The subject already says which enum this is, so its plain name is enough even when several modules share it.
        var enumName = symbol.Syntax.Identifier.Text;
        if (qualifier is not null)
        {
            if (string.Equals(qualifier.Text, enumName, StringComparison.Ordinal)
                && (moduleQualifier is null || _modules.ResolveAlias(moduleQualifier) is { } module && _modules.TypeKey(module, qualifier) == symbol.Key))
            {
                ReferenceType(qualifier, symbol.Key);
            }
            else
            {
                Report("VEL3024", qualifier.Span, $"Pattern qualifier '{qualifier.Text}' does not match enum '{enumName}'.", $"Use '{enumName}.{variantName.Text}' or the unqualified variant name.");
            }
        }

        ReferenceMember(variantName, symbol.Key);
        var layout = GetAlgebraicLayout(symbol);
        if (!layout.Variants.TryGetValue(variantName.Text, out var variant))
        {
            Report("VEL3024", variantName.Span, $"Enum '{enumName}' has no variant '{variantName.Text}'.", "Use one of the declared variants.");
            return "false";
        }

        if (!seen.Add(variantName.Text))
        {
            Report("VEL3024", variantName.Span, $"Duplicate match pattern '{variantName.Text}'.", "Keep each variant pattern unique.");
        }

        if (pattern?.LeftParenthesis is not null)
        {
            if (pattern.Bindings.Count != variant.Fields.Count)
            {
                Report("VEL3024", pattern.Span, $"Variant '{enumName}.{variantName.Text}' has {variant.Fields.Count} field(s), but the pattern binds {pattern.Bindings.Count}.", "Bind every field in order, using '_' for the fields you do not need.");
            }

            for (var index = 0; index < Math.Min(pattern.Bindings.Count, variant.Fields.Count); index++)
            {
                var binding = pattern.Bindings[index];
                if (binding.Text != "_")
                {
                    AddVariable(caseScope, binding.Text, new VariableSymbol(variant.FieldTypes[index], false, $"{subjectName}.{variant.SlotNames[index]}"), binding.Span, BindingKind.PatternVariable);
                }
            }
        }

        return $"{subjectName}.__velaCase == {VariantTagCode(symbol, variantName.Text)}";
    }

    /// <summary>Binds <c>Enum.Variant</c> or <c>alias.Enum.Variant</c>, written without a field list.</summary>
    private string BindUnitVariant(MemberAccessExpressionSyntax pattern, EnumSymbol symbol, string subjectName, Scope caseScope, HashSet<string> seen) =>
        pattern.Receiver is MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax module } qualified
            ? BindAlgebraicPattern(qualified.Member, pattern.Member, null, symbol, subjectName, caseScope, seen, module.Identifier)
            : BindAlgebraicPattern(((NameExpressionSyntax)pattern.Receiver).Identifier, pattern.Member, null, symbol, subjectName, caseScope, seen);

    /// <summary>
    /// A bare member name in a match over an enum names that member (<c>case Empty</c>), like the unqualified data
    /// variants <c>case Circle(r)</c>. A member name takes precedence over a constant with the same name.
    /// </summary>
    private static bool IsBareEnumMember(MatchPatternSyntax pattern, EnumSymbol? symbol, [NotNullWhen(true)] out SyntaxToken? member)
    {
        if (symbol is not null && pattern is ValueMatchPatternSyntax { Value: NameExpressionSyntax name })
        {
            foreach (var candidate in symbol.Syntax.Members)
            {
                if (string.Equals(candidate.Identifier.Text, name.Identifier.Text, StringComparison.Ordinal))
                {
                    member = name.Identifier;
                    return true;
                }
            }
        }

        member = null;
        return false;
    }

    /// <summary>Binds <c>case Member</c> over a plain enum to the same constant the qualified form produces.</summary>
    private string BindBareEnumMember(SyntaxToken member, EnumSymbol symbol, HashSet<string> seen)
    {
        ReferenceMember(member, symbol.Key);
        foreach (var candidate in symbol.Syntax.Members)
        {
            if (string.Equals(candidate.Identifier.Text, member.Text, StringComparison.Ordinal))
            {
                ReportAttributeUse(candidate.Attributes ?? [], member.Span, $"enum member '{symbol.DisplayName}.{member.Text}'");
                break;
            }
        }

        AddCaseMember(member, member.Span, seen);
        return EnumMemberCode(symbol, member.Text);
    }

    /// <summary>Binds <c>case Enum.Member</c> or <c>case alias.Enum.Member</c> over a plain enum.</summary>
    private string BindEnumMember(MemberAccessExpressionSyntax pattern, SyntaxToken enumName, EnumSymbol symbol, HashSet<string> seen)
    {
        AddCaseMember(pattern.Member, pattern.Span, seen);
        return EmitCaseMember(pattern, enumName, symbol).Code;
    }

    /// <summary>Emits the member that a case names, and records its type like the one of any other expression.</summary>
    private ExpressionResult EmitCaseMember(MemberAccessExpressionSyntax member, SyntaxToken enumName, EnumSymbol symbol)
    {
        var value = EmitEnumMember(member, enumName, symbol);
        Intermediate.Instruction(member).Type = value.Type;
        return value;
    }

    /// <summary>Records the member that a case names. Any other value has a prefix in <paramref name="seen"/>, so it never counts as a member.</summary>
    private void AddCaseMember(SyntaxToken member, TextSpan pattern, HashSet<string> seen)
    {
        if (!seen.Add(member.Text))
        {
            Report("VEL3024", pattern, "Duplicate match pattern.", "Keep each match pattern unique.");
        }
    }

    private static string FirstMemberName(EnumSymbol symbol) =>
        symbol.Syntax.Members.Count == 0 ? "Member" : symbol.Syntax.Members[0].Identifier.Text;

    private static bool IsExhaustiveMatch(VelaType subjectType, bool isOption, bool isResult, EnumSymbol? enumSymbol, HashSet<string> seen) =>
        isOption && seen.Contains("variant|Some") && seen.Contains("variant|None")
        || subjectType.IsSameAs(VelaType.Bool) && seen.Contains("value|true") && seen.Contains("value|false")
        || isResult && seen.Contains("variant|Ok") && seen.Contains("variant|Err")
        || enumSymbol is not null && enumSymbol.Syntax.Members.All(member => seen.Contains(member.Identifier.Text));

    /// <summary>
    /// Whether the last case of an exhaustive match takes every value that the others leave, without a test. A value of an
    /// enum is always one of its members: its default value is the first one, and an enum has at least one (P009). Nothing
    /// converts a number to an enum, native functions, NuGet packages and SQL columns cannot return one, and the
    /// readers of JSON, GraphQL and gRPC only make a member that they found. A new way to make a value of an enum has to
    /// reject the ones that are not a member too. Each of the other cases also has to test its own member, so its C# name is
    /// one that nothing hides (<see cref="EnumMemberCode"/>). <c>Bool</c>, <c>Option</c> and <c>Result</c> keep the test: .NET
    /// sees that one state excludes the other and removes it, and orders the blocks of nested matches better with it.
    /// Without optimizations the generated program keeps the test and its failure for enums too, and so does a function that
    /// has to remain a call (<see cref="StaysCall"/>).
    /// </summary>
    private bool IsLastCaseCertain(EnumSymbol? enumSymbol) => _optimize && enumSymbol is not null && !_staysCall;

    /// <summary>
    /// Lowers a match expression to a C# switch expression, which evaluates the subject once and allocates
    /// nothing. Literal and enum cases become constant patterns (so the C# compiler can build jump tables),
    /// variants become property patterns that bind the payload, and the last arm of a verified-exhaustive match
    /// takes every value that is left (see <see cref="IsLastCaseCertain"/>).
    /// </summary>
    private ExpressionResult EmitMatchExpression(MatchExpressionSyntax match, Scope scope, VelaType? expected)
    {
        var subject = EmitExpression(match.Subject, scope);
        var isOption = subject.Type.IsOptional;
        var isResult = subject.Type.Name == "Result" && subject.Type.TypeArguments.Count == 2;
        var enumSymbol = EnumOf(subject.Type);
        var isEnum = enumSymbol is not null;
        if (!isOption && !isResult && !isEnum && subject.Type.Name is not ("Int" or "UInt" or "Long" or "Bool" or "Text") && !subject.Type.IsUnknown)
        {
            Report("VEL3024", match.Subject.Span, $"Match does not support values of type '{subject.Type}'.", "Use an enum, Option, Result, Int, UInt, Long, Bool, or Text value.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var patterns = new List<(string Test, string? Name)>(match.Arms.Count);
        var values = new List<(ExpressionResult Value, ExpressionSyntax Syntax)>(match.Arms.Count);
        var hasDefault = false;
        var outerBindingScope = _bindingScope;
        foreach (var arm in match.Arms)
        {
            if (hasDefault)
            {
                Report("VEL3024", arm.Span, "A match arm cannot follow the default arm.", "Move the default arm to the end.");
            }

            _bindingScope = arm.Span;
            var armScope = new Scope(scope);
            switch (arm.Pattern)
            {
                case null:
                    hasDefault = true;
                    patterns.Add(("_", null));
                    break;
                case VariantMatchPatternSyntax variant when isEnum && enumSymbol!.IsAlgebraic:
                    var armName = "__velaArm" + _armIdentifier++.ToString(CultureInfo.InvariantCulture);
                    _ = BindAlgebraicPattern(variant.Qualifier, variant.Variant, variant, enumSymbol, armName, armScope, seen, variant.ModuleQualifier);
                    patterns.Add(($"{{ __velaCase: {VariantTagCode(enumSymbol, variant.Variant.Text)} }}", armName));
                    break;
                case ValueMatchPatternSyntax { Value: MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax or MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax } } unitVariant }
                    when isEnum && enumSymbol!.IsAlgebraic:
                    _ = BindUnitVariant(unitVariant, enumSymbol, "__velaUnused", armScope, seen);
                    patterns.Add(($"{{ __velaCase: {VariantTagCode(enumSymbol, unitVariant.Member.Text)} }}", null));
                    break;
                case var bareUnit when isEnum && enumSymbol!.IsAlgebraic && IsBareEnumMember(bareUnit, enumSymbol, out var unitVariantName):
                    _ = BindAlgebraicPattern(null, unitVariantName, null, enumSymbol, "__velaUnused", armScope, seen);
                    patterns.Add(($"{{ __velaCase: {VariantTagCode(enumSymbol, unitVariantName.Text)} }}", null));
                    break;
                case var bareMember when isEnum && IsBareEnumMember(bareMember, enumSymbol, out var memberName):
                    patterns.Add((BindBareEnumMember(memberName, enumSymbol!, seen), null));
                    break;
                case ValueMatchPatternSyntax { Value: MemberAccessExpressionSyntax member } when isEnum && IsCaseQualifier(member.Receiver, enumSymbol!, out var enumName):
                    patterns.Add((BindEnumMember(member, enumName, enumSymbol!, seen), null));
                    break;
                case VariantMatchPatternSyntax variant:
                    var designation = "__velaArm" + _armIdentifier++.ToString(CultureInfo.InvariantCulture);
                    _ = BindVariantPattern(variant, subject.Type, designation, isOption, isResult, armScope, seen);
                    patterns.Add(variant.Variant.Text switch
                    {
                        "Some" => ("{ HasValue: true }", designation),
                        "None" => ("{ IsNone: true }", null),
                        "Ok" => ("{ IsSuccess: true }", designation),
                        "Err" => ("{ IsFailure: true }", designation),
                        _ => ($"var {designation} when false", null)
                    });
                    break;
                case ValueMatchPatternSyntax valuePattern:
                    if (isOption || isResult)
                    {
                        Report("VEL3024", valuePattern.Span, $"Type '{subject.Type}' requires variant patterns.", isOption ? "Use Some(value) or None." : "Use Ok(value) or Err(error).");
                    }

                    var value = EmitExpression(valuePattern.Value, scope);
                    if (isEnum && valuePattern.Value is not MemberAccessExpressionSyntax)
                    {
                        Report("VEL3024", valuePattern.Span, $"'{DescribeSource(valuePattern)}' is not a member of enum '{subject.Type}'.", $"Use a member name such as '{FirstMemberName(enumSymbol!)}' or '{subject.Type}.{FirstMemberName(enumSymbol!)}'.");
                    }
                    else if (!isEnum && !value.IsConstant)
                    {
                        Report("VEL3024", valuePattern.Span, "Primitive match cases must be constants.", "Use a literal or a const, or add a default arm.");
                    }

                    EnsureAssignable(subject.Type, value.Type, valuePattern.Span);
                    if (!seen.Add("value|" + CaseKey(value)))
                    {
                        Report("VEL3024", valuePattern.Span, "Duplicate match pattern.", "Keep each match pattern unique.");
                    }

                    patterns.Add((CoerceCode(subject.Type, value, valuePattern), null));
                    break;
            }

            values.Add((EmitExpression(arm.Value, armScope, expected), arm.Value));
        }

        _bindingScope = outerBindingScope;

        var isExhaustive = IsExhaustiveMatch(subject.Type, isOption, isResult, enumSymbol, seen);
        if (hasDefault && isExhaustive)
        {
            Report("VEL3024", match.Span, "The default arm is unreachable because all variants are already matched.", "Remove the default arm or one of the exhaustive cases.");
        }
        else if (!hasDefault && !isExhaustive)
        {
            var missing = GetMissingMatchPatterns(subject.Type, enumSymbol, seen);
            Report("VEL3024", match.Span, $"Match over '{subject.Type}' is not exhaustive; missing: {string.Join(", ", missing)}.", "Handle every variant/member or add a default arm.");
        }

        var resultType = UnifyValueTypes(values, expected);
        var code = new StringBuilder("((").Append(subject.Code).Append(") switch { ");
        var isLastCertain = !hasDefault && isExhaustive && IsLastCaseCertain(enumSymbol);
        foreach (var (index, (test, name)) in patterns.Index())
        {
            var isCertain = isLastCertain && index == patterns.Count - 1;
            code.Append((isCertain, name) switch
            {
                (false, null) => test,
                (false, _) => $"{test} {name}",
                (true, null) => "_",
                (true, _) => $"var {name}"
            }).Append(" => ").Append(BranchCode(resultType, values[index].Value, values[index].Syntax)).Append(", ");
        }

        // C# knows that 'true' and 'false' are every case, and rejects another one.
        if (!hasDefault && !isLastCertain && !subject.Type.IsSameAs(VelaType.Bool))
        {
            code.Append("_ => throw new InvalidOperationException(\"Unreachable exhaustive Vela match.\"), ");
        }

        code.Append("})");
        return new ExpressionResult(resultType, code.ToString());
    }

    /// <summary>Lowers an if expression to a C# conditional expression; else-if chains nest.</summary>
    private ExpressionResult EmitIfExpression(MirValue instruction, Scope scope, VelaType? expected)
    {
        var conditional = (IfExpressionSyntax)instruction.Source;
        var condition = EmitExpression(instruction.Inputs[0], scope);
        EnsureAssignable(VelaType.Bool, condition.Type, conditional.Condition.Span);
        var trueScope = new Scope(scope);
        Assume(conditional.Condition, true, trueScope);
        var whenTrue = EmitExpression(instruction.Inputs[1], trueScope, expected);
        var falseScope = new Scope(scope);
        Assume(conditional.Condition, false, falseScope);
        var whenFalse = EmitExpression(instruction.Inputs[2], falseScope, expected);
        var type = UnifyValueTypes([(whenTrue, conditional.WhenTrue), (whenFalse, conditional.WhenFalse)], expected);
        return new ExpressionResult(
            type,
            $"({condition.Code} ? {BranchCode(type, whenTrue, conditional.WhenTrue)} : {BranchCode(type, whenFalse, conditional.WhenFalse)})",
            IsConstant: condition.IsConstant && whenTrue.IsConstant && whenFalse.IsConstant)
        {
            TextLength = Math.Max(whenTrue.TextLength, whenFalse.TextLength),
            Range = _optimize && HasRange(type) && HasRange(whenTrue.Type) && HasRange(whenFalse.Type) ? RangeOf(whenTrue).Union(RangeOf(whenFalse)) : null
        };
    }

    /// <summary>
    /// Picks the type every branch converts to: the one that the place of the expression asks for when all of them do.
    /// Otherwise numeric branches widen to their common numeric type, nil branches adopt the optional type of the
    /// others, and anything else must match the first branch.
    /// </summary>
    private VelaType UnifyValueTypes(IReadOnlyList<(ExpressionResult Value, ExpressionSyntax Syntax)> branches, VelaType? expected)
    {
        if (expected is { IsUnknown: false } && branches.All(branch => !branch.Value.Type.IsSameAs(VelaType.Unit) && IsAssignable(expected, branch.Value.Type)))
        {
            return expected;
        }

        var type = VelaType.Unknown;
        foreach (var (value, syntax) in branches)
        {
            if (value.Type.IsSameAs(VelaType.Unit))
            {
                Report("VEL3035", syntax.Span, "Every branch of a match or if expression must produce a value.", "Return a value from the branch or use a statement instead.");
                continue;
            }

            if (value.Type.IsUnknown || IsUntyped(value.Type))
            {
                continue;
            }

            type = type.IsUnknown ? value.Type
                : type.IsNumeric && value.Type.IsNumeric ? GetNumericResultType(type, value.Type, syntax.Span)
                : UnifyViews(type, value.Type);
        }

        foreach (var (value, syntax) in branches)
        {
            if (!value.Type.IsSameAs(VelaType.Unit))
            {
                EnsureAssignable(type, value.Type, syntax.Span);
            }
        }

        // Without a type, every branch is 'nil' or '[]': the place of the expression decides.
        return type.IsUnknown && branches.FirstOrDefault(static branch => IsUntyped(branch.Value.Type)).Value is { } untyped ? untyped.Type : type;
    }

    /// <summary>Converts a branch to the common type. C# needs a cast when the branches have different classes.</summary>
    private string BranchCode(VelaType type, ExpressionResult value, ExpressionSyntax source)
    {
        var code = CoerceCode(type, value, source);
        return type.IsUnknown || value.Type.IsUnknown || value.Type.IsNumeric || IsUntyped(value.Type) || type.IsSameAs(value.Type) ? code : $"({CSharpType(type)})({code})";
    }

    private static string[] GetMissingMatchPatterns(VelaType type, EnumSymbol? enumSymbol, HashSet<string> seen)
    {
        if (type.Name == "Option")
        {
            return OptionMatchVariants.Where(name => !seen.Contains("variant|" + name)).ToArray();
        }

        if (type.Name == "Result")
        {
            return ResultMatchVariants.Where(name => !seen.Contains("variant|" + name)).ToArray();
        }

        if (enumSymbol is not null)
        {
            return enumSymbol.Syntax.Members
                .Select(static member => member.Identifier.Text)
                .Where(name => !seen.Contains(name))
                .ToArray();
        }

        return type.IsSameAs(VelaType.Bool) ? BoolMatchValues.Where(name => !seen.Contains("value|" + name)).ToArray() : ["default"];
    }
}
