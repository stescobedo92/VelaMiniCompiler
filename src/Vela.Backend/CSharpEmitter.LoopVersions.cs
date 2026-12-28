using System.Globalization;
using System.Text.RegularExpressions;
using Vela.Backend.Optimization;
using Vela.Backend.Semantics;
using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>
/// Writes a second version of the loops whose jumps depend on the data, with fewer of them. It is much faster when the processor
/// cannot guess those jumps, and slower when it can, so the program chooses while it runs. See <c>VelaForecast</c>.
/// </summary>
internal sealed partial class CSharpEmitter
{
    private const string BodyForecasts = "__velaForecasts";

    // A forecast watches two places. The second version makes a large loop larger, and .NET stops expanding the methods of the
    // runtime in a function that has too many of them.
    private const int MaximumPlaces = 2;
    private const int MaximumVersionNodes = 200;
    private const int MaximumBodyVersions = 7;
    private const int MaximumAttempts = 64;

    // A loop with fewer iterations than this is not worth a look at the forecast.
    private const int LeastIterations = 4;

    // The loop around the statement that is being written, and the function of both.
    private LoopShape? _loop;
    private BodyShape _shape = new(null);

    /// <summary>How a value changes from one iteration of a loop to the next one.</summary>
    private enum Pace
    {
        /// <summary>It is the same.</summary>
        Fixed,

        /// <summary>It is the next or the previous number.</summary>
        Step,

        /// <summary>Nothing is known about it.</summary>
        Any
    }

    /// <summary>What the emitter needs to know about the body of a function, a lambda or the script.</summary>
    private sealed class BodyShape(string? name)
    {
        /// <summary>Gets the name of the function, or null in a lambda and in the script.</summary>
        public string? Name { get; } = name;

        /// <summary>Gets the loops with two versions. Writing a loop again uses the same forecast.</summary>
        public List<SyntaxNode> Loops { get; } = [];

        /// <summary>Gets or sets how many times a loop has looked for its second version.</summary>
        public int Attempts { get; set; }
    }

    /// <summary>A piece of the normal version of a loop that is different in the second one.</summary>
    /// <param name="Normal">The code of the normal version.</param>
    /// <param name="Cost">How many wrong guesses in 128 iterations pay for the work of the other code.</param>
    /// <param name="Least">How many elements the loop needs in front of it. With fewer, the processor often learns their order.</param>
    /// <param name="Write">Returns the other code. It takes the variable with the forecast and the number of the place in it.</param>
    private sealed record GuessedPlace(string Normal, int Cost, int Least, Func<string, int, string> Write);

    /// <summary>What the emitter finds in a loop while it writes the normal version.</summary>
    private sealed class LoopShape(StatementSyntax syntax)
    {
        private Dictionary<string, Pace>? _paces;

        public StatementSyntax Syntax { get; } = syntax;

        /// <summary>Gets the places whose jumps depend on the data.</summary>
        public List<GuessedPlace> Places { get; } = [];

        /// <summary>Gets or sets the place of this loop in the one around it, when all it does is move an index over elements.</summary>
        public GuessedPlace? Scan { get; set; }

        /// <summary>Gets or sets a value indicating whether another loop is inside, which is the one that takes the time.</summary>
        public bool HasLoop { get; set; }

        /// <summary>Gets or sets a value indicating whether it uses real numbers.</summary>
        public bool HasReals { get; set; }

        /// <summary>Returns how a variable changes from one iteration to the next one.</summary>
        public Pace PaceOf(string name) => (_paces ??= FindPaces()).GetValueOrDefault(name, Pace.Fixed);

        private Dictionary<string, Pace> FindPaces()
        {
            var paces = new Dictionary<string, Pace>(StringComparer.Ordinal);
            foreach (var node in OperationTree.Walk(Syntax))
            {
                if (node is AssignmentExpressionSyntax { Target: NameExpressionSyntax target } assignment)
                {
                    paces[target.Identifier.Text] = StepOf(assignment) is 1 or -1 && !paces.ContainsKey(target.Identifier.Text) ? Pace.Step : Pace.Any;
                }
            }

            if (Syntax is ForStatementSyntax counted)
            {
                paces[counted.Identifier.Text] = counted.Collection is RangeExpressionSyntax { Step: null } ? Pace.Step : Pace.Any;
            }

            return paces;
        }
    }

