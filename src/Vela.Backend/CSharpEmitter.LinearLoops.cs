using System.Globalization;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>Writes the loops whose indexes the program tests once, and the normal loops that run when the tests do not pass.</summary>
/// <remarks>
/// The tests take as long as a few iterations. A <c>for</c> loop starts with them when it has enough numbers. Nobody knows how
/// many iterations a <c>while</c> loop has, or a loop with a <c>break</c>, and most of the time they are very few. Those start
/// with some iterations of the normal loop, and only the ones that have more get to the tests.
/// </remarks>
internal sealed partial class CSharpEmitter
{
    // Nobody knows how many iterations some loops have. They have these ones of the normal loop before the tests, one after the
    // other, unless the code of their body is longer than this.
    private const int FirstIterations = 2;

    private const int MaximumFirstCode = 1500;

    // With a longer body, the normal loop counts its iterations and makes the tests in this one.
    private const int IterationWithTests = 5;

    // The body is written twice, so a very long one is not worth it.
    private const int MaximumLinearCode = 40_000;

    private const string ElementAt = "global::System.Runtime.CompilerServices.Unsafe.Add";

    // The loop that is being written without the tests of its indexes.
    private LinearLoop? _linearLoop;

    /// <summary>What is known about a variable at one point of the function, or null when it is nothing.</summary>
    private sealed record KnownRange(VariableSymbol Variable, ValueRange? Range);

    /// <summary>Returns the copy of a <c>for</c> loop that does not test its indexes, or null when it is not worth it.</summary>
    /// <param name="isInside">Whether the code goes at the start of the body of the normal loop.</param>
    private string? LinearForText(HirFor loop, RangeExpressionSyntax range, LinearLoop linear, Scope scope, VariableSymbol variable, VelaType returnType, bool isInside) =>
        WithoutTrace(() =>
        {
            WriteLinearLoop(
                linear,
                (LinearHeader(linear), null),
                [LinearBinding(linear, variable)],
                loop.Body,
                range is { Step: null, IsInclusive: false } ? loop.Syntax.Identifier.Text : null,
                scope,
                returnType,
                after: isInside ? ["break;"] : null);
            return string.Empty;
        });

    /// <summary>
    /// Returns the indexes of a <c>while</c> loop and its copy that does not test them, or null when it has none that the program
    /// can test before it.
    /// </summary>
    /// <param name="before">What was known about the variables of the loop before the normal one was written.</param>
    /// <param name="isInside">Whether the code goes at the start of the body of the normal loop, where its condition is true.</param>
    private (LinearLoop Linear, string Text)? LinearWhileText(HirWhile loop, Scope scope, VelaType returnType, IReadOnlyList<KnownRange> before, bool isInside)
    {
        if (_diagnostics.HasErrors)
        {
            return null;
        }

        foreach (var (variable, range) in before)
        {
            scope.Forget(variable);
            if (range is { } values)
            {
                scope.SetFact(variable, values);
            }
        }

        var outerSums = EnterLoop(loop.Syntax, scope, scope, iterations: null);
        try
        {
            var linear = new LinearLoop("__velaLinear" + _rangeIdentifier.ToString(CultureInfo.InvariantCulture), null);
            HideAssigned(linear, loop.Syntax);
            FindCounters(loop.Syntax, linear, scope);
            if (linear.Counters.Count == 0 || LinearWhileText(loop, linear, scope, returnType, isInside) is not { } text)
            {
                return null;
            }

            _rangeIdentifier++;
            return (linear, text);
        }
        finally
        {
            LeaveLoop(outerSums, scope);
        }
    }

