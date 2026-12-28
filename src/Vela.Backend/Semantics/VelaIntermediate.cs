using System.Globalization;
using System.Text;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend.Semantics;

// Structured MIR keeps lexical regions. A branch executes exactly one child region and rejoins
// at the next block. Continue/break resolve against the innermost loop, not the enclosing if.
internal enum FlowExit { Next, Branch, Loop, Dispatch, Protect, Return, Break, Continue, Cleanup }
internal abstract record HirStatement(StatementSyntax Source, FlowExit Exit, BlockSyntax[] Children);
internal sealed record HirBinding(StatementSyntax Syntax, SyntaxToken Name, TypeSyntax? Annotation,
    ExpressionSyntax Initializer, bool Mutable) : HirStatement(Syntax, FlowExit.Next, []);
internal sealed record HirEvaluate(ExpressionStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Next, [])
{
    /// <summary>
    /// Gets the expression. A statement in parentheses is the same as without them, except a compound assignment, which has
    /// no value to group.
    /// </summary>
    internal ExpressionSyntax Expression { get; } = WithoutGroup(Syntax.Expression);

    private static ExpressionSyntax WithoutGroup(ExpressionSyntax expression)
    {
        var inner = expression;
        while (inner is ParenthesizedExpressionSyntax group)
        {
            inner = group.Expression;
        }

        return inner is AssignmentExpressionSyntax { IsCompound: true } ? expression : inner;
    }
}
internal sealed record HirReturn(ReturnStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Return, [])
{
    internal ExpressionSyntax? Expression => Syntax.Expression;
}
internal sealed record HirCheck(AssertStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Next, [])
{
    internal ExpressionSyntax Condition => Syntax.Condition;
    internal ExpressionSyntax? Message => Syntax.Message;
}
internal sealed record HirBranch(IfStatementSyntax Syntax, ExpressionSyntax Condition, BlockSyntax Then,
    BlockSyntax? Otherwise, bool Chained) : HirStatement(Syntax, FlowExit.Branch, Otherwise is null ? [Then] : [Then, Otherwise]);
internal sealed record HirWhile(WhileStatementSyntax Syntax, ExpressionSyntax Condition, BlockSyntax Body)
    : HirStatement(Syntax, FlowExit.Loop, [Body]);
internal sealed record HirFor(ForStatementSyntax Syntax, ExpressionSyntax Collection, BlockSyntax Body)
    : HirStatement(Syntax, FlowExit.Loop, [Body]);
internal sealed record HirLoopTransfer(StatementSyntax Syntax, SyntaxToken Keyword, bool Continue)
    : HirStatement(Syntax, Continue ? FlowExit.Continue : FlowExit.Break, []);
internal sealed record HirSelect(SwitchStatementSyntax Syntax, ExpressionSyntax Expression, IReadOnlyList<SwitchCaseSyntax> Cases,
    BlockSyntax? Fallback) : HirStatement(Syntax, FlowExit.Dispatch, Arms(Cases.Select(c => c.Body), Fallback))
{
    internal static BlockSyntax[] Arms(IEnumerable<BlockSyntax> arms, BlockSyntax? fallback) =>
        fallback is null ? arms.ToArray() : [.. arms, fallback];
}
internal sealed record HirMatch(MatchStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Dispatch,
    HirSelect.Arms(Syntax.Cases.Select(c => c.Body), Syntax.DefaultClause?.Body));
internal sealed record HirProtect(TryStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Protect,
    [Syntax.TryBlock, .. Syntax.Catches.Select(c => c.Block), .. Syntax.FinallyClause is { } f ? new[] { f.Block } : []]);
internal sealed record HirDefer(DeferStatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Cleanup, []);
internal sealed record HirDeclaration(StatementSyntax Syntax) : HirStatement(Syntax, FlowExit.Next, []);

internal readonly record struct MirBlock(int Start, int End, FlowExit Exit);
internal sealed record MirRegion(HirStatement[] Operations, MirBlock[] Blocks, bool HasDefers)
{
    internal IEnumerable<HirStatement> Statements()
    {
        foreach (var block in Blocks)
        {
            for (var i = block.Start; i < block.End; i++)
            {
                yield return Operations[i];
            }
        }
    }
}