    private void EmitLoop(HirStatement statement, Scope scope, VelaType returnType)
    {
        var outer = _loop;
        var loop = _loop = new LoopShape(statement.Source);
        if (statement is HirWhile conditional)
        {
            EmitWhile(conditional, scope, returnType);
        }
        else
        {
            EmitFor((HirFor)statement, scope, returnType);
        }

        _loop = outer;
        if (outer is not null)
        {
            outer.HasReals |= loop.HasReals;
            outer.HasLoop |= loop.Scan is null;
            if (loop.Scan is { } scan)
            {
                outer.Places.Add(scan);
            }
        }
    }

    /// <summary>Whether the code that is being written can be part of a loop with two versions.</summary>
    private bool CanHaveVersions() =>
        _functionStructs is not null && _semantic is null && !_hasClosures && !_isEmittingAsyncFunction && _keptLoop is null && _group is null;

    /// <summary>
    /// Adds the second version of the loop that has just been written. It is in a function of its own, which ends the loop too,
    /// so the normal version keeps its code and all the registers.
    /// </summary>
    /// <remarks>
    /// A loop that calls the function where it is starts very often, and the call has already taken the registers. So both
    /// versions are in the same function, and the normal one goes on where the other one stops.
    /// </remarks>
    /// <param name="start">The place of the normal version, which starts with the header.</param>
    /// <param name="header">The first line of the normal version.</param>
    /// <param name="counter">The declaration of the counter of a <c>for</c>, or null in a <c>while</c>.</param>
    /// <param name="test">The condition of the loop.</param>
    /// <param name="advance">What a <c>for</c> does after each iteration.</param>
    /// <param name="bounds">The variables that the emitter declared for this loop.</param>
    private void AddSecondVersion(int start, string header, string? counter, string test, string advance, Scope scope, params (string Type, string Name)[] bounds)
    {
        // With real numbers, the loops that the processor guesses well were up to 29% slower, which the forecast does not expect.
        if (_loop is not { HasLoop: false, HasReals: false, Places.Count: > 0 } loop || !CanHaveVersions() || _diagnostics.HasErrors)
        {
            return;
        }

        // When the second version ends the loop, the normal one tests the condition again.
        if (loop.Syntax is WhileStatementSyntax { Condition: var condition } && !OperationTree.Walk(condition).All(HasNoEffects))
        {
            return;
        }

        var nodes = OperationTree.Walk(loop.Syntax).Take(MaximumVersionNodes + 1).ToList();
        if (nodes.Count > MaximumVersionNodes || nodes.Any(static node => node is BreakStatementSyntax or ReturnStatementSyntax))
        {
            return;
        }

        // Looking for the variables of a loop reads the function again, so there is a limit for the loops that fail too.
        var number = _shape.Loops.FindIndex(other => ReferenceEquals(other, loop.Syntax));
        if ((number < 0 && _shape.Loops.Count == MaximumBodyVersions) || _shape.Attempts++ >= MaximumAttempts)
        {
            return;
        }

        var normal = _writer.Since(start);
        var body = normal[(normal.IndexOf(header, StringComparison.Ordinal) + header.Length + Environment.NewLine.Length)..];
        var places = loop.Places.DistinctBy(static place => place.Normal).Where(place => body.Contains(place.Normal, StringComparison.Ordinal)).ToList();
        var isSeparate = !nodes.Any(CallsItself);
        var parameters = isSeparate ? ParametersOf(normal, nodes, scope, bounds) : [];
        if (places.Count is 0 or > MaximumPlaces || parameters is null)
        {
            return;
        }

        if (LengthOf(loop.Syntax, bounds, scope) is not { } length)
        {
            return;
        }

        var least = places.Max(static place => place.Least);
        var races = least == 0;

        if (number < 0)
        {
            number = _shape.Loops.Count;
            _shape.Loops.Add(loop.Syntax);
        }

        var identifier = number.ToString(CultureInfo.InvariantCulture);
        var forecast = "__velaForecast" + identifier;
        var enough = places.Sum(static place => place.Cost).ToString(CultureInfo.InvariantCulture);
        var other = body;
        for (var place = 0; place < places.Count; place++)
        {
            other = other.Replace(places[place].Normal, places[place].Write(forecast, place), StringComparison.Ordinal);
        }

        var starts = $"{length} >= {Math.Max(least, LeastIterations).ToString(CultureInfo.InvariantCulture)} && {forecast}.Starts({(races ? length : string.Empty)})";
        _writer.Truncate(start);
        _writer.WriteLine($"ref VelaForecast {forecast} = ref {BodyForecasts}.Item{(number + 1).ToString(CultureInfo.InvariantCulture)};");
        if (isSeparate)
        {
            WriteSeparateLoop("__velaLoop" + identifier, forecast, starts, parameters, WriteOther);
            _writer.WriteLine("else");
            _writer.WriteLine("{");
            _writer.AppendGenerated(normal);
            _writer.WriteLine("}");
        }
        else
        {
            WriteOther($"if ({starts})");
        }

        Decision(loop.Syntax, true, "Added a version without the jumps that depend on the data");

        // Writes the version without jumps, and the normal one for the iterations that it leaves.
        void WriteOther(string? condition)
        {
            if (counter is not null)
            {
                _writer.WriteLine(counter + ";");
            }

            if (condition is not null)
            {
                _writer.WriteLine(condition);
                _writer.WriteLine("{");
            }

            _writer.WriteLine($"{forecast}.Begin({(races ? length : string.Empty)});");
            _writer.WriteLine("do");
            _writer.WriteLine("{");
            _writer.WriteLine(Header($"{forecast}.GoesOn() && {test}"));
            _writer.AppendGenerated(other);
            _writer.WriteLine("}");
            _writer.WriteLine($"while ({forecast}.Stays({enough}));");
            if (condition is not null)
            {
                _writer.WriteLine("}");
            }

            _writer.WriteLine();
            _writer.WriteLine(Header(test));
            _writer.AppendGenerated(body);
            if (condition is null && races)
            {
                _writer.WriteLine(forecast + ".End();");
            }
        }

        string Header(string condition) => counter is null ? $"while ({condition})" : $"for (; {condition}; {advance})";
    }

