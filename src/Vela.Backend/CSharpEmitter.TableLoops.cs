using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Finds the loops that follow a table with the low byte of a number, as checksums do:
/// <code>
/// for i in 0..data.length {
///     crc = (crc >> 8) ^ table[Int((crc ^ data[i]) &amp; 255U)];
/// }
/// </code>
/// The runtime does all the steps when none of them can fail. Otherwise the normal loop runs, and reports the failure.
/// </summary>
internal sealed partial class CSharpEmitter
{
    /// <summary>Reads the statements of a loop body as one expression. The variables that the body declares are their values.</summary>
    private sealed class StepReader(string state, IReadOnlyDictionary<string, ExpressionSyntax> declared)
    {
        private readonly HashSet<string> _read = [];

        /// <summary>Gets whether every variable is part of the step. Another one could have an operation that fails.</summary>
        public bool HasReadAll => _read.Count == declared.Count;

        public ExpressionSyntax Read(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax group:
                        expression = group.Expression;
                        break;
                    case NameExpressionSyntax name when declared.TryGetValue(name.Identifier.Text, out var value):
                        _read.Add(name.Identifier.Text);
                        expression = value;
                        break;
                    default:
                        return expression;
                }
            }
        }

        public bool IsState(ExpressionSyntax expression) => Read(expression) is NameExpressionSyntax name && name.Identifier.Text == state;

        /// <summary>Whether an expression has the same value in all the steps, as far as the body can change it.</summary>
        public bool IsKnownBefore(ExpressionSyntax expression) => !OperationTree.Walk(expression)
            .Any(node => node is NameExpressionSyntax name && (name.Identifier.Text == state || declared.ContainsKey(name.Identifier.Text)));

        /// <summary>Returns the operands of an operation, whose order does not matter.</summary>
        public IEnumerable<(ExpressionSyntax First, ExpressionSyntax Second)> Operands(ExpressionSyntax expression, TokenKind operation) =>
            Read(expression) is BinaryExpressionSyntax binary && binary.OperatorToken.Kind == operation ? [(binary.Left, binary.Right), (binary.Right, binary.Left)] : [];
    }

    /// <summary>A loop that follows a table.</summary>
    /// <param name="State">The number that the loop changes.</param>
    /// <param name="Table">The table.</param>
    /// <param name="Item">What each step mixes with the number.</param>
    /// <param name="Conversion">The type that the program converts the element to, or null.</param>
    /// <param name="Conditions">What must be true for the loop to be one of these, which only the program knows.</param>
    private sealed record TableLoop(VariableSymbol State, ExpressionSyntax Table, ExpressionSyntax Item, VelaType? Conversion, IReadOnlyList<string> Conditions);

    private TableLoop? TableLoopOf(BlockSyntax body, Scope scope)
    {
        if (!_optimize || _semantic is not null || _hasClosures || _diagnostics.HasErrors
            || body.Statements is not [.., ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: NameExpressionSyntax target } assignment }]
            || !scope.TryLookup(target.Identifier.Text, out var state) || state is not { Mutable: true, Kind: BindingKind.Local } || !IsStepType(state.Type))
        {
            return null;
        }

        var declared = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in body.Statements.SkipLast(1))
        {
            // Without variables that hide another one, reading them always ends.
            if (statement is not LetStatementSyntax { Type: null } let || HidesUsedName(let, used) || !declared.TryAdd(let.Identifier.Text, let.Initializer))
            {
                return null;
            }
        }

        var step = new StepReader(target.Identifier.Text, declared);
        var conditions = new List<string>();
        foreach (var (rest, entry) in step.Operands(assignment.Value, TokenKind.Caret))
        {
            if (step.Read(rest) is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.GreaterGreater } shift || !step.IsState(shift.Left) || step.Read(entry) is not IndexExpressionSyntax place
                || !step.IsKnownBefore(place.Receiver) || !IsNumber(shift.Right, 8, step, scope, conditions))
            {
                continue;
            }

            var index = step.Read(place.Index);
            foreach (var (mixed, mask) in step.Operands(ConversionOf(index, scope) is var (integer, inside) && integer.IsSameAs(VelaType.Int) ? inside : index, TokenKind.Ampersand))
            {
                foreach (var (number, item) in step.Operands(mixed, TokenKind.Caret))
                {
                    if (!step.IsState(number) || !IsNumber(mask, 255, step, scope, conditions))
                    {
                        continue;
                    }

                    var element = step.Read(item);
                    var conversion = ConversionOf(element, scope);
                    element = conversion is null ? element : step.Read(conversion.Value.Value);
                    return step.HasReadAll && step.IsKnownBefore(element) ? new TableLoop(state, place.Receiver, element, conversion?.Type, conditions) : null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Returns what a function writes for a loop that is already written, or nothing if it finds an error. The loop has its
    /// diagnostics, and one more would be about code that is not in the program.
    /// </summary>
    private T? Attempt<T>(Func<T?> write)
    {
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var written = write();
            return _diagnostics.Items.Count == diagnostics ? written : default;
        }
        finally
        {
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Returns the lines that do a loop over a range which follows a table, or null if it does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? TableLoopLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end)
    {
        if (range.Step is not null || range.IsInclusive || !variable.Type.IsSameAs(VelaType.Int) || TableLoopOf(loop.Body, scope) is not { Item: IndexExpressionSyntax item } table)
        {
            return null;
        }

        return Attempt<List<string>>(() =>
        {
            var (first, last) = ("__velaFirst" + identifier, "__velaLast" + identifier);
            var name = loop.Syntax.Identifier.Text;
            var vector = new VectorLoop(identifier, name, IterationScope(scope, name, variable, first), IterationScope(scope, name, variable, last));
            if (Slope(item.Index, vector) != 1 || vector.Varies(item.Receiver) || vector.Varies(table.Table) || TableItems(item.Receiver, table, vector) is not var (items, isSigned)
                || TableEntries(table, vector) is not { } entries
                || ElementIndex(EmitExpression(item.Index, vector.First)) is not { } from || ElementIndex(EmitExpression(item.Index, vector.Last)) is not { } to)
            {
                return null;
            }

            var state = "__velaState" + identifier;
            return
            [
                $"long {vector.Count} = (long){end} - {start};",
                $"if ({string.Join(" && ", table.Conditions.Prepend($"VelaTables.IsLong({vector.Count})"))})",
                "{",
                $"    int {first} = {start};",
                $"    int {last} = {end} - 1;",
                $"    {CSharpType(table.State.Type)} {state} = {table.State.CSharpCode};",
                $"    if (VelaTables.TryFollow(ref {state}, {entries}, VelaLoops.Window({items}, {from}, {to}, {vector.Count}), {isSigned}))",
                "    {",
                $"        {table.State.CSharpCode} = {state};",
                $"        {start} = {end};",
                "    }",
                "}"
            ];
        });
    }

    /// <summary>
    /// Returns the condition that does the work of a loop over the elements of a collection, when the loop follows a table, and
    /// the lines before and after it.
    /// </summary>
    private (string[] Before, string[] After)? TableLoopOver(HirFor loop, Scope scope, VariableSymbol element)
    {
        // The variable of the loop can hide one from outside, such as the mask.
        var name = loop.Syntax.Identifier.Text;
        if (loop.Syntax.IsDestructuring || TableLoopOf(loop.Body, IterationScope(scope, name, element, "0")) is not { Item: NameExpressionSyntax item } table || item.Identifier.Text != name)
        {
            return null;
        }

        return Attempt<(string[], string[])?>(() =>
        {
            var identifier = _rangeIdentifier++.ToString(CultureInfo.InvariantCulture);
            var vector = new VectorLoop(identifier, name, IterationScope(scope, name, element, "0"), scope);

            // The collection is from outside the loop, where its variable does not exist.
            if (vector.Varies(table.Table) || TableItems(loop.Collection, table, new VectorLoop(identifier, name, scope, scope)) is not var (items, isSigned) || TableEntries(table, vector) is not { } entries)
            {
                return null;
            }

            var state = "__velaState" + identifier;
            var type = CSharpType(table.State.Type);
            return (
            [
                $"long {vector.Count} = {CountOf(items, loop.Collection, scope)};",
                $"{type} {state} = {table.State.CSharpCode};",
                $"if ({string.Join(" && ", table.Conditions.Prepend($"VelaTables.IsLong({vector.Count})"))} && VelaTables.TryFollow(ref {state}, {entries}, VelaLoops.Window({items}, 0, {vector.Count} - 1, {vector.Count}), {isSigned}))",
                "{",
                $"    {table.State.CSharpCode} = {state};",
                "}",
                "else",
                "{"
            ],
            ["}"]);
        });
    }

    /// <summary>Returns the number of elements of a collection. A row that does not exist has none, and the normal loop fails.</summary>
    private string CountOf(string items, ExpressionSyntax collection, Scope scope)
    {
        var member = EmitExpression(collection, scope).Type.Name == "Array" ? "Length" : "Count";
        return items.StartsWith("VelaLoops.Row(", StringComparison.Ordinal) ? $"({items}?.{member} ?? 0)" : $"{items}.{member}";
    }

    private string? TableEntries(TableLoop table, VectorLoop vector)
    {
        vector.Element = table.State.Type;
        return VectorCollection(table.Table, vector) is { } entries ? $"VelaLoops.Window({entries}, 0, 255, 256)" : null;
    }

    /// <summary>Returns the collection with the elements of the steps, and whether a negative one makes the program fail.</summary>
    private (string Code, string IsSigned)? TableItems(ExpressionSyntax collection, TableLoop table, VectorLoop vector)
    {
        if (EmitExpression(collection, vector.First).Type is not { Name: "Array" or "List", TypeArguments: [var element] } || !IsStepType(element))
        {
            return null;
        }

        // Only the low byte matters, and it is the same in every type. What remains is whether the conversion can fail.
        var isSigned = table.Conversion is { } type && !type.IsSameAs(element) && type.IsSameAs(VelaType.UInt);
        if (table.Conversion is { } target && !target.IsSameAs(element) && !target.IsSameAs(VelaType.Long) && !(isSigned && element.IsSameAs(VelaType.Int)))
        {
            return null;
        }

        vector.Element = element;
        return VectorCollection(collection, vector) is { } items ? (items, isSigned ? "true" : "false") : null;
    }

    private static bool IsStepType(VelaType type) => HasRange(type) || type.IsSameAs(VelaType.UInt);

    /// <summary>Returns the type and the operand of a conversion such as <c>UInt(x)</c>.</summary>
    private static (VelaType Type, ExpressionSyntax Value)? ConversionOf(ExpressionSyntax expression, Scope scope) =>
        expression is CallExpressionSyntax { Callee: NameExpressionSyntax { Identifier.Text: var name }, TypeArguments.Count: 0, Arguments: [{ IsNamed: false, Expression: var value }] }
            && TryGetNumericType(name, out var type) && !scope.TryLookup(name, out _)
                ? (type, value)
                : null;

    /// <summary>Whether an expression is a number, or a variable that may have it when the program runs.</summary>
    private static bool IsNumber(ExpressionSyntax expression, long number, StepReader step, Scope scope, List<string> conditions)
    {
        var value = step.Read(expression);
        if (value is LiteralExpressionSyntax literal)
        {
            return literal.LiteralToken is { Kind: TokenKind.IntegerLiteral, Value: long written } && written == number;
        }

        if (value is not NameExpressionSyntax name || !step.IsKnownBefore(name) || !scope.TryLookup(name.Identifier.Text, out var variable) || variable.Kind == BindingKind.LoopVariable
            || !IsStepType(variable.Type))
        {
            return false;
        }

        variable.IsRead = true;
        conditions.Add($"{variable.CSharpCode} == {number.ToString(CultureInfo.InvariantCulture)}");
        return true;
    }
}