    private string? LinearWhileText(HirWhile loop, LinearLoop linear, Scope scope, VelaType returnType, bool isInside) =>
        WithoutTrace(() =>
        {
            var state = new LoopState();
            foreach (var (name, counter) in linear.Counters)
            {
                var value = new LoopLimit("(long)" + counter.Symbol.CSharpCode, 0);
                state[name] = counter.Grows ? new LoopInterval(value, null, IsWhole: true) : new LoopInterval(null, value, IsWhole: true);
            }

            linear.IsCondition = true;
            var body = FindLinearOfCondition(loop.Condition, linear, state, scope).Then;
            linear.IsCondition = false;
            _ = FindLinear(loop.Body, linear, body, scope);
            var used = linear.UsedCounters.ToArray();
            if (!IsWorthwhile(linear, loop.Syntax) || !TryAddTests(linear)
                // Each statement that changes one of them has to change the variable of this loop.
                || Array.Exists(used, counter => linear.Changes.Values.Count(change => linear.Counters[change.Counter] == counter) != counter.Statements))
            {
                return null;
            }

            // These tests go first, because they fail when the loop has few iterations left.
            var others = (linear.MinimumIterations - 1).ToString(CultureInfo.InvariantCulture);
            linear.Tests.InsertRange(0, used.Select(counter => body[counter.Form.Variable!]).Where(static interval => interval.HasLimits)
                .Select(interval => $"{interval.High!.Code} - {interval.Low!.Code} >= {others}"));

            var names = used.Select(static counter => counter.Symbol.CSharpCode).ToArray();
            try
            {
                foreach (var counter in used)
                {
                    counter.Symbol.CSharpCode = "(int)" + counter.Name;
                }

                _linearLoop = linear;
                var condition = EmitExpression(loop.Condition, scope).Code;
                foreach (var counter in used)
                {
                    counter.Symbol.CSharpCode = counter.Alias;
                }

                var bodyScope = new Scope(scope);
                Assume(loop.Condition, true, bodyScope);
                WriteLinearLoop(
                    linear,
                    isInside ? ("do", $"while ({condition});") : ($"while ({condition})", null),
                    [.. used.Select(static counter => $"int {counter.Alias} = (int){counter.Name};")],
                    loop.Body,
                    cursor: null,
                    bodyScope,
                    returnType,
                    [.. used.Zip(names, static (counter, name) => $"long {counter.Name} = {name};")],
                    [.. used.Zip(names, static (counter, name) => $"{name} = (int){counter.Name};"), .. isInside ? ["break;"] : Array.Empty<string>()]);
            }
            finally
            {
                foreach (var (counter, name) in used.Zip(names))
                {
                    counter.Symbol.CSharpCode = name;
                }
            }

            return string.Empty;
        });

    /// <summary>Whether the elements that a loop finds are most of its work, so a loop that ends soon can pay for the larger code.</summary>
    private static bool IsWorthwhile(LinearLoop linear, SyntaxNode loop)
    {
        // An element that repeats is only found once. One that changes has to wait for the memory anyway.
        var elements = linear.Elements.DistinctBy(static each => each.Value).ToArray();
        var changes = OperationTree.Walk(loop).OfType<AssignmentExpressionSyntax>().Select(static assignment => assignment.Target).OfType<IndexExpressionSyntax>()
            .Where(linear.Elements.ContainsKey).Select(target => linear.Elements[target]).Distinct().Count();
        var operations = elements.Sum(static each => OperationTree.Walk(each.Key.Index).Count(static node => node is BinaryExpressionSyntax));
        return elements.Length + operations > 1 && changes < elements.Length;
    }