/// <summary>Common lexical regions and control transfers for managed and portable code generation.</summary>
public sealed class VelaIntermediate
{
    private readonly Dictionary<BlockSyntax, MirRegion> _regions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ExpressionSyntax, MirValue> _values = new(ReferenceEqualityComparer.Instance);
    private readonly CompilationUnitSyntax _root;

    internal VelaIntermediate(CompilationUnitSyntax root)
    {
        _root = root;
        Script = Lower(root.Members.Where(static member => member is not FunctionDeclarationSyntax and
            not RecordDeclarationSyntax and not ObjectDeclarationSyntax and not EnumDeclarationSyntax and
            not IncludeDirectiveSyntax and not ConstStatementSyntax).ToArray());
    }

    internal MirRegion Script { get; }

    /// <summary>
    /// Whether regions, types and call targets are kept after they are emitted. The C# back end reads each one once,
    /// so a compilation that no later stage analyzes avoids one table entry per expression.
    /// </summary>
    internal bool IsRecording { get; set; } = true;

    internal VelaType? TypeOf(ExpressionSyntax expression) => _values.GetValueOrDefault(expression)?.Type;

    internal FunctionDeclarationSyntax? CallTarget(CallExpressionSyntax call) =>
        _values.GetValueOrDefault(call)?.CallTarget;

    /// <summary>Returns the function that an expression names where the program uses it as a value.</summary>
    internal FunctionDeclarationSyntax? FunctionOf(ExpressionSyntax name) =>
        name is CallExpressionSyntax ? null : _values.GetValueOrDefault(name)?.CallTarget;

    internal MirValue Instruction(ExpressionSyntax expression)
    {
        if (!_values.TryGetValue(expression, out var instruction))
        {
            instruction = MirValue.Lower(expression);
            if (IsRecording)
            {
                _values.Add(expression, instruction);
            }
        }

        return instruction;
    }

    internal MirRegion Region(BlockSyntax block)
    {
        if (!_regions.TryGetValue(block, out var region))
        {
            region = Lower(block.Statements);
            if (IsRecording)
            {
                _regions.Add(block, region);
            }
        }

        return region;
    }

    private static MirRegion Lower(IReadOnlyList<StatementSyntax> statements)
    {
        var ops = new HirStatement[statements.Count];
        var blocks = new List<MirBlock>();
        var start = 0;
        var deferred = false;
        for (var i = 0; i < statements.Count; i++)
        {
            var source = statements[i];
            ops[i] = source switch
            {
                LetStatementSyntax let => new HirBinding(let, let.Identifier, let.Type, let.Initializer, false),
                VarStatementSyntax variable => new HirBinding(variable, variable.Identifier, variable.Type, variable.Initializer, true),
                ExpressionStatementSyntax eval => new HirEvaluate(eval),
                ReturnStatementSyntax result => new HirReturn(result),
                AssertStatementSyntax check => new HirCheck(check),
                IfStatementSyntax test => new HirBranch(test, test.Condition, test.ThenBlock, test.ElseClause?.Block,
                    test.ElseClause?.ElseIf is not null),
                ForStatementSyntax loop => new HirFor(loop, loop.Collection, loop.Body),
                WhileStatementSyntax loop => new HirWhile(loop, loop.Condition, loop.Body),
                SwitchStatementSyntax dispatch => new HirSelect(dispatch, dispatch.Expression, dispatch.Cases, dispatch.DefaultClause?.Body),
                MatchStatementSyntax match => new HirMatch(match),
                TryStatementSyntax guard => new HirProtect(guard),
                ContinueStatementSyntax next => new HirLoopTransfer(next, next.ContinueKeyword, true),
                BreakStatementSyntax stop => new HirLoopTransfer(stop, stop.BreakKeyword, false),
                DeferStatementSyntax cleanup => new HirDefer(cleanup),
                _ => new HirDeclaration(source)
            };
            deferred |= ops[i].Exit == FlowExit.Cleanup;
            if (ops[i].Exit != FlowExit.Next || i == statements.Count - 1)
            {
                blocks.Add(new MirBlock(start, i + 1, ops[i].Exit));
                start = i + 1;
            }
        }

        return new MirRegion(ops, blocks.ToArray(), deferred);

    }

