using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that fills a row of whole numbers with the smallest or the largest of some values, where one of them is the
/// element before plus a number, so that it computes four elements at once. The distance between two texts and many other
/// tables are computed in this way. It goes before the normal loop, which finishes the work and reports the failures.
/// </summary>
/// <remarks>
/// <para>
/// Each element depends on the one before it, but only through a minimum. The minimum with the element before, with the one
/// two places before and with the last one of the previous four gives the same result as going one by one.
/// </para>
/// <para>
/// No operation is tested. The loop looks at the numbers that it reads, and leaves four that are not small to the normal
/// loop. The operations on small numbers cannot overflow, because there are few of them.
/// </para>
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // Each number that the loop reads is smaller than 2²⁸, so a sum with this number of them fits in an Int.
    private const int MaximumRowTerms = 6;

    private const int RowElements = 4;

    /// <summary>Four numbers that follow each other in a row.</summary>
    /// <param name="Code">The C# code of the vector.</param>
    /// <param name="Terms">How many of the numbers that the loop reads it adds at most.</param>
    /// <param name="Source">The number that has to be small if an operation uses it, or null for the result of one.</param>
    private sealed record RowValue(string Code, int Terms, string? Source = null)
    {
        /// <summary>
        /// Gets the C# code of what the element before adds. The value is then the smallest, or the largest, of the element
        /// before plus this number and <see cref="Code"/>, which is empty when there is nothing else.
        /// </summary>
        public string? Step { get; init; }

        /// <summary>Gets the C# variable with the number, when it is the same for all the elements.</summary>
        public string? Scalar { get; init; }
    }

    /// <summary>A condition for four elements.</summary>
    /// <param name="Code">The C# code of a vector with all the bits of each element where it is true, or false if it is negated.</param>
    private sealed record RowTest(string Code, bool IsNegated = false);

    private sealed class RowLoop(string prefix, VectorLoop names, IndexExpressionSyntax target)
    {
        private int _names;

        public VectorLoop Names { get; } = names;

        public IndexExpressionSyntax Target { get; } = target;

        public string Position => prefix + "Position";

        public string Before => prefix + "Before";

        public string Written => prefix + "Written";

        /// <summary>Gets or sets the code of the collection that the loop writes.</summary>
        public string Collection { get; set; } = string.Empty;

        /// <summary>Gets or sets whether the loop finds the smallest value, once it is known.</summary>
        public bool? IsSmallest { get; set; }

        public List<string> Setup { get; } = [];

        public List<string> Conditions { get; } = [];

        public List<string> References { get; } = [];

        public List<string> Body { get; } = [];

        /// <summary>Gets the vectors that have to be small.</summary>
        public List<string> Tested { get; } = [];

        /// <summary>Gets the names in the loop, with the numbers that they have now.</summary>
        public Dictionary<string, RowValue> Variables { get; set; } = new(StringComparer.Ordinal);

        /// <summary>Gets what the loop has already read.</summary>
        public Dictionary<string, RowValue> Known { get; } = new(StringComparer.Ordinal);

        public string Name(string kind) => $"{prefix}{kind}{(_names++).ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Returns the lines of a loop that computes the first elements in groups of four, or null if the loop does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private List<string>? RowLoopLines(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end, bool isLongCursor)
    {
        if (_semantic is not null || range.Step is not null || !variable.Type.IsSameAs(VelaType.Int)
            || loop.Body.Statements is not [.., ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: IndexExpressionSyntax target } assignment }]
            || !ReadsElementBefore(loop.Body, target) || !IsPlainArithmetic(target))
        {
            return null;
        }

        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var prefix = "__velaRow" + identifier;
            var (first, last, count) = (prefix + "First", prefix + "Last", prefix + "Count");
            var name = loop.Syntax.Identifier.Text;
            var names = new VectorLoop(identifier, name, IterationScope(scope, name, variable, first), IterationScope(scope, name, variable, last), count) { Element = VelaType.Int };
            var row = new RowLoop(prefix, names, target);

            // An index that uses a variable of the loop would be unknown before it.
            var declared = OperationTree.Walk(loop.Body).Select(static node => node switch
            {
                LetStatementSyntax let => let.Identifier.Text,
                VarStatementSyntax changing => changing.Identifier.Text,
                AssignmentExpressionSyntax { Target: NameExpressionSyntax changed } => changed.Identifier.Text,
                _ => null
            }).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (declared.Contains(name) || OperationTree.Walk(loop.Body).OfType<IndexExpressionSyntax>().Any(index =>
                    OperationTree.Walk(index).Any(node => node is NameExpressionSyntax used && declared.Contains(used.Identifier.Text))))
            {
                return null;
            }

            if (Slope(target.Index, names) != 1 || names.Varies(target.Receiver) || VectorCollection(target.Receiver, names) is not { } collection
                || ElementIndex(EmitExpression(target.Index, names.First)) is not { } firstPlace || ElementIndex(EmitExpression(target.Index, names.Last)) is not { } lastPlace)
            {
                return null;
            }

            row.Collection = collection;
            var window = row.Written + "Window";
            row.Setup.Add($"var {window} = VelaLoops.Window({collection}, {firstPlace}, {lastPlace}, {count});");
            row.Setup.Add($"var {row.Before} = VelaLoops.Window({collection}, (long)({firstPlace}) - 1, (long)({firstPlace}) - 1, 1);");
            row.Conditions.Add($"{window}.Length > 0 && {row.Before}.Length > 0 && VelaRowLoops.IsSmall({row.Before}[0])");
            row.References.Add($"ref int {row.Written} = ref VelaLoops.Start({window});");
            if (!TryRunRow(loop.Body.Statements.SkipLast(1), row) || RowValueOf(assignment.Value, row) is not { Step: { } step } value || row.IsSmallest is not { } isSmallest)
            {
                return null;
            }

            var others = value.Code.Length == 0 ? null : Used(value, row);
            var (steps, result, left) = (prefix + "Steps", prefix + "Result", prefix + "Left");
            row.Conditions.Add($"VelaRowLoops.CanStep({step}, {(isSmallest ? "true" : "false")})");
            var tests = string.Join(" | ", row.Tested.Select(static vector => $"VelaRowLoops.Test({vector})"));
            if (others is null || tests.Length == 0)
            {
                // Without another value, each element is known from the first one.
                return null;
            }

            return
            [
                $"long {count} = (long){end} - {start}{(range.IsInclusive ? " + 1" : string.Empty)};",
                $"if (VelaRowLoops.IsLong({count}))",
                "{",
                $"    int {first} = (int){start};",
                $"    int {last} = (int)({start} + {count} - 1);",
                .. row.Setup.Select(static line => "    " + line),
                $"    if ({string.Join(" && ", row.Conditions)})",
                "    {",
                .. row.References.Select(static line => "        " + line),
                $"        var {steps} = new VelaRowLoops.Steps({step});",
                $"        var {left} = VelaRowLoops.All({row.Before}[0]);",
                $"        nint {row.Position} = 0;",
                $"        for (; {row.Position} <= (nint){count} - {RowElements.ToString(CultureInfo.InvariantCulture)}; {row.Position} += {RowElements.ToString(CultureInfo.InvariantCulture)})",
                "        {",
                .. row.Body.Select(static line => "            " + line),
                $"            if (!VelaRowLoops.AreSmall({tests}))",
                "            {",
                "                break;",
                "            }",
                string.Empty,
                $"            var {result} = VelaRowLoops.{(isSmallest ? "Smallest" : "Largest")}({others}, {left}, {steps});",
                $"            VelaRowLoops.Store({result}, ref {row.Written}, {row.Position});",
                $"            {left} = VelaRowLoops.Last({result});",
                "        }",
                string.Empty,
                $"        {start} += {(isLongCursor ? string.Empty : "(int)")}{row.Position};",
                "    }",
                "}"
            ];
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
        }
    }

    private static bool ReadsElementBefore(BlockSyntax body, IndexExpressionSyntax target) => OperationTree.Walk(body).OfType<IndexExpressionSyntax>()
        .Any(index => KeptElements.IsSame(index.Receiver, target.Receiver) && DistanceOf(index.Index, target.Index) == -1);

    /// <summary>Returns how far an index is from another one, or null when it is not always the same distance.</summary>
    /// <param name="declared">The variables that both indexes can use in place of an expression, in the order of the program.</param>
    private static long? DistanceOf(ExpressionSyntax index, ExpressionSyntax other, List<LetStatementSyntax>? declared = null)
    {
        var terms = new List<(ExpressionSyntax Term, int Count)>();
        var distance = Add(index, 1) + Add(other, -1);

        // From the last one, all the uses of a variable are known before its value takes their place.
        for (var last = (declared?.Count ?? 0) - 1; last >= 0; last--)
        {
            var let = declared![last];
            var used = terms.FindIndex(each => each.Count != 0 && each.Term is NameExpressionSyntax name && name.Identifier.Text == let.Identifier.Text);
            if (used >= 0)
            {
                var count = terms[used].Count;
                terms[used] = (terms[used].Term, 0);
                distance += Add(let.Initializer, count);
            }
        }

        return terms.TrueForAll(static term => term.Count == 0) ? distance : null;

        long Add(ExpressionSyntax expression, int count)
        {
            switch (Unwrap(expression))
            {
                case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus } sum:
                    return Add(sum.Left, count) + Add(sum.Right, count);
                case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } difference:
                    return Add(difference.Left, count) + Add(difference.Right, -count);
                case LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: long and <= int.MaxValue and var value } }:
                    return count * value;
                case var term:
                    var known = terms.FindIndex(each => KeptElements.IsSame(each.Term, term));
                    if (known < 0)
                    {
                        terms.Add((term, count));
                    }
                    else
                    {
                        terms[known] = (terms[known].Term, terms[known].Count + count);
                    }

                    return 0;
            }
        }
    }

    /// <summary>Follows the statements before the last one. None of them changes an element.</summary>
    private bool TryRunRow(IEnumerable<StatementSyntax> statements, RowLoop row)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case LetStatementSyntax let when IsRowType(let.Type) && !row.Variables.ContainsKey(let.Identifier.Text) && RowValueOf(let.Initializer, row) is { } value:
                    row.Variables[let.Identifier.Text] = Named(value, row);
                    break;
                case VarStatementSyntax variable when IsRowType(variable.Type) && !row.Variables.ContainsKey(variable.Identifier.Text) && RowValueOf(variable.Initializer, row) is { } value:
                    row.Variables[variable.Identifier.Text] = Named(value, row);
                    break;
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax name } assignment }
                    when row.Variables.TryGetValue(name.Identifier.Text, out var before):
                    if (RowValueOf(assignment.Value, row) is not { } changed)
                    {
                        return false;
                    }

                    if (assignment.IsCompound)
                    {
                        if (assignment.BinaryOperatorKind is not (TokenKind.Plus or TokenKind.Minus) || CombineRow(assignment.BinaryOperatorKind, before, changed, row) is not { } sum)
                        {
                            return false;
                        }

                        changed = sum;
                    }

                    row.Variables[name.Identifier.Text] = Named(changed, row);
                    break;
                case IfStatementSyntax conditional when TryRunRowChoice(conditional, row) || TryRunRowBranch(conditional, row):
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private bool IsRowType(TypeSyntax? type) => type is null || TextOf(type) == "Int";

    /// <summary>Runs <c>if value &lt; best { best = value; }</c>, which is the smaller of two numbers.</summary>
    private bool TryRunRowChoice(IfStatementSyntax conditional, RowLoop row)
    {
        if (conditional.ElseClause is not null || Unwrap(conditional.Condition) is not BinaryExpressionSyntax comparison
            || conditional.ThenBlock.Statements is not [ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { IsCompound: false, Target: NameExpressionSyntax target } assignment }]
            || !row.Variables.TryGetValue(target.Identifier.Text, out var before))
        {
            return false;
        }

        var isLeft = KeptElements.IsSame(comparison.Right, target) && KeptElements.IsSame(comparison.Left, assignment.Value);
        if (!isLeft && !(KeptElements.IsSame(comparison.Left, target) && KeptElements.IsSame(comparison.Right, assignment.Value)))
        {
            return false;
        }

        var operation = isLeft ? comparison.OperatorToken.Kind : Mirror(comparison.OperatorToken.Kind);
        if (operation is not (TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual)
            || RowValueOf(assignment.Value, row) is not { } value || ChosenRow(operation is TokenKind.Less or TokenKind.LessOrEqual, before, value, row) is not { } chosen)
        {
            return false;
        }

        row.Variables[target.Identifier.Text] = Named(chosen, row);
        return true;
    }

    /// <summary>Runs both blocks of a condition, and chooses the numbers of one of them for each element.</summary>
    private bool TryRunRowBranch(IfStatementSyntax conditional, RowLoop row)
    {
        if (RowTestOf(conditional.Condition, row) is not { } test)
        {
            return false;
        }

        var before = row.Variables;
        row.Variables = new(before, StringComparer.Ordinal);
        if (!TryRunRow(conditional.ThenBlock.Statements, row))
        {
            return false;
        }

        var then = row.Variables;
        row.Variables = new(before, StringComparer.Ordinal);
        if (conditional.ElseClause is { } otherwise && !TryRunRow(otherwise.ElseIf is { } next ? [next] : otherwise.Block.Statements, row))
        {
            return false;
        }

        var (last, condition) = (row.Variables, string.Empty);
        row.Variables = before;
        foreach (var name in before.Keys.ToArray())
        {
            if (then[name] == last[name])
            {
                row.Variables[name] = then[name];
                continue;
            }

            if (condition.Length == 0)
            {
                condition = row.Name("Test");
                row.Body.Add($"var {condition} = {test.Code};");
            }

            if (SelectedRow(test with { Code = condition }, then[name], last[name], row) is not { } selected)
            {
                return false;
            }

            row.Variables[name] = Named(selected, row);
        }

        return true;
    }

    /// <summary>Gives the result of an operation a name, because several statements can use it.</summary>
    private static RowValue Named(RowValue value, RowLoop row)
    {
        if (value.Source is not null || value.Scalar is not null || value.Code.Length == 0)
        {
            return value;
        }

        var name = row.Name("Value");
        row.Body.Add($"var {name} = {value.Code};");
        return value with { Code = name };
    }

    /// <summary>Returns the code of a number that an operation uses, which therefore has to be small.</summary>
    private static string Used(RowValue value, RowLoop row)
    {
        if (value.Source is { } source && !row.Tested.Contains(source))
        {
            row.Tested.Add(source);
        }

        return value.Code;
    }

    private RowValue? RowValueOf(ExpressionSyntax expression, RowLoop row)
    {
        expression = Unwrap(expression);
        switch (expression)
        {
            case NameExpressionSyntax name when row.Variables.TryGetValue(name.Identifier.Text, out var known):
                return known;
            case IndexExpressionSyntax index:
                return RowElement(index, row);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus } binary when UsesRow(binary, row):
                return RowValueOf(binary.Left, row) is { } left && RowValueOf(binary.Right, row) is { } right ? CombineRow(binary.OperatorToken.Kind, left, right, row) : null;
            case CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member.Text: "min" or "max" } function, Arguments: [{ IsNamed: false } one, { IsNamed: false } two] } call when IsMathFunction(call) && UsesRow(call, row):
                return RowValueOf(one.Expression, row) is { } first && RowValueOf(two.Expression, row) is { } second
                    ? ChosenRow(function.Member.Text == "min", first, second, row)
                    : null;
            case IfExpressionSyntax choice when UsesRow(choice, row):
                return RowTestOf(choice.Condition, row) is { } test && RowValueOf(choice.WhenTrue, row) is { } then && RowValueOf(choice.WhenFalse, row) is { } otherwise
                    ? SelectedRow(test, then, otherwise, row)
                    : null;
        }

        return UsesRow(expression, row) ? null : RepeatedRow(expression, row);
    }

    /// <summary>Whether an expression has another value in each element, or reads one.</summary>
    private static bool UsesRow(ExpressionSyntax expression, RowLoop row) => OperationTree.Walk(expression).Any(node =>
        node is IndexExpressionSyntax || (node is NameExpressionSyntax name && (row.Variables.ContainsKey(name.Identifier.Text) || row.Names.Slopes.ContainsKey(name.Identifier.Text))));

    /// <summary>Returns a number that is the same for all the elements.</summary>
    private RowValue? RepeatedRow(ExpressionSyntax expression, RowLoop row)
    {
        var value = EmitExpression(expression, row.Names.First);
        if (BatchIndex(value) is not { } code)
        {
            return null;
        }

        if (row.Known.TryGetValue(code, out var known))
        {
            return known;
        }

        var name = row.Name("Same");
        row.Setup.Add($"int {name} = {code};");
        row.References.Add($"var {name}Row = VelaRowLoops.All({name});");
        if (!RangeOf(value).IsInside(new ValueRange(-Runtime.VelaRowLoops.Limit, Runtime.VelaRowLoops.Limit - 1)))
        {
            row.Conditions.Add($"VelaRowLoops.IsSmall({name})");
        }

        return row.Known[code] = new RowValue(name + "Row", 1) { Scalar = name };
    }

    private RowValue? RowElement(IndexExpressionSyntax index, RowLoop row)
    {
        var names = row.Names;
        var slope = Slope(index.Index, names);
        if (slope is not (0 or 1) || names.Varies(index.Receiver) || !IsPlainArithmetic(index) || VectorCollection(index.Receiver, names) is not { } collection
            || ElementIndex(EmitExpression(index.Index, names.First)) is not { } first || ElementIndex(EmitExpression(index.Index, names.Last)) is not { } last)
        {
            return null;
        }

        var distance = collection == row.Collection ? DistanceOf(index.Index, row.Target.Index) : null;
        if (distance == -1)
        {
            return new RowValue(string.Empty, 0) { Step = "0" };
        }

        if (distance is not (null or 0))
        {
            return null;
        }

        var key = $"{collection}[{first}]";
        if (row.Known.TryGetValue(key, out var known))
        {
            return known;
        }

        var window = row.Name("Window");
        row.Setup.Add($"var {window} = VelaLoops.Window({collection}, {first}, {last}, {(slope == 0 ? "1" : names.Count)});");
        row.Conditions.Add($"{window}.Length > 0 && VelaLoops.{(slope == 0 ? "AreApart" : "AreIndependent")}({row.Written}Window, {window})");

        var name = row.Name("Element");
        if (slope == 0)
        {
            row.References.Add($"var {name} = VelaRowLoops.All({window}[0]);");
        }
        else
        {
            row.References.Add($"ref int {window}Start = ref VelaLoops.Start({window});");
            row.Body.Add($"var {name} = VelaRowLoops.Load(ref {window}Start, {row.Position});");
        }

        return row.Known[key] = new RowValue(name, 1, name);
    }

    private static RowValue? CombineRow(TokenKind operation, RowValue left, RowValue right, RowLoop row)
    {
        var symbol = operation == TokenKind.Plus ? "+" : "-";
        if (left.Step is not null || right.Step is not null)
        {
            // Only a number that is the same for all the elements can be part of the step.
            if (left.Step is null && operation == TokenKind.Plus)
            {
                (left, right) = (right, left);
            }

            return left.Step is { } step && right is { Step: null, Scalar: { } scalar } && left.Terms + right.Terms <= MaximumRowTerms
                ? new RowValue(left.Code.Length == 0 ? string.Empty : $"({Used(left, row)} {symbol} {right.Code})", left.Terms + right.Terms) { Step = $"({step} {symbol} {scalar})" }
                : null;
        }

        return left.Terms + right.Terms <= MaximumRowTerms
            ? new RowValue($"({Used(left, row)} {symbol} {Used(right, row)})", left.Terms + right.Terms)
            : null;
    }

    private static RowValue? ChosenRow(bool isSmaller, RowValue left, RowValue right, RowLoop row)
    {
        if (left.Step is null && right.Step is null)
        {
            return new RowValue($"VelaRowLoops.{(isSmaller ? "Min" : "Max")}({Used(left, row)}, {Used(right, row)})", Math.Max(left.Terms, right.Terms));
        }

        // The element before can only come from one side, and always as part of the same kind of choice.
        if ((left.Step is not null && right.Step is not null) || (row.IsSmallest is { } known && known != isSmaller))
        {
            return null;
        }

        row.IsSmallest = isSmaller;
        var (before, other) = left.Step is not null ? (left, right) : (right, left);
        return new RowValue(
            before.Code.Length == 0 ? Used(other, row) : $"VelaRowLoops.{(isSmaller ? "Min" : "Max")}({Used(before, row)}, {Used(other, row)})",
            Math.Max(before.Terms, other.Terms)) { Step = before.Step };
    }

    private static RowValue? SelectedRow(RowTest test, RowValue then, RowValue otherwise, RowLoop row) => then.Step is not null || otherwise.Step is not null
        ? null
        : new RowValue(
            test.IsNegated
                ? $"VelaRowLoops.Select({test.Code}, {Used(otherwise, row)}, {Used(then, row)})"
                : $"VelaRowLoops.Select({test.Code}, {Used(then, row)}, {Used(otherwise, row)})",
            Math.Max(then.Terms, otherwise.Terms));

    private RowTest? RowTestOf(ExpressionSyntax condition, RowLoop row)
    {
        switch (Unwrap(condition))
        {
            case UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Bang } denial:
                return RowTestOf(denial.Operand, row) is { } denied ? denied with { IsNegated = !denied.IsNegated } : null;
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand or TokenKind.PipePipe } both:
                return RowTestOf(both.Left, row) is { } one && RowTestOf(both.Right, row) is { } two
                    ? new RowTest($"({Positive(one)} {(both.OperatorToken.Kind == TokenKind.AmpersandAmpersand ? "&" : "|")} {Positive(two)})")
                    : null;
            case BinaryExpressionSyntax
            {
                OperatorToken.Kind: TokenKind.EqualsEquals or TokenKind.BangEquals or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual
            } comparison:
                if (!UsesRow(comparison, row) || RowValueOf(comparison.Left, row) is not { Step: null } left || RowValueOf(comparison.Right, row) is not { Step: null } right)
                {
                    return null;
                }

                // Comparing two numbers does not need them to be small, so nothing is added to the test.
                return comparison.OperatorToken.Kind switch
                {
                    TokenKind.EqualsEquals => new RowTest($"VelaRowLoops.AreEqual({left.Code}, {right.Code})"),
                    TokenKind.BangEquals => new RowTest($"VelaRowLoops.AreEqual({left.Code}, {right.Code})", IsNegated: true),
                    TokenKind.Less => new RowTest($"VelaRowLoops.AreLess({left.Code}, {right.Code})"),
                    TokenKind.Greater => new RowTest($"VelaRowLoops.AreLess({right.Code}, {left.Code})"),
                    TokenKind.LessOrEqual => new RowTest($"VelaRowLoops.AreLess({right.Code}, {left.Code})", IsNegated: true),
                    _ => new RowTest($"VelaRowLoops.AreLess({left.Code}, {right.Code})", IsNegated: true)
                };
            default:
                return null;
        }

        static string Positive(RowTest test) => test.IsNegated ? $"(~{test.Code})" : test.Code;
    }
}
