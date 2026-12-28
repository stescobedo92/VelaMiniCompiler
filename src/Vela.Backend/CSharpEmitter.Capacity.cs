using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private void Decision(SyntaxNode site, bool applied, string message)
    {
        if (_options.OptimizationReport is { } report)
        {
            var location = _getLocation(site.Span);
            report($"{location.FilePath}:{location.Line}:{location.Column}", applied, message);
        }
    }

    // Allocate just once for a fresh collection filled by a straight-line range loop. A list's capacity is
    // observable after the loop, even through an alias; use exactly the capacity normal doubling would reach.
    private ExpressionResult WithInitialCapacity(HirBinding local, ExpressionResult value, Scope scope, ReadOnlySpan<HirStatement> following)
    {
        var constructor = $"new {CSharpType(value.Type)}(";
        if (value.Code != constructor + ")" || _semantic is not null)
        {
            return value;
        }

        var name = local.Name.Text;
        var rest = following;
        while (rest is [HirBinding { Initializer: LiteralExpressionSyntax } binding, ..] && binding.Name.Text != name)
        {
            rest = rest[1..];
        }

        if (rest is not [HirFor { Collection: RangeExpressionSyntax range } loop, ..]
            || loop.Syntax.Identifier.Text == name || range.Step is not null
            || (rest.Length != following.Length && (range.Start is NameExpressionSyntax || range.End is NameExpressionSyntax))
            || !Bound(range.Start, out var first) || !Bound(range.End, out var end)
            || end - first + (range.IsInclusive ? 1 : 0) is not (>= 16 and <= 2_097_152))
        {
            Decision(local.Syntax, false, "Capacity unknown: expected a bounded constant range immediately after construction");
            return value;
        }

        var isList = value.Type.Name == "List";
        var count = (int)(end - first + (range.IsInclusive ? 1 : 0));
        if (!FillsOnce(loop, name, value.Type.Name, out var estimate)
            || (estimate && value.Type.TypeArguments is not [{ Name: "Int" }, { Name: "Int" }]))
        {
            Decision(local.Syntax, false, "Capacity unknown: need one unconditional append or a distinct loop key, without aliases");
            return value;
        }

        var capacity = isList ? (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count) : count;
        if (isList)
        {
            CheckAllocation(local.Syntax, value.Type.TypeArguments[0], capacity);
        }

        var size = capacity.ToString(CultureInfo.InvariantCulture);
        if (_options.OptimizationReport is not null)
        {
            Decision(local.Syntax, true, $"Reserved {size} slots for {name} before the loop" + (estimate ? " (upper bound for changing keys)" : ""));
        }

        return value with { Code = constructor + size + ")" };

        bool Bound(ExpressionSyntax syntax, out long bound)
        {
            if (syntax is NameExpressionSyntax variable && variable.Identifier.Text != name
                && scope.TryLookup(variable.Identifier.Text, out var symbol) && !symbol.Mutable
                && symbol.Type.IsSameAs(VelaType.Int) && RangeOf(symbol, scope) is var limits && limits.Min == limits.Max)
            {
                bound = limits.Min;
                return true;
            }

            return TryGetIntegerConstant(syntax, out bound) && bound is >= int.MinValue and <= int.MaxValue;
        }
    }

    private void CheckAllocation(SyntaxNode site, VelaType element, long slots)
    {
        if (_options.AllocationBudget is not long budget || slots <= 0
            || !(element.IsNumeric || element.IsSameAs(VelaType.Bool)) || LayoutOf(element) is not { } layout)
        {
            return;
        }

        var bytes = slots * layout.Bytes;
        if (bytes > budget)
        {
            Decision(site, false, $"Memory budget exceeded: {slots} elements of {element} need {bytes} bytes of storage (limit: {budget})");
        }
    }

    private static bool FillsOnce(HirFor loop, string name, string type, out bool estimate)
    {
        estimate = false;
        // Any other use (including reading capacity, passing the collection or capturing it) disqualifies the loop.
        NameExpressionSyntax? write = null;
        var index = loop.Syntax.Identifier.Text;
        foreach (var statement in loop.Body.Statements)
        {
            if (statement is not (ExpressionStatementSyntax or LetStatementSyntax or VarStatementSyntax))
            {
                return false;
            }

            if (statement is ExpressionStatementSyntax { Expression: var expression })
            {
                // A key updated from its previous value can repeat. The loop count is then an upper
                // bound only. Restrict this hint to the compact Int map and a single evolving key.
                if (type == "HashMap" && expression is AssignmentExpressionSyntax
                    {
                        IsCompound: false, Target: IndexExpressionSyntax { Receiver: NameExpressionSyntax mapName,
                            Index: NameExpressionSyntax changing }, Value: NameExpressionSyntax item
                    }
                    && mapName.Identifier.Text == name && item.Identifier.Text == index && changing.Identifier.Text != index
                    && loop.Body.Statements is [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax
                        { Target: NameExpressionSyntax state, Value: var update } }, _]
                    && state.Identifier.Text == changing.Identifier.Text
                    && OperationTree.Walk(update).Any(node => node is NameExpressionSyntax read && read.Identifier.Text == state.Identifier.Text))
                {
                    estimate = true;
                    write = mapName;
                }

                var target = expression switch
                {
                    CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax list, Member.Text: "append" },
                        Arguments.Count: 1 } when type == "List" => list,
                    CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Receiver: NameExpressionSyntax set, Member.Text: "add" },
                        Arguments: [{ Expression: NameExpressionSyntax key }] } when type == "HashSet" && key.Identifier.Text == index => set,
                    AssignmentExpressionSyntax { IsCompound: false, Target: IndexExpressionSyntax { Receiver: NameExpressionSyntax map,
                        Index: NameExpressionSyntax key } } when type == "HashMap" && key.Identifier.Text == index => map,
                    _ => null
                };
                if (target?.Identifier.Text == name)
                {
                    if (write is not null)
                    {
                        return false;
                    }

                    write = target;
                }
            }

            foreach (var node in OperationTree.Walk(statement))
            {
                if (node is LambdaExpressionSyntax or ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax
                    || (node is NameExpressionSyntax read && read.Identifier.Text == name && !ReferenceEquals(read, write))
                    || (node is LetStatementSyntax let && (let.Identifier.Text == name || let.Identifier.Text == index))
                    || (node is VarStatementSyntax local && (local.Identifier.Text == name || local.Identifier.Text == index)))
                {
                    return false;
                }
            }
        }

        return write is not null;
    }
}