    /// <summary>Render source offsets and types, or structured basic blocks and child regions.</summary>
    public string Describe(bool mir)
    {
        var text = new StringBuilder();
        if (mir && Script.Operations.Length > 0)
        {
            Dump(Script, "script");
        }

        foreach (var node in OperationTree.Walk(_root))
        {
            if (mir)
            {
                if (node is FunctionDeclarationSyntax function)
                {
                    var parameters = string.Join(", ", function.Parameters.Select(p => p.Identifier.Text));
                    text.AppendLine(CultureInfo.InvariantCulture,
                        $"fn {function.Identifier.Text}({parameters}) -> {RegionId(function.Body)}");
                }
                else if (node is BlockSyntax region)
                {
                    Dump(Region(region), RegionId(region));
                }
                else if (node is ExpressionSyntax expression && _values.TryGetValue(expression, out var op))
                {
                    var inputs = string.Join(" ", op.Inputs.Select(Id));
                    var conversions = op.NumericInput is null ? "" : $" as {op.NumericInput}";
                    var symbol = op.Transfer?.ToString() ?? op.Symbol ?? op.CallTarget?.Identifier.Text;
                    text.AppendLine(CultureInfo.InvariantCulture,
                        $"  {Id(expression)} = {op.Opcode} {symbol}({inputs}){conversions} : {op.Type}");
                }

                continue;
            }

            var type = node is ExpressionSyntax value && TypeOf(value) is { } resolved
                ? $" : {resolved}" : "";
            var operands = string.Join(" ", OperationTree.Children(node).OfType<SyntaxNode>().Select(Id));
            var detail = node switch
            {
                BinaryExpressionSyntax binary => binary.OperatorToken.Text,
                UnaryExpressionSyntax unary => unary.OperatorToken.Text,
                AssignmentExpressionSyntax write => write.EqualsToken.Text,
                FunctionDeclarationSyntax fn => fn.Identifier.Text,
                NamedTypeSyntax named => named.Identifier.Text,
                MemberAccessExpressionSyntax member => member.Member.Text,
                NameExpressionSyntax name => name.Identifier.Text,
                LetStatementSyntax local => local.Identifier.Text,
                VarStatementSyntax variable => variable.Identifier.Text,
                _ => ""
            };
            text.AppendLine(CultureInfo.InvariantCulture, $"{Id(node)} {detail}{type} ({operands})");
        }

        return text.ToString();

        static string Id(SyntaxNode n) => FormattableString.Invariant($"{n.GetType().Name[..^6]}@{n.Span.Start}..{n.Span.End}");
        static string RegionId(BlockSyntax b) => "r" + b.Span.Start.ToString(CultureInfo.InvariantCulture);

        void Dump(MirRegion region, string name)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"region {name} cleanup={region.HasDefers}");
            foreach (var block in region.Blocks)
            {
                var tail = region.Operations[block.End - 1];
                var targets = string.Join(" ", tail.Children.Select(RegionId));
                text.AppendLine(CultureInfo.InvariantCulture, $"  b{block.Start}");
                for (var i = block.Start; i < block.End; i++)
                {
                    var op = region.Operations[i];
                    text.Append("    ").Append(op.GetType().Name[3..]).Append(' ').Append(Id(op.Source));
                    var operand = op switch
                    {
                        HirBinding binding => binding.Initializer,
                        HirReturn result => result.Expression,
                        HirEvaluate eval => eval.Expression,
                        HirBranch branch => branch.Condition,
                        HirWhile loop => loop.Condition,
                        HirFor each => each.Collection,
                        HirSelect select => select.Expression,
                        HirMatch match => match.Syntax.Expression,
                        HirCheck check => check.Condition,
                        HirDefer defer => defer.Syntax.Invocation,
                        _ => null
                    };
                    if (operand is not null)
                    {
                        text.Append(" <- ").Append(Id(operand));
                        if (TypeOf(operand) is { } type)
                        {
                            text.Append(" : ").Append(type);
                        }
                    }

                    text.AppendLine();
                }

                var next = block.Exit is FlowExit.Return or FlowExit.Break or FlowExit.Continue ? ""
                    : block.End == region.Operations.Length ? " exit" : $" b{block.End}";
                text.AppendLine(CultureInfo.InvariantCulture, $"    {block.Exit} {targets}{next}");
            }
        }
    }
}
