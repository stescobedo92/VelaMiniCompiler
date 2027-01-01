using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a loop that adds to the same elements in every iteration, as the second loop of a product of matrices does, so
/// that four iterations go over the elements together. The processor then reads and writes each element once for the four.
/// It goes before the normal loop, which finishes the work and reports the failures.
/// </summary>
/// <remarks>
/// The additions of an element keep their order, so the result is the same. A number that is not finite stays so whatever is
/// added to it, which is why one test of the elements at the end of many iterations finds every failure. The elements then
/// get their old values back, and the normal loop repeats those iterations.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    private const int JoinedIterations = 4;
    private const int JoinedVectors = 2;

    // With more operations than this for each element of an iteration, the values of four do not fit in the registers.
    private const int MaximumJoinedOperations = 4;

    // The vector that stands for the elements that remain after the last block, which are computed one by one.
    private const int SingleElement = -1;

    // Whether the loop that is being written only runs when its rows are too short for vectors.
    private bool _hasShortRows;

    /// <summary>One of the iterations that run together.</summary>
    private sealed class JoinedIteration(string cursor, Scope scope)
    {
        public string Cursor { get; } = cursor;

        public Scope Scope { get; } = scope;

        public IndexSizes Sizes { get; } = new();

        public List<string> Setup { get; } = [];

        public List<string> Conditions { get; } = [];
    }

    /// <summary>The parts of a loop that does its first iterations in groups of four.</summary>
    /// <param name="Name">The name of a function for the work.</param>
    /// <param name="Type">The C# type of the elements.</param>
    /// <param name="Start">The C# variable with the first value of the loop, which the work advances.</param>
    /// <param name="End">The C# variable with the end of the loop.</param>
    /// <param name="First">The C# variable with the first element of each iteration.</param>
    /// <param name="Count">The C# variable with the number of elements of each iteration.</param>
    /// <param name="Setup">The lines that declare the last two.</param>
    private sealed record JoinedLoop(string Name, string Type, string Start, string End, string First, string Count, List<string> Setup, List<string> Work);

    /// <summary>Returns the parts of a loop that does the first iterations in groups of four, or null if the loop does something else.</summary>
    /// <param name="start">The C# variable with the first value of the loop, which the lines advance.</param>
    /// <param name="end">The C# variable with the end of the loop, which is not part of it.</param>
    private JoinedLoop? JoinedLoopOf(HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, string identifier, string start, string end)
    {
        if (_semantic is not null || range.Step is not null || range.IsInclusive || !variable.Type.IsSameAs(VelaType.Int)
            || loop.Body.Statements is not [.., ForStatementSyntax { IsDestructuring: false, Collection: RangeExpressionSyntax { Step: null, IsInclusive: false } elements } inner]
            || inner.Body.Statements is not [.., ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { EqualsToken.Kind: TokenKind.PlusEquals or TokenKind.MinusEquals, Target: IndexExpressionSyntax target } sum }]
            || !IsPlainArithmetic(target) || !IsPlainArithmetic(sum.Value) || !IsPlainArithmetic(elements.Start) || !IsPlainArithmetic(elements.End))
        {
            return null;
        }

        var declarations = loop.Body.Statements.SkipLast(1).ToArray();

        // The names with another value in each iteration.
        var name = loop.Syntax.Identifier.Text;
        var varying = new HashSet<string>(StringComparer.Ordinal) { name };
        foreach (var statement in declarations.Concat(inner.Body.Statements.SkipLast(1)))
        {
            if (statement is not LetStatementSyntax let || !IsPlainArithmetic(let.Initializer))
            {
                return null;
            }

            if (Mentions(let.Initializer))
            {
                _ = varying.Add(let.Identifier.Text);
            }
        }

        if (Mentions(target) || Mentions(elements))
        {
            return null;
        }

        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            var prefix = "__velaJoined" + identifier;
            var iterations = new JoinedIteration[JoinedIterations];
            foreach (var index in Enumerable.Range(0, JoinedIterations))
            {
                var cursor = $"{prefix}_{index.ToString(CultureInfo.InvariantCulture)}";
                iterations[index] = new JoinedIteration(cursor, IterationScope(scope, name, variable, cursor));
            }

            var reads = new HashSet<string>(StringComparer.Ordinal);
            foreach (var let in declarations.Cast<LetStatementSyntax>())
            {
                if (iterations.Any(iteration => !DeclareJoinedValue(let, iteration, reads)))
                {
                    return null;
                }
            }

            return WriteJoinedLoop(inner, elements, target, sum, iterations, reads, prefix, start, end);
        }
        finally
        {
            Intermediate.IsRecording = wasRecording;
        }

        bool Mentions(SyntaxNode node) => OperationTree.Walk(node).Any(child => child is NameExpressionSyntax used && varying.Contains(used.Identifier.Text));
    }

    /// <summary>
    /// Returns a loop with its long rows in a function of its own, or null when it would need something that only the place of the
    /// loop has.
    /// </summary>
    /// <remarks>
    /// The work with vectors needs all the registers. In the same function, .NET would take them from the loop that goes element by
    /// element too, which is the only one that runs when the matrices are very small.
    /// </remarks>
    /// <param name="normalLoop">The loop without this optimization.</param>
    /// <param name="header">The first line of the loop.</param>
    /// <param name="binding">The line that gives its value to the variable of the loop.</param>
    private string? SeparateJoinedLoop(JoinedLoop joined, HirFor loop, Scope scope, VelaType returnType, string normalLoop, string header, string binding)
    {
        if (_hasClosures || _isEmittingAsyncFunction || _currentObject is not null)
        {
            return null;
        }

        var text = string.Join('\n', joined.Work) + normalLoop;
        List<(string Type, string Name)> parameters = [("int", joined.Start), ("int", joined.End), ("int", joined.First), ("long", joined.Count)];
        foreach (var variable in scope.VisibleVariables())
        {
            if (variable.Items is { } items && UsesName(text, items))
            {
                parameters.Add((CSharpType(variable.Type.TypeArguments[0]) + "[]", items));
            }

            if (variable.Name != loop.Syntax.Identifier.Text && IsCSharpName(variable.CSharpCode) && UsesName(text, variable.CSharpCode))
            {
                if (variable.Value is not null || variable.Place != ListPlace.Own || HasUnknown(variable.Type))
                {
                    return null;
                }

                parameters.Add((CSharpType(variable.Type), variable.CSharpCode));
            }
        }

        // A name that the function has declared before is something that these variables do not explain.
        var before = GeneratedNames().Matches(_writer.Since(_functionStart)).Select(static name => name.Value).ToHashSet(StringComparer.Ordinal);
        before.ExceptWith(parameters.Select(static parameter => parameter.Name));
        if (GeneratedNames().Matches(text).Any(name => before.Contains(name.Value)))
        {
            return null;
        }

        var start = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        _hasShortRows = true;
        _loopDepth++;
        try
        {
            foreach (var line in joined.Setup)
            {
                _writer.WriteLine(line);
            }

            _writer.WriteLine($"if (VelaLoops.HasRows<{joined.Type}>({joined.Start}, {joined.End}, {joined.Count}))");
            _writer.WriteLine("{");
            _writer.WriteLine($"    {joined.Start} = {joined.Name}({string.Join(", ", parameters.Select(static parameter => parameter.Name))});");
            _writer.WriteLine("    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
            _writer.WriteLine($"    int {joined.Name}({string.Join(", ", parameters.Select(static parameter => $"{parameter.Type} {parameter.Name}"))})");
            _writer.WriteLine("    {");
            foreach (var line in joined.Work)
            {
                _writer.WriteLine(line);
            }

            _writer.WriteLine();
            _writer.AppendGenerated(normalLoop);
            _writer.WriteLine($"        return {joined.End};");
            _writer.WriteLine("    }");
            _writer.WriteLine("}");
            _writer.WriteLine();
            _writer.WriteLine(header);
            _writer.WriteLine("{");
            _writer.Indent();
            _writer.WriteLine(binding);
            _ = EmitBlock(loop.Body, scope, returnType, isTailBlock: false);
            _writer.Unindent();
            _writer.WriteLine("}");
            return _writer.Since(start);
        }
        finally
        {
            _loopDepth--;
            _hasShortRows = false;
            _writer.Truncate(start);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Writes a loop again so that it does its first iterations in groups of four, if it only adds to the same elements.</summary>
    /// <param name="loopStart">Where the text of the loop without this optimization starts, which goes to the end.</param>
    private bool TryJoinIterations(
        HirFor loop, RangeExpressionSyntax range, Scope scope, VariableSymbol variable, VelaType returnType, string identifier,
        string start, string end, int loopStart, string header, string binding)
    {
        if (JoinedLoopOf(loop, range, scope, variable, identifier, start, end) is not { } joined)
        {
            return false;
        }

        var normalLoop = _writer.Since(loopStart);
        _writer.Truncate(loopStart);
        if (SeparateJoinedLoop(joined, loop, scope, returnType, normalLoop, header, binding) is { } separate)
        {
            _writer.AppendGenerated(separate);
            return true;
        }

        foreach (var line in joined.Setup.Concat(joined.Work).Append(string.Empty))
        {
            _writer.WriteLine(line);
        }

        _writer.AppendGenerated(normalLoop);
        return true;
    }

    [GeneratedRegex("__vela[A-Za-z0-9_]+")]
    private static partial Regex GeneratedNames();

    /// <summary>Declares a value that an iteration computes before its elements.</summary>
    /// <param name="reads">The collections that the values come from. The loop cannot change them.</param>
    private bool DeclareJoinedValue(LetStatementSyntax let, JoinedIteration iteration, HashSet<string> reads)
    {
        var name = let.Identifier.Text;
        var value = EmitExpression(let.Initializer, iteration.Scope);
        if (!HasType(let, value.Type))
        {
            return false;
        }

        if (value.Type.IsSameAs(VelaType.Int))
        {
            if (ElementIndex(value) is null || !iteration.Sizes.TryAdd(name, let.Initializer))
            {
                return false;
            }

            RequireNoOverflow(value, iteration.Conditions);
            return iteration.Scope.TryAdd(name, new VariableSymbol(value.Type, false, name) { Name = name, Value = value });
        }

        if (!IsReal(value.Type))
        {
            return false;
        }

        var type = CSharpType(value.Type);
        var variable = $"{iteration.Cursor}_{name}";
        if (let.Initializer is IndexExpressionSyntax element && JoinedCollection(element.Receiver, value.Type, iteration.Scope) is { } collection
            && ElementIndex(EmitExpression(element.Index, iteration.Scope)) is { } place)
        {
            _ = reads.Add(collection);
            iteration.Setup.Add($"{type} {variable} = VelaLoops.Read({collection}, {place});");
        }
        else
        {
            if (PureOf(value) is not { Kept.Count: 0 } pure)
            {
                return false;
            }

            // A function of the program can read an array that no expression here names.
            var indexes = OperationTree.Walk(let.Initializer).OfType<IndexExpressionSyntax>().ToArray();
            if (pure.Reads.Count(static read => read.EndsWith("[]", StringComparison.Ordinal)) > indexes.Length)
            {
                return false;
            }

            foreach (var index in indexes)
            {
                if (JoinedCollection(index.Receiver, EmitExpression(index, iteration.Scope).Type, iteration.Scope) is not { } read)
                {
                    return false;
                }

                _ = reads.Add(read);
            }

            foreach (var step in pure.Steps)
            {
                iteration.Setup.Add($"{step.Type} {step.Name} = {step.Code};");
                iteration.Conditions.Add($"VelaNumeric.IsFinite({step.Name})");
            }

            iteration.Setup.Add($"{type} {variable} = {pure.Code};");
        }

        iteration.Conditions.Add($"VelaNumeric.IsFinite({variable})");
        return iteration.Scope.TryAdd(name, new VariableSymbol(value.Type, false, variable) { Name = name });
    }

    /// <summary>Returns the code for a collection of real numbers that is a variable, a field or a row of another collection.</summary>
    private string? JoinedCollection(ExpressionSyntax receiver, VelaType element, Scope scope) =>
        IsReal(element) ? VectorCollection(receiver, new VectorLoop(string.Empty, string.Empty, scope, scope) { Element = element }) : null;

    private JoinedLoop? WriteJoinedLoop(
        ForStatementSyntax inner, RangeExpressionSyntax elements, IndexExpressionSyntax target, AssignmentExpressionSyntax sum,
        JoinedIteration[] iterations, HashSet<string> reads, string prefix, string start, string end)
    {
        var scope = iterations[0].Scope;
        var from = EmitExpression(elements.Start, scope);
        var to = EmitExpression(elements.End, scope);
        if (BatchIndex(from) is not { } fromCode || BatchIndex(to) is not { } toCode)
        {
            return null;
        }

        var (first, last, count, position) = (prefix + "First", prefix + "Last", prefix + "Count", prefix + "Position");
        var least = RangeOf(from).Min;
        var symbol = new VariableSymbol(VelaType.Int, false) { Range = new ValueRange(least, Math.Max(least, RangeOf(to).Max - 1)).Intersect(ValueRange.Int) };
        var written = ElementsOf(iterations[0], "Target");
        if (!DeclareIterationValues(inner.Body, written) || written.Values.Count > 0
            || EmitExpression(target.Receiver, written.First).Type.TypeArguments is not [var element] || !IsReal(element))
        {
            return null;
        }

        // The variables can have another value in each iteration, which tests its own.
        written.Conditions.Clear();
        written.Element = element;
        if (VectorWindow(target, written) is not { } place)
        {
            return null;
        }

        var type = CSharpType(element);
        List<string> setup = [];
        List<string> conditions = [];
        List<string> references = [];
        var results = new VectorValue[iterations.Length];
        foreach (var (index, iteration) in iterations.Index())
        {
            var vector = ElementsOf(iteration, index.ToString(CultureInfo.InvariantCulture));
            vector.Element = element;
            vector.Target = written.Target;
            vector.Written = written.Written;
            vector.IsJoined = true;
            if (!DeclareIterationValues(inner.Body, vector) || VectorOf(sum.Value, vector) is not { } value || vector.Tests.Count > 0 || vector.Operations > MaximumJoinedOperations)
            {
                return null;
            }

            results[index] = value;
            setup.Add($"int {iteration.Cursor} = {start} + {index.ToString(CultureInfo.InvariantCulture)};");
            setup.AddRange([.. iteration.Setup, .. vector.Setup]);
            conditions.AddRange([.. iteration.Conditions, .. vector.Conditions]);
            references.AddRange(vector.References);
        }

        var operation = sum.EqualsToken.Kind == TokenKind.PlusEquals ? "+" : "-";
        string Sum(int lane) => results.Aggregate(WindowVector(place, written)(lane), (total, value) => $"({total} {operation} {value.Code(lane)})");
        var (saved, before, stop, block) = (prefix + "Saved", prefix + "Before", prefix + "Stop", $"{JoinedVectors.ToString(CultureInfo.InvariantCulture)} * global::System.Numerics.Vector<{type}>.Count");
        var lanes = Enumerable.Range(0, JoinedVectors).ToArray();
        var group = JoinedIterations.ToString(CultureInfo.InvariantCulture);

        // A collection that depends on the iteration, such as a row, is only known inside the loop.
        foreach (var read in reads.Order(StringComparer.Ordinal))
        {
            (read.Contains(prefix, StringComparison.Ordinal) ? conditions : written.Conditions).Add($"VelaLoops.AreApart({written.Target}, VelaLoops.All({read}))");
        }

        // An iteration that adds the same number to all the elements has nothing to test.
        string[] test = conditions.Count == 0
            ? []
            : [$"                if (!({string.Join(" && ", conditions)}))", "                {", "                    break;", "                }", string.Empty];
        string[] note = written.WrittenList is null
            ? []
            : [$"            if ({start} > {before})", "            {", $"                VelaLoops.NoteChange({written.WrittenList});", "            }", string.Empty];
        List<string> work =
        [
            $"if (VelaLoops.CanJoin<{type}>({start}, {end}, {count}))",
            "{",
            $"    int {last} = (int)({first} + {count} - 1);",
            .. written.Setup.Select(static line => "    " + line),
            $"    if ({string.Join(" && ", written.Conditions)})",
            "    {",
            .. written.References.Select(static line => "        " + line),
            $"        {type}[] {saved} = VelaBatch.Saved<{type}>({written.Target}.Length);",
            $"        while ((long){end} - {start} >= {group})",
            "        {",
            $"            {written.Target}.CopyTo({saved});",
            $"            int {before} = {start};",
            $"            int {stop} = VelaLoops.JoinedEnd({start}, {end}, {count});",
            $"            for (; {start} < {stop}; {start} += {group})",
            "            {",
            .. setup.Select(static line => "                " + line),
            .. test,
            .. references.Select(static line => "                " + line),
            $"                nint {position} = 0;",
            $"                for (; {position} <= (nint){count} - {block}; {position} += {block})",
            "                {",
            .. lanes.Select(lane => $"                    var {prefix}Sum{lane.ToString(CultureInfo.InvariantCulture)} = {Sum(lane)};"),
            .. lanes.Select(lane => $"                    VelaLoops.Store({prefix}Sum{lane.ToString(CultureInfo.InvariantCulture)}, ref {place}, {position}, {lane.ToString(CultureInfo.InvariantCulture)});"),
            "                }",
            string.Empty,
            $"                for (; {position} < (nint){count}; {position}++)",
            "                {",
            $"                    VelaLoops.At(ref {place}, {position}) = {Sum(SingleElement)};",
            "                }",
            "            }",
            string.Empty,
            $"            if (!VelaLoops.AreFinite({written.Target}))",
            "            {",
            $"                {saved}.AsSpan(0, {written.Target}.Length).CopyTo({written.Target});",
            $"                {start} = {before};",
            "                break;",
            "            }",
            string.Empty,
            .. note,
            $"            if ({start} < {stop})",
            "            {",
            "                break;",
            "            }",
            "        }",
            string.Empty,
            $"        VelaBatch.Release({saved});",
            "    }",
            "}"
        ];
        return new JoinedLoop(prefix, type, start, end, first, count, [$"int {first} = {fromCode};", $"long {count} = (long){toCode} - {first};"], work);

        VectorLoop ElementsOf(JoinedIteration iteration, string suffix)
        {
            var name = inner.Identifier.Text;
            return new VectorLoop($"{prefix}_{suffix}", name, IterationScope(iteration.Scope, name, symbol, first), IterationScope(iteration.Scope, name, symbol, last), count, position)
            {
                Sizes = new IndexSizes(iteration.Sizes)
            };
        }
    }
}
