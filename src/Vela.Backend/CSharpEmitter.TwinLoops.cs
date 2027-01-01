using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop whose iterations repeat some operations on real numbers until a condition is false, as the ones that draw a
/// fractal or look for a root do, so that two iterations of the outer loop repeat them together. It goes before the normal
/// loop, which finishes the work and reports the failures.
/// </summary>
/// <remarks>
/// <para>
/// Both stop as soon as one of them has to. Then each one goes on alone, in order, with the normal code: it starts from the
/// numbers that the two have reached, and does the rest of the iteration. Before that nothing has changed outside the loop,
/// so if a number is not finite, the normal loop does the two iterations again and finds the first failure.
/// </para>
/// <para>
/// The operations that both repeat have few tests. A number that is not finite usually reaches the variables of the next
/// round, and these are tested at the end. Only the ones that could get lost are tested when they are computed.
/// </para>
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // How many times the operations are repeated at most between two tests. It is a power of two.
    private const int TestedRepetitions = 1 << 16;

    // The rest of an iteration is written twice, so a very long one is not worth it.
    private const int MaximumTwinCode = 40_000;

    // The code that gives a variable the value that two iterations have reached together, by its declaration.
    private Dictionary<StatementSyntax, (VelaType Type, string Code)>? _reachedValues;

    /// <summary>An assignment to a real number in the repeated operations.</summary>
    /// <param name="Declaration">The statement, if it declares the variable.</param>
    /// <param name="Kind">The operation of a compound assignment.</param>
    private sealed record TwinStep(string Name, ExpressionSyntax Value, LetStatementSyntax? Declaration, TokenKind? Kind)
    {
        /// <summary>Gets or sets whether nothing after the step shows that its result is not finite.</summary>
        public bool NeedsTest { get; set; }
    }

    /// <summary>Returns the version of a loop that does its iterations two by two, or null if it does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the text advances.</param>
    /// <param name="end">The C# variable with the end of the loop.</param>
    private string? TwinLoopText(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, VelaType returnType, string identifier, string start, string end, bool isLongCursor)
    {
        var statements = loop.Body.Statements;
        var place = statements.TakeWhile(static statement => statement is not WhileStatementSyntax).Count();
        if (_semantic is not null || _hasClosures || _reachedValues is not null || range.Step is not null || !variable.Type.IsSameAs(VelaType.Int)
            || place == statements.Count || statements[place] is not WhileStatementSyntax repeated
            || statements.Skip(place + 1).Any(static statement => OperationTree.Walk(statement).Any(static node => node is BreakStatementSyntax)))
        {
            return null;
        }

        var text = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        var outerDepth = _loopDepth;
        Intermediate.IsRecording = false;
        try
        {
            var prefix = "__velaTwin" + identifier;
            var (low, high, lane, count) = (prefix + "Low", prefix + "High", prefix + "Lane", prefix + "Count");
            var name = loop.Syntax.Identifier.Text;
            Scope Iteration(string code) => IterationScope(scope, name, variable, code);
            var paired = new PairedSum(prefix);
            var names = new VectorLoop(identifier, name, Iteration(low), Iteration(high), count, paired.Position) { Element = VelaType.Double };
            var pair = new PairScope(names, Iteration(low), Iteration(high));
            var reached = new Dictionary<StatementSyntax, (VelaType, string)>(ReferenceEqualityComparer.Instance);
            var states = new Dictionary<string, string>(StringComparer.Ordinal);
            var counters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var statement in statements.Take(place))
            {
                if (!TryDeclareTwin(statement, repeated, pair, paired, lane, reached, states, counters))
                {
                    return null;
                }
            }

            if (UsesChanging(loop.Body, statements.Take(place + 1), pair) || TwinSteps(repeated.Body, states, counters) is not var (steps, counter))
            {
                return null;
            }

            var conditions = Conjuncts(repeated.Condition).ToArray();
            if (!conditions.Any(condition => IsLimit(condition, counter, names)) || !steps.TrueForAll(step => IsPlainArithmetic(step.Value)))
            {
                return null;
            }

            FindTests(steps, conditions, states.Keys);
            var declarations = paired.Body.Count;
            foreach (var condition in conditions)
            {
                if (!TryWriteTwinCondition(condition, counter, pair, paired))
                {
                    return null;
                }
            }

            foreach (var step in steps)
            {
                if (!TryWriteTwinStep(step, pair, paired, states))
                {
                    return null;
                }
            }

            paired.Body.Add($"{counters[counter]}++;");
            var tests = $"VelaPairs.AreRight({string.Join(" | ", states.Values.Select(static state => $"({state} - {state})").Prepend(paired.Tests))}, {paired.Whole}, {paired.Signed})";

            // A failure does not have to wait for the end of a very long repetition.
            paired.Body.AddRange(
            [
                $"if (({counters[counter]} & {TestedRepetitions - 1}) == 0 && !{tests})",
                "{",
                "    break;",
                "}"
            ]);
            _writer.WriteLine($"long {count} = (long){end} - {start}{(range.IsInclusive ? " + 1" : string.Empty)};");
            _writer.WriteLine($"if (VelaPairs.IsLong({count}))");
            OpenBlock();
            foreach (var line in paired.Setup)
            {
                _writer.WriteLine(line);
            }

            foreach (var line in paired.References)
            {
                _writer.WriteLine(line);
            }

            var cursor = isLongCursor ? string.Empty : "(int)";
            _writer.WriteLine($"for (; {string.Join(" && ", paired.Conditions.Prepend($"{count} >= 2"))}; {count} -= 2, {start} += 2)");
            OpenBlock();
            _writer.WriteLine($"int {low} = (int){start};");
            _writer.WriteLine($"int {high} = {low} + 1;");
            _writer.WriteLine($"var {paired.Tests} = VelaPairs.Both(0);");
            _writer.WriteLine($"long {paired.Whole} = 0;");
            _writer.WriteLine($"long {paired.Signed} = 0;");
            foreach (var line in paired.Body.Take(declarations))
            {
                _writer.WriteLine(line);
            }

            _writer.WriteLine("while (true)");
            OpenBlock();
            foreach (var line in paired.Body.Skip(declarations))
            {
                _writer.WriteLine(line);
            }

            CloseBlock();
            _writer.WriteLine();
            _writer.WriteLine($"if (!{tests})");
            OpenBlock();
            _writer.WriteLine("break;");
            CloseBlock();
            _writer.WriteLine();
            _writer.WriteLine($"for (int {lane} = 0; {lane} < 2; {lane}++)");
            OpenBlock();
            _writer.WriteLine($"int {variable.CSharpCode} = {low} + {lane};");
            _reachedValues = reached;
            _loopDepth++;
            _ = EmitBlock(loop.Body, scope, returnType, isTailBlock: false);
            CloseBlock();
            CloseBlock();
            CloseBlock();
            _writer.WriteLine();
            return _writer.Length - text > MaximumTwinCode ? null : _writer.Since(text);
        }
        finally
        {
            _reachedValues = null;
            _loopDepth = outerDepth;
            _writer.Truncate(text);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }

        void OpenBlock()
        {
            _writer.WriteLine("{");
            _writer.Indent();
        }

        void CloseBlock()
        {
            _writer.Unindent();
            _writer.WriteLine("}");
        }
    }

    /// <summary>
    /// Whether the statements that two iterations do together use memory, which the rest of the first iteration could change, or a
    /// variable from outside that the loop assigns.
    /// </summary>
    private bool UsesChanging(BlockSyntax body, IEnumerable<StatementSyntax> together, PairScope scope)
    {
        var assigned = OperationTree.Walk(body).OfType<AssignmentExpressionSyntax>().Select(static assignment => assignment.Target)
            .OfType<NameExpressionSyntax>().Select(static target => target.Identifier.Text).ToHashSet(StringComparer.Ordinal);
        var functions = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (var node in together.SelectMany(static statement => OperationTree.Walk(statement)))
        {
            switch (node)
            {
                case CallExpressionSyntax call:
                    _ = functions.Add(call.Callee);
                    if (CalledFunction(call) is { } function && ReadsMemory(function))
                    {
                        return true;
                    }

                    break;
                case IndexExpressionSyntax:
                case MemberAccessExpressionSyntax when !functions.Contains(node):
                case NameExpressionSyntax name when assigned.Contains(name.Identifier.Text) && !scope.Names.Values.ContainsKey(name.Identifier.Text):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a function can read an element or a field, itself or in the functions that it calls. Only a short function
    /// that never reaches itself is searched, because the two iterations cannot do the work of any other one together.
    /// </summary>
    private bool ReadsMemory(FunctionDeclarationSyntax function)
    {
        if (!IsExpandable(function) || OnlyResult(function) is not { } result)
        {
            return true;
        }

        var functions = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        foreach (var node in OperationTree.Walk(result))
        {
            if (node is CallExpressionSyntax call)
            {
                _ = functions.Add(call.Callee);
                if (CalledFunction(call) is { } called && ReadsMemory(called))
                {
                    return true;
                }
            }
            else if (node is IndexExpressionSyntax || (node is MemberAccessExpressionSyntax && !functions.Contains(node)))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<ExpressionSyntax> Conjuncts(ExpressionSyntax condition) =>
        Unwrap(condition) is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.AmpersandAmpersand } both
            ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
            : [Unwrap(condition)];

    /// <summary>Whether a condition limits how many times the operations are repeated, so that no iteration waits forever for the other.</summary>
    private static bool IsLimit(ExpressionSyntax condition, string counter, VectorLoop names) => condition switch
    {
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less, Left: NameExpressionSyntax name } less => name.Identifier.Text == counter && !names.Varies(less.Right),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Greater, Right: NameExpressionSyntax name } greater => name.Identifier.Text == counter && !names.Varies(greater.Left),
        _ => false
    };

    /// <summary>Declares a variable of the iteration, with its value in both.</summary>
    private bool TryDeclareTwin(
        StatementSyntax statement, WhileStatementSyntax repeated, PairScope scope, PairedSum paired, string lane,
        Dictionary<StatementSyntax, (VelaType, string)> reached, Dictionary<string, string> states, Dictionary<string, string> counters)
    {
        var (identifier, annotation, initializer, isMutable) = statement switch
        {
            LetStatementSyntax let => (let.Identifier.Text, let.Type, let.Initializer, false),
            VarStatementSyntax changing => (changing.Identifier.Text, changing.Type, changing.Initializer, true),
            _ => (string.Empty, null, null, false)
        };
        if (initializer is null || !IsPlainArithmetic(initializer) || scope.Names.Values.ContainsKey(identifier) || scope.Names.Slopes.ContainsKey(identifier))
        {
            return false;
        }

        var low = EmitExpression(initializer, scope.Low);
        var high = EmitExpression(initializer, scope.High);
        var type = low.Type;
        if (annotation is not null && TextOf(annotation) != type.Name)
        {
            return false;
        }

        if (type.IsSameAs(VelaType.Int))
        {
            if (BatchIndex(low) is not { } lowCode || BatchIndex(high) is not { } highCode)
            {
                return false;
            }

            if (!isMutable || !Assigns(repeated, identifier))
            {
                var (one, two) = (paired.Name("Int"), paired.Name("Int"));
                paired.Body.Add($"int {one} = {lowCode};");
                paired.Body.Add($"int {two} = {highCode};");
                return Declare(one, two, null, RangeOf(low));
            }

            // Both iterations count together, so they have to start from the same number.
            if (scope.Names.Varies(initializer))
            {
                return false;
            }

            var counter = paired.Name("Int");
            paired.Body.Add($"int {counter} = {lowCode};");
            counters.Add(identifier, counter);
            reached.Add(statement, (type, counter));
            return Declare(counter, counter, null, null);
        }

        if (!type.IsSameAs(VelaType.Double) || PureOf(low) is not { Kept.Count: 0 } lowValue || PureOf(high) is not { Kept.Count: 0 } highValue)
        {
            return false;
        }

        var vector = paired.Name("Pair");
        var values = new[] { lowValue, highValue }.Select(value =>
        {
            foreach (var step in value.Steps)
            {
                paired.Body.Add($"{step.Type} {step.Name} = {step.Code};");
                paired.Body.Add($"{paired.Tests} |= VelaPairs.Both({step.Name} - {step.Name});");
            }

            var single = paired.Name("Repeated");
            paired.Body.Add($"double {single} = {value.Code};");
            return single;
        }).ToArray();
        paired.Body.Add($"var {vector} = VelaPairs.Of({values[0]}, {values[1]});");
        if (lowValue.Checks > 0)
        {
            paired.Body.Add($"{paired.Tests} |= {vector} - {vector};");
        }

        if (isMutable && Assigns(repeated, identifier))
        {
            states.Add(identifier, vector);
            reached.Add(statement, (type, $"VelaPairs.Get({vector}, {lane})"));
            return Declare($"VelaPairs.Low({vector})", $"VelaPairs.High({vector})", vector, null);
        }

        reached.Add(statement, (type, $"({lane} == 0 ? {values[0]} : {values[1]})"));
        return Declare(values[0], values[1], vector, null);

        bool Declare(string one, string two, string? both, ValueRange? values)
        {
            scope.Names.Values[identifier] = both is null ? null : new VectorValue(_ => both, false);
            return new[] { (scope.Low, one), (scope.High, two), (scope.Names.First, one), (scope.Names.Last, two) }
                .All(each => each.Item1.TryAdd(identifier, new VariableSymbol(type, false, each.Item2) { Name = identifier, Range = values }));
        }

        static bool Assigns(WhileStatementSyntax repeated, string name) => OperationTree.Walk(repeated.Body)
            .Any(node => node is AssignmentExpressionSyntax { Target: NameExpressionSyntax target } && target.Identifier.Text == name);
    }

    /// <summary>Returns the operations on real numbers and the variable that counts them, or null when there is something else.</summary>
    private static (List<TwinStep> Steps, string Counter)? TwinSteps(BlockSyntax body, Dictionary<string, string> states, Dictionary<string, string> counters)
    {
        var steps = new List<TwinStep>();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        string? counter = null;
        foreach (var statement in body.Statements)
        {
            if (statement is LetStatementSyntax let)
            {
                if (states.ContainsKey(let.Identifier.Text) || counters.ContainsKey(let.Identifier.Text) || !declared.Add(let.Identifier.Text))
                {
                    return null;
                }

                steps.Add(new TwinStep(let.Identifier.Text, let.Initializer, let, null));
                continue;
            }

            if (statement is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment })
            {
                return null;
            }

            var name = target.Identifier.Text;
            if (states.ContainsKey(name))
            {
                steps.Add(new TwinStep(name, assignment.Value, null, assignment.IsCompound ? assignment.BinaryOperatorKind : null));
            }
            else if (counters.ContainsKey(name) && counter is null && AddedValue(assignment) is ("+", LiteralExpressionSyntax { LiteralToken: { Kind: TokenKind.IntegerLiteral, Value: 1L } }))
            {
                counter = name;

                // The other statements would see the number before or after the change.
                if (statement != body.Statements[^1] && body.Statements.Any(other => other != statement && OperationTree.Walk(other)
                    .Any(node => node is NameExpressionSyntax used && used.Identifier.Text == name)))
                {
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        return counter is null || counters.Count > 1 || steps.Count == 0 ? null : (steps, counter);
    }

    /// <summary>
    /// Finds which results need a test, because one that is not finite could be replaced before it reaches the end of the loop.
    /// The variables of the loop are tested when it ends, and a round that changes one of them has to keep what it had.
    /// </summary>
    private void FindTests(List<TwinStep> steps, ExpressionSyntax[] conditions, IEnumerable<string> states)
    {
        var kept = states.ToHashSet(StringComparer.Ordinal);
        for (var count = -1; count != kept.Count;)
        {
            count = kept.Count;
            var current = new HashSet<string>(kept, StringComparer.Ordinal);
            foreach (var step in steps.AsEnumerable().Reverse())
            {
                step.NeedsTest = !current.Remove(step.Name);
                current.UnionWith(Keeps(step.Value));
                if (step.Kind is not null)
                {
                    _ = current.Add(step.Name);
                }
            }

            // A number that is not finite either ends the loop here or is tested with the condition.
            foreach (var condition in conditions.OfType<BinaryExpressionSyntax>())
            {
                current.UnionWith(Keeps(condition.Left));
                current.UnionWith(Keeps(condition.Right));
            }

            kept.IntersectWith(current);
        }
    }

    /// <summary>Returns the variables that make an expression infinite or NaN when they are.</summary>
    private IEnumerable<string> Keeps(ExpressionSyntax expression) => Unwrap(expression) switch
    {
        NameExpressionSyntax name => [name.Identifier.Text],
        UnaryExpressionSyntax { OperatorToken.Kind: TokenKind.Minus } negation => Keeps(negation.Operand),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star } binary => Keeps(binary.Left).Concat(Keeps(binary.Right)),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Slash } division => Keeps(division.Left),
        CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member.Text: "sqrt" or "abs" }, Arguments: [{ IsNamed: false } argument] } call when IsMathFunction(call) => Keeps(argument.Expression),
        _ => []
    };

    /// <summary>Writes a condition that both iterations need to go on.</summary>
    private bool TryWriteTwinCondition(ExpressionSyntax condition, string counter, PairScope scope, PairedSum paired)
    {
        if (IsLimit(condition, counter, scope.Names))
        {
            var limit = EmitExpression(condition, scope.Low);
            var comparison = (BinaryExpressionSyntax)condition;
            var other = EmitExpression(comparison.OperatorToken.Kind == TokenKind.Less ? comparison.Right : comparison.Left, scope.Low);
            if (!limit.Type.IsSameAs(VelaType.Bool) || BatchIndex(other) is null)
            {
                return false;
            }

            WriteExit($"!({limit.Code})");
            return true;
        }

        if (condition is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual } order
            || PairOf(order.Left, scope, paired) is not { } left || PairOf(order.Right, scope, paired) is not { } right)
        {
            return false;
        }

        // Infinity and NaN are not smaller than any number, so the loop ends with them, and the normal code finds the failure.
        var isLess = order.OperatorToken.Kind is TokenKind.Less or TokenKind.LessOrEqual;
        var (smaller, larger) = isLess ? (Tested(left, order.Left, true), Tested(right, order.Right, false)) : (Tested(right, order.Right, true), Tested(left, order.Left, false));
        var method = order.OperatorToken.Kind is TokenKind.Less or TokenKind.Greater ? "AreLess" : "AreLessOrEqual";
        WriteExit($"!VelaPairs.{method}({smaller}, {larger})");
        return true;

        // A variable can already have a number that is not finite, and the search for the tests counts on this one.
        string Tested(PairedValue value, ExpressionSyntax syntax, bool isSmaller) =>
            !scope.Names.Varies(syntax) || (isSmaller && IsNotNegative(syntax)) ? value.Code : NamePair(value with { IsComputed = true }, paired);

        void WriteExit(string test)
        {
            paired.Body.Add($"if ({test})");
            paired.Body.Add("{");
            paired.Body.Add("    break;");
            paired.Body.Add("}");
            paired.Body.Add(string.Empty);
        }
    }

    /// <summary>Whether a computed number is never negative, except when it is NaN.</summary>
    private bool IsNotNegative(ExpressionSyntax expression) => Unwrap(expression) switch
    {
        LiteralExpressionSyntax => true,
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Star } product when KeptElements.IsSame(product.Left, product.Right) => true,
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Plus or TokenKind.Star or TokenKind.Slash } binary => IsNotNegative(binary.Left) && IsNotNegative(binary.Right),
        CallExpressionSyntax { Callee: MemberAccessExpressionSyntax { Member.Text: "sqrt" or "abs" } } call => IsMathFunction(call),
        _ => false
    };

    private bool TryWriteTwinStep(TwinStep step, PairScope scope, PairedSum paired, Dictionary<string, string> states)
    {
        if (!EmitExpression(step.Value, scope.Low).Type.IsSameAs(VelaType.Double) || (step.Declaration is { } let && !HasType(let, VelaType.Double))
            || PairOf(step.Value, scope, paired) is not { } value)
        {
            return false;
        }

        if (step.Kind is { } kind)
        {
            if (kind is not (TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash))
            {
                return false;
            }

            var symbol = kind switch { TokenKind.Plus => "+", TokenKind.Minus => "-", TokenKind.Star => "*", _ => "/" };
            var operand = kind == TokenKind.Slash && value.IsComputed ? NamePair(value, paired) : value.Code;
            value = new PairedValue($"({states[step.Name]} {symbol} {operand})", true);
        }

        string name;
        if (step.Declaration is null)
        {
            name = states[step.Name];
            paired.Body.Add($"{name} = {value.Code};");
        }
        else
        {
            name = paired.Name("Pair");
            paired.Body.Add($"var {name} = {value.Code};");
            scope.Names.Values[step.Name] = new VectorValue(_ => name, false);
            if (!scope.Low.TryAdd(step.Name, new VariableSymbol(VelaType.Double, false, $"VelaPairs.Low({name})") { Name = step.Name })
                || !scope.High.TryAdd(step.Name, new VariableSymbol(VelaType.Double, false, $"VelaPairs.High({name})") { Name = step.Name }))
            {
                return false;
            }
        }

        if (step.NeedsTest)
        {
            paired.Body.Add($"{paired.Tests} |= {name} - {name};");
        }

        return true;
    }
}