    /// <summary>
    /// Runs an action that emits code only to look at it or to write the body again. Its lines are the result, unless the
    /// action returns null, and nothing else remains of it.
    /// </summary>
    private string? WithoutTrace(Func<string?> action)
    {
        var start = _writer.Length;
        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            return action() is null || _diagnostics.HasErrors || _writer.Length - start > MaximumLinearCode ? null : _writer.Since(start);
        }
        finally
        {
            _linearLoop = null;
            _writer.Truncate(start);
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }
    }

    /// <summary>Returns what is known here about the variables that a loop assigns.</summary>
    private static IReadOnlyList<KnownRange> RangesOfAssigned(SyntaxNode loop, Scope scope) =>
        [.. NamesAssigned(loop).Distinct(StringComparer.Ordinal).Select(name => scope.TryLookup(name, out var variable) ? variable : null).OfType<VariableSymbol>()
            .Select(variable => new KnownRange(variable, scope.TryGetFact(variable, out var range) ? range : null))];

    /// <summary>Whether the program can have the first iterations of a loop one after the other.</summary>
    /// <param name="bodyStart">Where the body of the normal loop starts, after its brace. It is the last thing that has been written.</param>
    private bool CanRepeatFirst(int bodyStart)
    {
        // Out of the loop, there is no other iteration to continue with.
        var body = _writer.Since(bodyStart);
        return body.Length <= MaximumFirstCode && !body.Contains("continue;", StringComparison.Ordinal);
    }

    /// <summary>Writes the tests of a loop, and after them the normal loop and the one without tests.</summary>
    /// <param name="loop">The loop without tests, in a block.</param>
    private void WriteTestedLoop(LinearLoop linear, string loop, string normalLoop)
    {
        if (linear.Range is { } range)
        {
            _writer.WriteLine(LastNumber(range));
        }

        // The normal loop goes first, so the processor finds it without a jump. It is the one of the loops with few iterations.
        _writer.WriteLine($"if (!{LinearCondition(linear)})");
        _writer.WriteLine("{");
        _writer.AppendGenerated(normalLoop);
        _writer.WriteLine("}");
        _writer.WriteLine("else");
        _writer.AppendGenerated(loop);
    }

    /// <summary>Writes the first iterations of the normal loop one after the other, and then the tests and the two loops.</summary>
    /// <param name="condition">The condition of the normal loop.</param>
    /// <param name="loop">The loop without tests, in a block.</param>
    /// <param name="start">Where the normal loop starts.</param>
    /// <param name="bodyStart">Where the body of the normal loop starts, after its brace.</param>
    /// <param name="cursor">The lines that give the cursor of a <c>for</c> loop its value and that go to the next one, or null.</param>
    private void WriteFirstIterations(string condition, LinearLoop linear, string loop, int start, int bodyStart, (string Declaration, string Advance)? cursor = null)
    {
        var (normalLoop, body) = (_writer.Since(start), _writer.Since(bodyStart));
        _writer.Truncate(start);

        // A break in the body leaves this block, which only runs once.
        _writer.WriteLine("do");
        _writer.WriteLine("{");
        for (var iteration = 0; iteration < FirstIterations; iteration++)
        {
            // The condition and the body can declare names, which are other ones each time.
            _writer.WriteLine("{");
            _writer.WriteLine($"if (!({condition})) break;");
            _writer.WriteLine("}");
            _writer.WriteLine("{");
            if (cursor is { } declared)
            {
                _writer.WriteLine(declared.Declaration);
            }

            // It has the brace that ends the normal loop.
            _writer.AppendGenerated(body);
            if (cursor is { } advanced)
            {
                _writer.WriteLine(advanced.Advance);
            }
        }

        WriteTestedLoop(linear, loop, normalLoop);
        _writer.WriteLine("}");
        _writer.WriteLine("while (false);");
    }

    /// <summary>Writes the tests and a loop at the start of the body of the normal one, which gets there after some iterations.</summary>
    /// <param name="loop">The loop without tests, in a block. It ends the normal one.</param>
    /// <param name="start">Where the normal loop starts.</param>
    /// <param name="bodyStart">Where the body of the normal loop starts, after its brace.</param>
    private void WriteLoopInside(LinearLoop linear, string loop, int start, int bodyStart)
    {
        var body = _writer.Since(bodyStart);
        _writer.Truncate(bodyStart);
        var iterations = linear.Prefix + "Iterations";
        _writer.WriteLine($"if (unchecked(--{iterations}) == 0)");
        _writer.WriteLine("{");
        if (linear.Range is { } range)
        {
            _writer.WriteLine(LastNumber(range));
        }

        _writer.WriteLine($"if ({LinearCondition(linear)})");
        _writer.AppendGenerated(loop);
        _writer.WriteLine("}");

        // The two bodies have variables with the same names. The brace that ends the normal loop closes this block.
        _writer.WriteLine("{");
        _writer.AppendGenerated(body);
        _writer.WriteLine("}");
        _writer.Insert(start, $"int {iterations} = {IterationWithTests.ToString(CultureInfo.InvariantCulture)};{Environment.NewLine}");
    }

    /// <summary>Writes a loop that uses the elements directly, in a block.</summary>
    /// <param name="ends">The line that starts the loop, and the one that ends it if it needs one.</param>
    /// <param name="bindings">The lines that declare the variables of the loop.</param>
    /// <param name="cursor">The variable of a loop over consecutive numbers, or null.</param>
    /// <param name="before">The lines that declare what the loop needs.</param>
    /// <param name="after">The lines that follow the loop.</param>
    private void WriteLinearLoop(
        LinearLoop linear, (string First, string? Last) ends, string[] bindings, BlockSyntax body, string? cursor, Scope scope, VelaType returnType, string[]? before = null, string[]? after = null)
    {
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var line in (before ?? []).Concat(LinearDeclarations(linear)))
        {
            _writer.WriteLine(line);
        }

        _writer.WriteLine(ends.First);
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var binding in bindings)
        {
            _writer.WriteLine(binding);
        }

        WriteListsAhead(body, cursor, scope);
        _linearLoop = linear;
        _loopDepth++;
        _ = EmitBlock(body, scope, returnType, isTailBlock: false);
        _loopDepth--;
        _writer.Unindent();
        _writer.WriteLine("}");
        if (ends.Last is { } final)
        {
            _writer.WriteLine(final);
        }

        foreach (var line in after ?? [])
        {
            _writer.WriteLine(line);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>Returns the declaration of the last value of a loop. If only the program knows the step, it can be a little after it.</summary>
    private static string LastNumber(LinearRange range)
    {
        var last = $"(long){range.End}{(range.IsInclusive ? string.Empty : range.IsForward ? " - 1" : " + 1")}";
        return range.Step is { } step and not (1 or -1)
            ? $"long {range.Last} = {range.First} + (({last} - {range.First}) / {LinearIndex.Literal(step)} * {LinearIndex.Literal(step)});"
            : $"long {range.Last} = {last};";
    }

    /// <summary>Returns the condition that shows that the elements of a loop exist, which computes with 64 bits.</summary>
    private static string LinearCondition(LinearLoop linear) =>
        $"unchecked({string.Join(" && ", linear.Range is { } range ? linear.Tests.Prepend(EnoughNumbers(range, linear.MinimumIterations - 1)) : linear.Tests)})";

    /// <summary>Returns the test that a loop has enough iterations.</summary>
    /// <param name="others">How many iterations there have to be after the first one.</param>
    private static string EnoughNumbers(LinearRange range, int others)
    {
        var distance = range.IsForward ? $"{range.Last} - {range.First}" : $"{range.First} - {range.Last}";
        return range.Step is { } step
            ? $"{distance} >= {(Math.Abs(step) * others).ToString(CultureInfo.InvariantCulture)}"
            : $"{distance} >= {(range.IsForward ? others : -others).ToString(CultureInfo.InvariantCulture)}L * {range.StepCode}";
    }

    /// <summary>Returns the lines before the loop. The references are to elements that the tests have found.</summary>
    private static IEnumerable<string> LinearDeclarations(LinearLoop linear)
    {
        foreach (var (each, number) in linear.Bases.Select(static (each, number) => (each, number)))
        {
            if (each.Start is { } start)
            {
                yield return $"long {start} = unchecked({(linear.Range is { } range ? each.Form.Code(range.First) : each.Form.Fixed.Code)});";
            }

            if (linear.Range is null && each.Form is { Variable: not null, Slope.Constant: not 1 })
            {
                yield return $"long {linear.Name("Slope", number)} = unchecked({each.Form.Slope.Code});";
            }
        }

        foreach (var row in linear.Rows.DistinctBy(linear.ReferenceOf))
        {
            yield return $"ref var {linear.ReferenceOf(row)} = ref VelaLoops.Element({row.Items}, {(row.Anchor is { } anchor ? Moved(row.Base.Start!, anchor) : "0")});";
        }

        foreach (var each in Moving(linear))
        {
            yield return $"long {each.Position}Step = unchecked(({each.Form.Slope.Code}) * {(linear.Range!.Step is { } step ? LinearIndex.Literal(step) : linear.Range.StepCode)});";
        }
    }

    /// <summary>Returns one index of a <c>for</c> loop for each amount other than its step by which an iteration changes some of them.</summary>
    private static IEnumerable<LinearBase> Moving(LinearLoop linear) => linear.Range is null ? []
        : linear.Bases.Where(each => each.Position is { } position && position != linear.Position).DistinctBy(static each => each.Position);

    /// <summary>Returns the line that starts a <c>for</c> loop, which counts from zero.</summary>
    private static string LinearHeader(LinearLoop linear)
    {
        var range = linear.Range!;
        var moving = Moving(linear).ToArray();
        var (position, end) = (linear.Position, linear.Position + "End");
        var declared = string.Concat(moving.Select(static each => $", {each.Position} = 0"));

        // The last one can be after the end of the array, or anywhere when no iteration uses its elements.
        var advanced = string.Concat(moving.Select(static each => $", {each.Position} = unchecked({each.Position} + {each.Position}Step)"));
        var advance = range.Step switch
        {
            1 => position + "++",
            { } step => $"{position} += {step.ToString(CultureInfo.InvariantCulture)}",
            _ => $"{position} += {range.StepCode}"
        };
        return $"for (long {position} = 0, {end} = {range.Last} - {range.First}{(range.IsForward ? " + 1" : " - 1")}{declared}; {position} {(range.IsForward ? "<" : ">")} {end}; {advance}{advanced})";
    }

    /// <summary>Returns the line that declares the variable of a <c>for</c> loop.</summary>
    private static string LinearBinding(LinearLoop linear, VariableSymbol variable) => $"int {variable.CSharpCode} = (int)({linear.Range!.Start} + {linear.Position});";

    /// <summary>Returns the code of an element that the tests before the loop have found, or null for any other one.</summary>
    private string? LinearElement(SyntaxNode source)
    {
        if (_linearLoop is not { } linear || source is not IndexExpressionSyntax index || !linear.Elements.TryGetValue(index, out var element))
        {
            return null;
        }

        var (row, offset) = element;
        var distance = row.Anchor is not { } anchor ? row.Base.CodeOf(offset)
            : row.Base.Position is { } position ? Moved(position, offset - anchor)
            : (offset - anchor).ToString(CultureInfo.InvariantCulture);
        return $"{ElementAt}(ref {linear.ReferenceOf(row)}, (nint)({distance}))";
    }

    /// <summary>Returns the reading of an element that exists, which can keep the code that repeats it after a failure.</summary>
    private static ExpressionResult LinearRead(ExpressionResult read, string element, VelaType collection)
    {
        if (IsReal(read.Type) && read.Pure is { MayBeMissing: false })
        {
            // An assignment that waits for a test has the value of this element.
            return read;
        }

        return read with
        {
            Code = element,
            CheckedCode = read.CheckedCode,
            Pure = IsReal(read.Type) ? new PureValue(element) { Reads = read.Pure?.Reads ?? [collection + "[]"] } : null
        };
    }

    /// <summary>Returns the value of a variable of the body that is an index, when the tests before the loop have shown that it fits.</summary>
    private ExpressionResult LinearValue(ExpressionSyntax initializer, ExpressionResult value)
    {
        if (_linearLoop is not { } linear || !linear.Values.TryGetValue(initializer, out var known))
        {
            return value;
        }

        var code = $"(int)({known.Base.CodeOf(known.Offset)})";
        return value with { Code = code, CheckedCode = value.CheckedCode, Pure = new PureValue(code), Wide = null, Whole = null };
    }

    /// <summary>Writes a statement that changes a counter of the loop, or returns false for any other one.</summary>
    private bool TryWriteCounter(ExpressionResult assignment, SyntaxNode source)
    {
        if (_linearLoop is not { } linear || source is not AssignmentExpressionSyntax change || !linear.Changes.TryGetValue(change, out var known))
        {
            return false;
        }

        var counter = linear.Counters[known.Counter];
        if (!linear.UsedCounters.Contains(counter))
        {
            return false;
        }

        FlushGroup();
        if (known.IsTested)
        {
            _writer.WriteLine($"{counter.Name} = {Moved(counter.Name, known.Distance)};");
            _writer.WriteLine($"{counter.Alias} = (int){counter.Name};");
        }
        else
        {
            _writer.WriteLine($"{assignment.Code};");
            _writer.WriteLine($"{counter.Name} = {counter.Alias};");
        }

        return true;
    }
}