    /// <summary>
    /// Returns the code of how many iterations, or elements, a loop has in front of it when it starts, or null when its condition
    /// does not tell. It is a guess: only the speed depends on it.
    /// </summary>
    private string? LengthOf(StatementSyntax loop, (string Type, string Name)[] bounds, Scope scope)
    {
        if (loop is not WhileStatementSyntax conditional)
        {
            return $"(long){bounds[1].Name} - {bounds[0].Name}";
        }

        var diagnostics = _diagnostics.Items.Count;
        var wasRecording = Intermediate.IsRecording;
        Intermediate.IsRecording = false;
        try
        {
            foreach (var part in Operands(conditional.Condition, TokenKind.AmpersandAmpersand))
            {
                if (part is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual } comparison
                    && End(comparison.Left) is { } left && End(comparison.Right) is { } right)
                {
                    return comparison.OperatorToken.Kind is TokenKind.Less or TokenKind.LessOrEqual ? $"{right} - {left}" : $"{left} - {right}";
                }
            }

            return null;
        }
        finally
        {
            _diagnostics.Truncate(diagnostics);
            Intermediate.IsRecording = wasRecording;
        }

        string? End(ExpressionSyntax end) =>
            FlatIndex(end, new FlatParts(), scope) is { } sum ? sum.Code
            : EmitExpression(end, scope) is var value && value.Type.IsSameAs(VelaType.Int) && FreeCode(value) is { } code ? "(long)" + code
            : null;
    }

    /// <summary>Whether a part of an expression can run twice, apart from its own parts, and nobody can tell.</summary>
    private bool HasNoEffects(SyntaxNode node) => node switch
    {
        LiteralExpressionSyntax or NameExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or UnaryExpressionSyntax
            or BinaryExpressionSyntax or ParenthesizedExpressionSyntax or CallArgumentSyntax => true,
        CallExpressionSyntax call => IsPlainCall(call),
        _ => false
    };

    private bool CallsItself(SyntaxNode node) =>
        node is CallExpressionSyntax call
        && (call.Callee switch
        {
            NameExpressionSyntax name => name.Identifier.Text,
            MemberAccessExpressionSyntax member => member.Member.Text,
            _ => string.Empty
        }) == _shape.Name;

    /// <summary>Writes a function with a loop, and the call that runs it when the forecast says so.</summary>
    /// <param name="starts">The condition that the forecast is part of.</param>
    /// <param name="write">Writes the loop.</param>
    private void WriteSeparateLoop(string name, string forecast, string starts, List<(string Type, string Name, bool IsChanged)> parameters, Action<string?> write)
    {
        var changed = parameters.Where(static parameter => parameter.IsChanged).ToArray();
        var values = string.Join(", ", changed.Select(static parameter => parameter.Name));
        var types = string.Join(", ", changed.Select(static parameter => parameter.Type));
        var (result, type) = changed.Length switch
        {
            0 => (string.Empty, "void"),
            1 => (values, types),
            _ => ($"({values})", $"({types})")
        };

        _writer.WriteLine($"if ({starts})");
        _writer.WriteLine("{");
        _writer.Indent();
        _writer.WriteLine($"{(changed.Length == 0 ? string.Empty : result + " = ")}{name}({string.Join(", ", parameters.Select(static parameter => parameter.Name).Prepend("ref " + forecast))});");
        _writer.WriteLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
        _writer.WriteLine($"{type} {name}({string.Join(", ", parameters.Select(static parameter => $"{parameter.Type} {parameter.Name}").Prepend("ref VelaForecast " + forecast))})");
        _writer.WriteLine("{");
        _writer.Indent();
        write(null);
        if (changed.Length > 0)
        {
            _writer.WriteLine($"return {result};");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    /// <summary>
    /// Returns the variables that a loop needs in a function of its own and whether it can change them, or null when it uses
    /// something else that only its place has.
    /// </summary>
    /// <param name="loop">The C# code of the loop.</param>
    /// <param name="nodes">The parts of the loop in the program.</param>
    private List<(string Type, string Name, bool IsChanged)>? ParametersOf(string loop, List<SyntaxNode> nodes, Scope scope, (string Type, string Name)[] bounds)
    {
        // What a failed loop has changed is visible in the handler of the exception. The fields of a struct are not in a function.
        if (_hasHandlers || _currentObject?.Syntax.Kind == ObjectDeclarationKind.Struct || _reused.Values.Any(reused => UsesName(loop, reused.Name)) || UsesName(loop, "__velaArena"))
        {
            return null;
        }

        // The names in the path of the source are not variables. A text of the program can look like one, so the names that the
        // program writes in the loop count wherever they are.
        var withoutPaths = Locations().Replace(loop, string.Empty);
        var names = nodes.OfType<NameExpressionSyntax>().Select(static name => name.Identifier.Text).ToHashSet(StringComparer.Ordinal);
        var parameters = bounds.Select(static bound => (bound.Type, bound.Name, IsChanged: false)).ToList();
        foreach (var variable in scope.VisibleVariables())
        {
            if (variable.Items is { } items && UsesName(loop, items))
            {
                parameters.Add((CSharpType(variable.Type.TypeArguments[0]) + "[]", items, variable.Mutable));
            }

            if (!names.Contains(variable.Name) && !(IsCSharpName(variable.CSharpCode) && UsesName(withoutPaths, variable.CSharpCode)))
            {
                continue;
            }

            if (variable.IsPlain && !HasUnknown(variable.Type))
            {
                // Another variable with this name hides it in the loop.
                if (!UsesName(loop, variable.CSharpCode))
                {
                    continue;
                }

                // A struct can change in its place, also in a 'let' or in a parameter. The other variables with one are copies.
                var hasStruct = HasStruct(variable.Type);
                if (hasStruct && variable.Kind is not (BindingKind.Local or BindingKind.Parameter))
                {
                    return null;
                }

                parameters.Add((CSharpType(variable.Type), variable.CSharpCode, variable.Mutable || hasStruct));
            }
            else if (!variable.IsConstant && variable.CSharpCode != "this" && !variable.CSharpCode.StartsWith("this.", StringComparison.Ordinal))
            {
                return null;
            }
        }

        // A name that the function has declared before is something that these variables do not explain.
        var before = GeneratedNames().Matches(_writer.Since(_functionStart)[..^loop.Length]).Select(static name => name.Value).ToHashSet(StringComparer.Ordinal);
        before.ExceptWith(parameters.Select(static parameter => parameter.Name));
        return GeneratedNames().Matches(loop).Any(name => before.Contains(name.Value)) ? null : parameters;
    }

    private bool HasStruct(VelaType type) => IsStruct(type) || type.TypeArguments.Any(HasStruct);

    [GeneratedRegex("#line [^\\n]*|\"[^\"\\n]*:[0-9]+:[0-9]+\"")]
    private static partial Regex Locations();

    /// <summary>Declares the forecasts of the loops in the body that has just been written, and finds them where it starts.</summary>
    /// <remarks>
    /// Each thread has its own ones, because sharing a line of memory is slow. Finding them can need a call, which takes registers
    /// from the code around it, so it is done once and before everything else. They belong to the function because its code can be reused
    /// in another program.
    /// </remarks>
    private void WriteForecasts()
    {
        if (_shape.Loops.Count == 0)
        {
            return;
        }

        var type = $"global::System.ValueTuple<{string.Join(", ", Enumerable.Repeat("VelaForecast", _shape.Loops.Count))}>";
        var name = _functionStructPrefix + _functionStructs!.Count.ToString(CultureInfo.InvariantCulture);
        _functionStructs.Add($"    [global::System.ThreadStatic] private static {type} {name};{Environment.NewLine}");
        _writer.Insert(_functionStart, $"        ref {type} {BodyForecasts} = ref {name};{Environment.NewLine}");
    }
}
